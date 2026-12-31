using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Core;
using static Pictelier.CardStyle;

namespace Pictelier;

internal sealed partial class Gallery : UserControl
{
    private readonly Studio app;
    private readonly ViewerPrivacy privacy;
    private readonly DispatcherTimer poll = new();
    private readonly ScrollViewer scroll = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch,
        HorizontalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Grid wall = new() { ColumnSpacing = 16, RowSpacing = 16, Background = ViewerUi.Tint(0) };
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private const double CardHeight = 162;
    private readonly TextBox query = new() { PlaceholderText = "搜索提示词、参数、比例、使用码…", MinWidth = 0, MaxLength = 256 };
    private readonly Segments mode = new([L("包含", "Include"), L("排除", "Exclude")], 30) { Width = Localize.English ? 122 : 88 };
    private readonly Segments kind = new([L("全部", "All"), Localize.T("图片"), Localize.T("视频")]);
    private readonly ComboBox status = Choice("全部状态", "已完成", "生成中", "失败");
    private readonly ComboBox sizes = Choice("24 条 / 页", "50 条 / 页", "72 条 / 页");
    private readonly ToggleButton favorite = Toggle(L("只看收藏", "Favorites"), Mark.Star);
    private readonly ToggleButton archived = Toggle(L("查看归档记录", "Archived"), Mark.Archive);
    private readonly ToggleButton conceal = Toggle(L("模糊已加载图片", "Blur previews"), Mark.Hide);
    private readonly ToggleButton codes = Toggle("", null);
    private readonly StackPanel chips = Ui.Row(), selection = Ui.Row();
    private readonly ScrollViewer tagStrip;
    private readonly Grid filters;
    private readonly Border batchBar;
    private readonly StackPanel listBody, floating;
    private readonly Border progressNotice;
    private readonly Button cleanup, clearTags;
    private readonly TextBlock totalText = Ui.Text("", 13, false, true);
    private readonly TextBlock privacyText = Ui.Text("隐私提醒：管理员授权后，其他实例可随时手动同步你的作品、提示词和参考图，不受定时时段限制。建议及时下载，确认保存成功后再删除任务。", 13);
    private readonly TextBlock state = Ui.Text("", 13);
    private readonly ProgressBar loading = new() { IsIndeterminate = true, Height = 3, Visibility = Visibility.Collapsed };
    private readonly StackPanel empty;
    private readonly TextBlock emptyTitle = Ui.Text("", 17, true);
    private readonly TextBox jump = new() { Width = 56, MinWidth = 0, MaxLength = 7, Text = "1", TextAlignment = TextAlignment.Center };
    private readonly Button previous, next, first, last;
    private readonly Border pager, bottomPager;
    private readonly Button lowerPrevious, lowerNext;
    private readonly TextBlock bottomPage = Ui.Text("", 13, false, true);
    private readonly List<string> tags = new();
    private readonly HashSet<string> selected = new();
    // Selection and polling use the whole page. Only the viewport and its
    // immediate neighbours need actual WinUI controls and decoded previews.
    private JsonObject[] pageItems = [];
    private int windowStart = -1, windowEnd = -1;
    private readonly List<Tile> tiles = new();
    private CancellationTokenSource? life, fetch;
    private bool changing, busy, initialized, hasError;
    private int page = 1, pages = 1, total, columns, anchor = -1;
    private string identity = "";
    private string lastRoute = "";
    private int PageSize => sizes.SelectedIndex switch { 0 => 24, 2 => 72, _ => 50 };
    private bool IncludeCodes => app.IsAdmin && codes.IsChecked == true;
    private JsonObject[] Selected => pageItems.Where(t => selected.Contains(t.Str("id"))).ToArray();

    public Gallery(Studio app)
    {
        this.app = app;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        privacy = ViewerPrivacy.For(app);
        privacyText.Foreground = ViewerUi.Tint(255, 215, 90, 70);
        ViewerUi.Hint(query, "回车添加搜索标签；包含全部标签，或排除命中任一标签的任务");
        ViewerUi.Hint(mode, "标签匹配方式");
        ViewerUi.Hint(kind, "作品类型");
        ViewerUi.Hint(status, "生成状态");
        ViewerUi.Hint(sizes, "每页条数");
        ViewerUi.Hint(jump, "输入页码后按回车");
        clearTags = Flat(Localize.T("清空搜索"), Icon(Mark.Close, 16, 0xa1a1aa), ClearTags, 28);
        var more = Flat(Localize.T("更多操作"), new FontIcon { Glyph = "\uE712", FontSize = 15 }, () => { }, 28);
        var menu = new MenuFlyout();
        void Option(string caption, Action run) {
            var item = new MenuFlyoutItem { Text = Localize.T(caption) };
            item.Click += (_, _) => run(); menu.Items.Add(item);
        }
        Option("全选本页", SelectAll); Option("刷新本页", () => Request(false));
        foreach (int count in new[] { 24, 50, 72 }) Option(L($"每页 {count} 条", $"{count} per page"), () => sizes.SelectedIndex = count == 24 ? 0 : count == 50 ? 1 : 2);
        more.Flyout = menu;
        tagStrip = Rail(chips); tagStrip.Height = 36;
        query.BorderThickness = new(0); query.Background = Paint(0, 0); query.Padding = new(0, 6, 0, 6);
        query.Resources["TextControlBackgroundFocused"] = Paint(0, 0);
        var search = Panel(ViewerUi.Columns((Icon(Mark.Search, 16, 0xa1a1aa), false), (mode, false), (tagStrip, false), (query, true), (clearTags, false), (more, false)));
        search.Height = 46; search.Padding = new(10, 3, 6, 3);
        search.SizeChanged += (_, e) => tagStrip.MaxWidth = Math.Max(52, e.NewSize.Width - mode.ActualWidth - 260);
        query.TextChanged += (_, _) => clearTags.Visibility = tags.Count > 0 || query.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        query.LostFocus += (_, _) => { if (!changing && IsLoaded) Commit(); };
        query.KeyDown += (_, e) => { if (e.Key == VirtualKey.Enter) { e.Handled = true; Commit(); } };
        mode.SelectionChanged += (_, _) => { if (!changing) { DrawTags(); Reset(); } };
        kind.SelectionChanged += (_, _) => Reset();
        status.SelectionChanged += (_, _) => Reset();
        favorite.Click += (_, _) => { if (favorite.IsChecked == true) archived.IsChecked = false; Reset(); };
        archived.Click += (_, _) => { if (archived.IsChecked == true) favorite.IsChecked = false; Reset(); };
        codes.Checked += (_, _) => UpdateCodeLabel();
        codes.Unchecked += (_, _) => UpdateCodeLabel();
        UpdateCodeLabel();
        codes.Click += (_, _) => { DrawTags(); Reset(); };
        conceal.Click += (_, _) => { privacy.Reset(conceal.IsChecked == true); Repaint(); };
        var cleanText = L("一键清除失败任务", "Clear failed tasks");
        cleanup = Flat(cleanText, Ui.Row(Icon(Mark.Delete, 16, 0xef4444), Ui.Text(cleanText)), () => _ = app.Run(() => ExclusiveAsync(CleanAsync)));
        cleanup.Foreground = Paint(0xef4444); cleanup.Height = 44; cleanup.CornerRadius = new(12);
        cleanup.BorderThickness = new(1); cleanup.BorderBrush = Paint(0xef4444, 68);
        cleanup.HorizontalAlignment = status.HorizontalAlignment = HorizontalAlignment.Stretch;
        status.Height = 44; status.CornerRadius = new(12); status.BorderThickness = new(1);
        Theme(status, dark => {
            status.Background = cleanup.Background = Paint(dark ? 0x18181b : 0xffffff);
            status.BorderBrush = dark ? Paint(0xffffff, 22) : Paint(0xe4e4e7);
        });
        var firstRow = ViewerUi.Columns((favorite, false), (archived, false), (conceal, false), (kind, true));
        filters = ViewerUi.Columns((codes, true), (status, true), (cleanup, true));
        filters.RowSpacing = 8; filters.RowDefinitions.Add(new() { Height = GridLength.Auto });
        SizeChanged += (_, e) => {
            bool narrow = e.NewSize.Width < 640;
            if (narrow == (filters.RowDefinitions.Count == 2)) return;
            if (narrow) { filters.ColumnDefinitions.RemoveAt(2); filters.RowDefinitions.Add(new() { Height = GridLength.Auto }); }
            else { filters.RowDefinitions.RemoveAt(1); filters.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) }); }
            Grid.SetColumn(cleanup, narrow ? 0 : 2); Grid.SetColumnSpan(cleanup, narrow ? 2 : 1); Grid.SetRow(cleanup, narrow ? 1 : 0);
        };
        var top = Ui.Stack(firstRow, filters, search, privacyText);
        first = ViewerUi.Icon("首页", "\uE892", () => Go(1));
        previous = ViewerUi.Icon("上一页", "\uE76B", () => Go(page - 1));
        next = ViewerUi.Icon("下一页", "\uE76C", () => Go(page + 1));
        last = ViewerUi.Icon("末页", "\uE893", () => Go(pages));
        jump.KeyDown += (_, e) => { if (e.Key == VirtualKey.Enter) { e.Handled = true; Jump(); } };
        sizes.SelectedIndex = 1;
        sizes.SelectionChanged += (_, _) => Reset();
        var pagesRow = new ViewerWrap(first, previous, sizes, Ui.Text("跳转", 12, false, true), jump, next, last);
        var upper = ViewerUi.Columns((totalText, true), (pagesRow, false));
        upper.SizeChanged += (_, e) => { totalText.Visibility = e.NewSize.Width < 654 ? Visibility.Collapsed : Visibility.Visible; };
        pager = Panel(upper, 16, 12);
        pager.Visibility = Visibility.Collapsed;
        lowerPrevious = Ui.Button("上一页", () => Go(page - 1)); lowerNext = Ui.Button("下一页", () => Go(page + 1));
        bottomPager = Panel(ViewerUi.Columns((bottomPage, true), (lowerPrevious, false), (lowerNext, false),
            (ViewerUi.Icon(Localize.T("回到顶部"), "\uE74A", () => scroll.ChangeView(null, 0, null, true)), false)), 16, 12);
        bottomPager.Visibility = Visibility.Collapsed;
        var noResults = Ui.Text("", 13, false, true);
        noResults.TextAlignment = TextAlignment.Center;
        emptyTitle.TextAlignment = TextAlignment.Center;
        empty = Ui.Stack(new FontIcon { Glyph = "\uEB9F", FontSize = 60, Foreground = Paint(0x94a3b8, 88) }, emptyTitle, noResults);
        emptyTitle.FontSize = 14; emptyTitle.Foreground = Paint(0xa1a1aa); emptyTitle.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        empty.Margin = new Thickness(12, 72, 12, 32);
        empty.Visibility = Visibility.Collapsed;
        progressNotice = Panel(state, 12, 8);
        progressNotice.Visibility = Visibility.Collapsed;
        progressNotice.HorizontalAlignment = HorizontalAlignment.Center;
        state.MaxLines = 2; state.TextTrimming = TextTrimming.CharacterEllipsis;
        listBody = Ui.Stack(top, pager, loading, empty, wall, bottomPager);
        listBody.MaxWidth = 1248;
        listBody.Spacing = 16;
        scroll.Content = Ui.ScrollBody(listBody);
        scroll.ViewChanged += (_, _) => LoadVisible();
        wall.SizeChanged += (_, _) => LoadVisible();
        SizeChanged += (_, e) => { LayoutWall(e.NewSize.Width); LoadVisible(); };
        clock.Tick += (_, _) => {
            foreach (var tile in tiles)
                if (tile.Data.Str("status") == "running" && tile.Data.Str("taskType") != "video") tile.Stamp.Text = Duration(tile.Data);
        };
        selection.Spacing = 6;
        batchBar = new Border { Child = selection, CornerRadius = new(26), Background = Paint(0x27272a, 246),
            BorderThickness = new(1), BorderBrush = Paint(0xffffff, 28), HorizontalAlignment = HorizontalAlignment.Center,
            Padding = new(6, 4, 6, 4), Margin = new(8, 4, 8, 0), RequestedTheme = ElementTheme.Dark };
        batchBar.Visibility = Visibility.Collapsed;
        floating = Ui.Stack(progressNotice, batchBar);
        floating.VerticalAlignment = VerticalAlignment.Bottom;
        floating.HorizontalAlignment = HorizontalAlignment.Center;
        floating.Spacing = 4;
        floating.SizeChanged += (_, _) => SetDockClearance(floating.Margin.Bottom);
        SetDockClearance(0);
        Content = new Grid { Children = { scroll, marquee, floating } };
        WireSelection();
        poll.Tick += (_, _) => { poll.Stop(); if (!busy && fetch == null) Request(true); };
        Loaded += (_, _) => Activate();
        Unloaded += (_, _) => Deactivate();
        KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape && selected.Count > 0) { ClearSelection(); e.Handled = true; }
            else if (e.Key == VirtualKey.A && Pressed(VirtualKey.Control) && e.OriginalSource is not TextBox &&
                query.FocusState == FocusState.Unfocused && jump.FocusState == FocusState.Unfocused) { SelectAll(); e.Handled = true; }
        };
    }

    // Padding belongs to the end of the scrollable content, never to the viewport.
    internal void SetDockClearance(double height)
    {
        if (floating.Margin.Bottom != height) floating.Margin = new(8, 0, 8, height);
        listBody.Margin = new(16, 24, 16, Math.Ceiling(height + floating.ActualHeight + 10));
    }

    private static bool Pressed(VirtualKey key) => (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;

    private static ComboBox Choice(params string[] choices)
    {
        var combo = new ComboBox { MinWidth = 0, CornerRadius = new CornerRadius(8) };
        foreach (var choice in choices) combo.Items.Add(Localize.T(choice));
        combo.SelectedIndex = 0;
        return combo;
    }

    private static ToggleButton Toggle(string title, Mark? icon)
    {
        var button = new ToggleButton { Height = 44, Width = icon == null ? double.NaN : 44,
            HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new(12), BorderThickness = new(1), Padding = new(0) };
        if (icon == null) button.Content = Ui.Row(Ui.Text(""));
        void Style(bool dark) {
            bool on = button.IsChecked == true;
            int accent = icon == Mark.Star ? 0xeab308 : 0x3b82f6;
            int ink = on ? icon == Mark.Star ? 0xeab308 : dark ? 0x93c5fd : 0x2563eb : dark ? 0xa1a1aa : 0x71717a;
            button.Foreground = Paint(ink);
            button.Background = on ? Paint(accent, 25) : Paint(dark ? 0x18181b : 0xffffff);
            button.BorderBrush = on ? Paint(accent, 202) : dark ? Paint(0xffffff, 22) : Paint(0xe4e4e7);
            button.Resources["ToggleButtonBackgroundChecked"] = Paint(accent, 25);
            button.Resources["ToggleButtonBorderBrushChecked"] = Paint(accent, 202);
            button.Resources["ToggleButtonForegroundChecked"] = Paint(ink);
            if (icon != null) button.Content = Icon(icon == Mark.Hide && on ? Mark.Eye : icon.Value, 20, ink, on && icon != Mark.Hide);
        }
        Theme(button, Style); button.Checked += (_, _) => Style(Dark(button)); button.Unchecked += (_, _) => Style(Dark(button));
        return ViewerUi.Hint(button, title);
    }

    private void UpdateCodeLabel()
    {
        string label = codes.IsChecked == true ? L("已显示使用码", "Showing usage codes") : L("未显示使用码", "Usage codes hidden");
        if (codes.Content is StackPanel row && row.Children.LastOrDefault() is TextBlock text) text.Text = label;
        ViewerUi.Hint(codes, label);
    }

    private void Activate()
    {
        if (life != null) return;
        life = new();
        var key = app.Auth.Str("cacheIdentity", app.Auth.Str("role"));
        changing = true;
        if (identity != key)
        {
            identity = key;
            codes.IsChecked = archived.IsChecked = favorite.IsChecked = false;
            status.SelectedIndex = kind.SelectedIndex = mode.SelectedIndex = 0;
            tags.Clear(); query.Text = ""; page = 1;
            privacy.Reset(privacy.Hidden);
            ClearPage();
        }
        if (!initialized) sizes.SelectedIndex = ActualWidth switch { > 0 and < 640 => 0, >= 1536 => 2, _ => 1 };
        initialized = true;
        changing = false;
        codes.Visibility = app.IsAdmin ? Visibility.Visible : Visibility.Collapsed;
        UpdateCodeLabel();
        conceal.IsChecked = privacy.Hidden;
        privacyText.Visibility = !app.IsAdmin && app.Auth.Flag("syncPrivacyNotice") ? Visibility.Visible : Visibility.Collapsed;
        cleanup.IsEnabled = !app.Auth.Obj("maintenance").Flag("active");
        DrawTags();
        Request(false);
    }

    private void Deactivate()
    {
        poll.Stop(); clock.Stop(); EndDrag();
        CancelPreviews();
        life?.Cancel(); life?.Dispose(); life = null;
        fetch = null;
    }

    private void CancelPreviews()
    {
        windowStart = -1;
        foreach (var tile in tiles) tile.CancelPreview();
    }

    private void ClearPage()
    {
        CancelPreviews();
        pageItems = []; lastRoute = "";
        wall.Children.Clear(); tiles.Clear(); wall.RowDefinitions.Clear();
        wall.Visibility = Visibility.Collapsed;
        clock.Stop(); EndDrag(); ClearSelection();
    }

    public void RefreshInPlace() => Request(true);

    public void Refresh()
    {
        page = 1;
        ClearSelection();
        if (life == null) return;
        scroll.ChangeView(null, 0, null, true);
        Request(false);
    }

    private void Reset() { if (!changing && life != null) Refresh(); }

    private void Commit()
    {
        var text = query.Text.Trim();
        if (text.Length == 0) return;
        if (tags.Count >= 20) { app.Notify("一次最多使用 20 个搜索标签。"); return; }
        if (!tags.Contains(text, StringComparer.OrdinalIgnoreCase)) tags.Add(text);
        query.Text = "";
        DrawTags();
        Reset();
    }

    private void ClearTags() { tags.Clear(); query.Text = ""; DrawTags(); Reset(); }

    private void DrawTags()
    {
        chips.Children.Clear();
        tagStrip.Visibility = tags.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        clearTags.Visibility = tags.Count > 0 || query.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        query.PlaceholderText = tags.Count > 0 ? L("继续输入并回车添加标签", "Enter another tag") : mode.SelectedIndex == 1 ? L("输入排除标签，回车添加", "Enter a tag to exclude")
            : L("搜索提示词、使用码、别名、参数、比例、分辨率...", "Search prompts, codes, aliases, parameters, ratios, resolution...");
        foreach (var tag in tags)
        {
            var exclude = mode.SelectedIndex == 1;
            var label = ViewerUi.Line((exclude ? "− " : "") + tag, 12); label.MaxWidth = 148;
            var chip = new Button { Content = Ui.Row(label, new FontIcon { Glyph = "\uE711", FontSize = 10 }),
                CornerRadius = new CornerRadius(13), Padding = new Thickness(10, 3, 10, 3), BorderThickness = new Thickness(0),
                Background = exclude ? ViewerUi.Tint(34, 231, 75, 102) : ViewerUi.Tint(35) };
            chip.Click += (_, _) => { tags.Remove(tag); DrawTags(); Reset(); };
            chips.Children.Add(ViewerUi.Hint(chip, "移除标签：" + tag));
        }
        if (tags.Count > 0 && app.IsAdmin && !IncludeCodes)
            chips.Children.Add(Ui.Text("搜索范围包含使用码任务", 12, false, true));
    }

    private string Route()
    {
        var args = new List<string> { $"page={page}", $"pageSize={PageSize}" };
        if (favorite.IsChecked == true) args.Add("favorite=1");
        if (archived.IsChecked == true) args.Add("archived=1");
        if (IncludeCodes) args.Add("showUsageCodeTasksForAdmin=1");
        if (kind.SelectedIndex > 0) args.Add(kind.SelectedIndex == 1 ? "taskType=image" : "taskType=video");
        if (status.SelectedIndex > 0) args.Add("status=" + (status.SelectedIndex switch { 1 => "done", 2 => "running", _ => "error" }));
        if (mode.SelectedIndex == 1) args.Add("searchTagMode=exclude");
        foreach (var tag in tags) args.Add("searchTag=" + Uri.EscapeDataString(tag));
        return "/api/tasks?" + string.Join("&", args);
    }

    private void Go(int target)
    {
        page = Math.Clamp(target, 1, pages);
        jump.Text = page.ToString();
        scroll.ChangeView(null, 0, null, true);
        ClearSelection();
        Request(false);
    }

    private void Jump() => Go(int.TryParse(jump.Text, out int target) ? target : page);

    private void Request(bool silent)
    {
        if (life == null || busy) return;
        poll.Stop();
        fetch?.Cancel();
        if (Route() != lastRoute)
        {
            wall.Visibility = bottomPager.Visibility = empty.Visibility = Visibility.Collapsed;
            EndDrag(); CancelPreviews();
        }
        var current = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
        fetch = current;
        _ = app.Observe(() => FetchAsync(current, silent));
    }

    private async Task FetchAsync(CancellationTokenSource current, bool silent)
    {
        var ct = current.Token;
        try
        {
            if (!silent) loading.Visibility = Visibility.Visible;
            while (true)
            {
                string route = Route();
                var result = await app.Api.GetAsync(route, ct);
                if (ct.IsCancellationRequested || current != fetch || route != Route()) return;
                total = result.Num("total");
                pages = Math.Max(1, (int)Math.Ceiling(total / (double)PageSize));
                if (page > pages) { page = pages; continue; }
                lastRoute = route;
                hasError = false;
                Report("");
                if (!silent || jump.FocusState == FocusState.Unfocused) jump.Text = page.ToString();
                totalText.Text = L($"共 {total} 条，每页 {PageSize} 条，第 {page} / {pages} 页", $"{total} tasks · {PageSize} per page · {page} / {pages}");
                bottomPage.Text = L($"第 {page} / {pages} 页", $"{page} / {pages}");
                bottomPager.Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
                lowerPrevious.IsEnabled = page > 1;
                lowerNext.IsEnabled = page < pages;
                first.IsEnabled = previous.IsEnabled = page > 1;
                last.IsEnabled = next.IsEnabled = page < pages;
                pager.Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
                Apply(result.Arr("items").OfType<JsonObject>().ToArray());
                break;
            }
        }
        catch (Exception ex)
        {
            if (current != fetch || ct.IsCancellationRequested) return;
            hasError = true;
            Report("刷新失败：" + ex.Message + "  ·  可点击右上角刷新重试");
            if (ex is ApiError { Status: 401 or 403 }) ClearPage();
        }
        finally
        {
            if (current == fetch)
            {
                fetch = null;
                loading.Visibility = Visibility.Collapsed;
                if (life != null && !busy)
                {
                    poll.Interval = TimeSpan.FromSeconds(hasError ? 15 : pageItems.Any(t => t.Str("status") == "running") ? 2 : 18);
                    poll.Start();
                }
            }
            current.Dispose();
        }
    }

    private void Report(string message)
    {
        state.Text = message;
        ToolTipService.SetToolTip(state, message);
        progressNotice.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Repaint()
    {
        if (wall.Visibility == Visibility.Visible) Apply(pageItems);
    }

    private void Apply(JsonObject[] records)
    {
        pageItems = records;
        windowStart = -1;
        selected.IntersectWith(records.Select(t => t.Str("id")));
        if (life != null && records.Any(t => t.Str("status") == "running")) clock.Start(); else clock.Stop();
        LayoutWall(ActualWidth);
        bool replacing = wall.Visibility == Visibility.Collapsed && tiles.Count > 0;
        wall.Visibility = records.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (records.Length == 0)
        {
            CancelPreviews(); wall.Children.Clear(); tiles.Clear();
            bool filtered = tags.Count > 0 || kind.SelectedIndex > 0 || status.SelectedIndex > 0 || favorite.IsChecked == true || archived.IsChecked == true;
            emptyTitle.Text = filtered ? L("没有找到匹配的记录", "No matching records") : L("输入提示词开始生成图片", "Enter a prompt to generate images");
            empty.Children[0].Visibility = filtered ? Visibility.Collapsed : Visibility.Visible;
            empty.Visibility = Visibility.Visible;
        }
        else { empty.Visibility = Visibility.Collapsed; LoadVisible(replacing); }
        UpdateSelection();
    }

    private void LayoutWall(double width)
    {
        int count = width >= 1024 ? 3 : width >= 640 ? 2 : 1;
        int rows = (pageItems.Length + count - 1) / count;
        if (columns == count && wall.RowDefinitions.Count == rows) return;
        windowStart = -1;
        columns = count;
        while (wall.ColumnDefinitions.Count > columns) wall.ColumnDefinitions.RemoveAt(columns);
        while (wall.ColumnDefinitions.Count < columns) wall.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        // Empty rows still contribute exactly the same extent for scrolling,
        // marquee selection and the lower pager as fully materialized cards.
        while (wall.RowDefinitions.Count > rows) wall.RowDefinitions.RemoveAt(rows);
        while (wall.RowDefinitions.Count < rows) wall.RowDefinitions.Add(new RowDefinition { Height = new GridLength(CardHeight) });
    }

    private void LoadVisible(bool replacing = false)
    {
        if (life == null || columns < 1 || pageItems.Length == 0 || wall.Visibility != Visibility.Visible) return;
        double top = scroll.VerticalOffset - wall.ActualOffset.Y - listBody.Margin.Top;
        double step = CardHeight + wall.RowSpacing;
        int rows = wall.RowDefinitions.Count;
        int start = Math.Clamp((int)Math.Floor(top / step) - 1, 0, rows - 1) * columns;
        int end = Math.Min(pageItems.Length, Math.Max(1, (int)Math.Ceiling((top + scroll.ViewportHeight) / step) + 1) * columns);
        if (pageItems.Length <= 12) { start = 0; end = pageItems.Length; }
        if (windowStart == start && windowEnd == end) return;
        windowStart = start; windowEnd = end;
        var unused = tiles.ToDictionary(t => t.Id);
        var nextTiles = new List<Tile>(end - start);
        var reserved = replacing ? pageItems[start..end].Select(t => t.Str("id")).ToHashSet() : null;
        bool showAlias = app.Prefs.Flag("showUsageCodeAliasOnTaskCard");
        for (int i = start; i < end; i++)
        {
            var task = pageItems[i];
            string id = task.Str("id");
            if (unused.TryGetValue(id, out var tile) && tile.Blurred == privacy.IsHidden(id) && tile.Alias == showAlias &&
                (ReferenceEquals(tile.Data, task) || JsonNode.DeepEquals(tile.Data, task))) unused.Remove(id);
            else if (reserved != null && tile == null && i - start < tiles.Count && tiles[i - start] is var slot &&
                !reserved.Contains(slot.Id) && Reuse(slot, task)) tile = slot;
            else
            {
                tile = BuildTile(task, tile);
                PaintSelection(tile);
                wall.Children.Add(tile.Shell);
            }
            Grid.SetRow(tile.Shell, i / columns);
            Grid.SetColumn(tile.Shell, i % columns);
            nextTiles.Add(tile);
        }
        bool Reuse(Tile slot, JsonObject next)
        {
            string previousId = slot.Id;
            if (!Rebind(slot, next, showAlias)) return false;
            unused.Remove(previousId);
            return true;
        }
        foreach (var retired in unused.Values)
        {
            retired.CancelPreview(); wall.Children.Remove(retired.Shell);
        }
        tiles.Clear(); tiles.AddRange(nextTiles);
        foreach (var tile in tiles)
        {
            if (tile.PreviewLoad != null || tile.Url.Length == 0 || tile.Thumbnail.Source != null) continue;
            tile.PreviewLoad = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
            _ = LoadThumbnailAsync(tile, tile.PreviewLoad);
        }
    }

    private async Task LoadThumbnailAsync(Tile tile, CancellationTokenSource load)
    {
        var ct = load.Token;
        try
        {
            // Never bind a clear bitmap to a concealed cover, even for one frame.
            var bitmap = await ViewerMedia.PictureAsync(app, tile.Url, tile.Blurred ? 10 : 330, ct);
            if (!ct.IsCancellationRequested && tile.PreviewLoad == load && tile.Blurred == privacy.IsHidden(tile.Id) && tiles.Contains(tile))
                tile.Thumbnail.Source = bitmap;
        }
        catch (Exception) { /* Keep the view-original affordance if a preview is absent. */ }
        finally
        {
            if (tile.PreviewLoad == load) tile.PreviewLoad = null;
            load.Dispose();
        }
    }

    private void ToggleSelection(string id)
    {
        int pos = Array.FindIndex(pageItems, t => t.Str("id") == id);
        if (pos < 0) return;
        if (Pressed(VirtualKey.Shift) && anchor >= 0 && anchor < pageItems.Length)
            for (int i = Math.Min(anchor, pos); i <= Math.Max(anchor, pos); i++) selected.Add(pageItems[i].Str("id"));
        else if (!selected.Remove(id)) selected.Add(id);
        anchor = pos;
        UpdateSelection();
    }

    private void SelectAll()
    {
        if (busy || wall.Visibility != Visibility.Visible || Route() != lastRoute) return;
        if (selected.Count == pageItems.Length) { ClearSelection(); return; }
        selected.UnionWith(pageItems.Select(t => t.Str("id")));
        UpdateSelection();
    }

    private void ClearSelection() { selected.Clear(); anchor = -1; UpdateSelection(); }

    private void PaintSelection(Tile tile)
    {
        var chosen = selected.Contains(tile.Id);
        tile.Box.Visibility = chosen ? Visibility.Visible : Visibility.Collapsed;
        tile.Ring.BorderBrush = CardStyle.Paint(0x3b82f6, (byte)(chosen ? 240 : 0));
        tile.Title.Margin = new(0, 0, (tile.Privacy == null ? 0 : 30) + (chosen ? 24 : 0), 0);
    }

    private void UpdateSelection()
    {
        foreach (var tile in tiles) PaintSelection(tile);
        selection.Children.Clear();
        batchBar.Visibility = selected.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (selected.Count == 0) return;
        var current = Selected;
        void Add(string label, UIElement icon, Action action) => selection.Children.Add(Flat(Localize.T(label), icon, action, 36));
        Add("取消选择", Icon(Mark.Close, 20, 0xd4d4d8), ClearSelection);
        var number = Ui.Text(current.Length.ToString(), 14, true); number.MinWidth = 30; number.TextAlignment = TextAlignment.Center;
        number.Foreground = Paint(0xffffff); selection.Children.Add(number);
        Add(selected.Count == pageItems.Length ? "取消选择" : "全选本页", new FontIcon { Glyph = "\uE762", FontSize = 18, Foreground = Paint(0x60a5fa) }, SelectAll);
        bool star = current.All(t => t.Flag("isFavorite")), stored = current.All(t => t.Flag("isArchived"));
        Add(star ? "取消收藏" : "收藏", Icon(Mark.Star, 20, 0xfacc15, star), () => ChangeMany(current, "isFavorite"));
        Add(stored ? "取消归档" : "归档", Icon(Mark.Archive, 20, 0xcbd5e1, stored), () => ChangeMany(current, "isArchived"));
        Add("下载全部", new FontIcon { Glyph = "\uE896", FontSize = 18, Foreground = Paint(0x34d399) }, () => ChangeMany(current, "download"));
        Add("删除…", Icon(Mark.Delete, 20, 0xf87171), () => ChangeMany(current, "delete"));
    }

    private void Invoke(Func<CancellationToken, Task> action)
    {
        if (life == null) return;
        var ct = life.Token;
        _ = app.Run(async () => { try { await action(ct); } catch (OperationCanceledException) when (ct.IsCancellationRequested) { } });
    }

    private void Change(JsonObject task, string field) => ChangeMany([task], field);
    private void ChangeMany(JsonObject[] tasks, string field) => _ = app.Run(() => ExclusiveAsync(ct => ChangeAsync(tasks, field, ct)));

    private async Task ExclusiveAsync(Func<CancellationToken, Task> action)
    {
        if (busy || life == null) return;
        var ct = life.Token;
        busy = true;
        poll.Stop(); fetch?.Cancel();
        scroll.IsEnabled = batchBar.IsHitTestVisible = false;
        try { await action(ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            busy = false;
            scroll.IsEnabled = batchBar.IsHitTestVisible = true;
            Report("");
            Request(false);
        }
    }

    private async Task ChangeAsync(JsonObject[] tasks, string field, CancellationToken ct)
    {
        if (tasks.Length == 0) return;
        if (field == "download") { await ViewerMedia.ExportAsync(app, tasks, ct, Report); return; }
        bool deleting = field == "delete";
        bool value = !tasks.All(t => t.Flag(field));
        string verb = field == "isFavorite" ? "收藏" : "归档";
        if (!value) verb = "取消" + verb;
        if (deleting) { if (!await ViewerMedia.ConfirmDeleteAsync(app, tasks)) return; }
        else if (tasks.Length > 1 && !await app.ConfirmAsync("批量" + verb, $"确定要{verb}选中的 {tasks.Length} 条记录吗？", verb)) return;
        int done = 0;
        string? error = null;
        for (int i = 0; i < tasks.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var id = tasks[i].Str("id");
            var route = ViewerMedia.TaskRoute(id);
            if (tasks.Length > 1) Report($"正在处理 {i + 1} / {tasks.Length}");
            try
            {
                if (deleting) await app.Api.DeleteAsync(route, ct);
                else if (tasks[i].Flag(field) != value) await app.Api.PatchAsync(route, new JsonObject { [field] = value }, ct);
                selected.Remove(id); done++;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested) { error ??= ex.Message; }
        }
        UpdateSelection();
        if (deleting || tasks.Length > 1 || error != null) app.Notify($"已{(deleting ? "删除" : verb)} {done} / {tasks.Length} 条。" + error, error != null);
    }

    private async Task CleanAsync(CancellationToken ct)
    {
        bool include = IncludeCodes;
        var result = await app.Api.GetAsync("/api/tasks/failed" + (include ? "?showUsageCodeTasksForAdmin=1" : ""), ct);
        var ids = result.Arr("taskIds").Select(id => id?.ToString() ?? "").Where(s => s.Length > 0).Distinct().ToArray();
        string kept = result.Num("protectedCount") > 0 ? $"已排除 {result.Num("protectedCount")} 条含作品的失败记录。" : "";
        if (ids.Length == 0) { app.Notify("没有可清除的失败任务。" + kept); return; }
        var scope = !app.IsAdmin ? "当前已登录使用码" : include ? "管理员、历史和全部使用码用户" : "管理员和历史记录（不含使用码）";
        string warning = include ? "\n注意：这会清理所有使用码用户的失败记录。" : "";
        if (!await app.ConfirmAsync("清除失败任务", $"将永久删除 {ids.Length} 条失败任务，范围：{scope}。{warning}\n包含所有分页、收藏与归档，不受搜索及其他筛选影响。仍在生成、已完成、已取消或包含作品的记录会保留。{kept}\n此操作无法撤销。", "确认清除")) return;
        ct.ThrowIfCancellationRequested();
        if (IncludeCodes != include) throw new InvalidOperationException("使用码范围已变化，请重新确认。");
        const string route = "/api/tasks/failed/clear";
        var token = (await app.Api.PostAsync(route + "/start", null, ct)).Str("cleanupToken");
        if (token.Length == 0) throw new InvalidDataException("未取得清理许可，请稍后重试。");
        int removed = 0, processed = 0;
        try
        {
            foreach (var batch in ids.Chunk(200))
            {
                ct.ThrowIfCancellationRequested();
                Report($"正在清理 {processed} / {ids.Length}");
                var response = await app.Api.PostAsync(route, new { taskIds = batch, showUsageCodeTasksForAdmin = include, cleanupToken = token }, ct);
                removed += response.Arr("deletedTaskIds").Count;
                processed += batch.Length;
            }
            app.Notify($"已清除 {removed} 条失败任务，跳过 {ids.Length - removed} 条。" + kept);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested) { app.Notify($"已清除 {removed} 条，清理中断：{ex.Message}", true); }
        finally
        {
            try { await app.Api.PostAsync(route + "/finish", new { cleanupToken = token }); }
            catch (Exception ex) { if (!ct.IsCancellationRequested) app.Notify("结束清理失败：" + ex.Message, true); }
        }
    }
}
