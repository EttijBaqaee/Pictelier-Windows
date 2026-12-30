using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Core;

namespace Pictelier;

internal sealed partial class Gallery : UserControl
{
    private readonly Studio app;
    private readonly ViewerPrivacy privacy;
    private readonly DispatcherTimer poll = new();
    private readonly ScrollViewer scroll = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch,
        HorizontalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Grid wall = new() { ColumnSpacing = 12, RowSpacing = 12 };
    private const double CardHeight = 316;
    private readonly TextBox query = new() { PlaceholderText = "搜索提示词、参数、比例、使用码…", MinWidth = 0, MaxLength = 256 };
    private readonly ComboBox mode = Choice("包含", "排除");
    private readonly ComboBox kind = Choice("全部类型", "图片", "视频");
    private readonly ComboBox status = Choice("全部状态", "已完成", "生成中", "失败");
    private readonly ComboBox sizes = Choice("24 条 / 页", "50 条 / 页", "72 条 / 页");
    private readonly ToggleButton favorite = Toggle("收藏", "\uE734");
    private readonly ToggleButton archived = Toggle("归档", "\uE7B8");
    private readonly ToggleButton conceal = Toggle("隐藏预览", "\uED1A");
    private readonly ToggleButton codes = Toggle("不含使用码", "\uE77B");
    private readonly ViewerWrap filters, chips = new(), selection = new();
    private readonly Border batchBar;
    private readonly Button cleanup, clearTags;
    private readonly TextBlock totalText = Ui.Text("", 13, false, true);
    private readonly TextBlock privacyText = Ui.Text("隐私提醒：管理员授权后，其他实例可随时手动同步你的作品、提示词和参考图，不受定时时段限制。建议及时下载，确认保存成功后再删除任务。", 13);
    private readonly TextBlock state = Ui.Text("", 13);
    private readonly ProgressBar loading = new() { IsIndeterminate = true, Height = 3, Visibility = Visibility.Collapsed };
    private readonly StackPanel empty;
    private readonly TextBlock emptyTitle = Ui.Text("", 17, true);
    private readonly TextBox jump = new() { Width = 56, MinWidth = 0, MaxLength = 7, Text = "1", TextAlignment = TextAlignment.Center };
    private readonly Button previous, next, first, last;
    private readonly ViewerWrap pager, bottomPager;
    private readonly TextBlock bottomPage = Ui.Text("", 13, false, true);
    private readonly List<string> tags = new();
    private readonly HashSet<string> selected = new();
    private readonly List<Tile> tiles = new();
    private CancellationTokenSource? life, fetch;
    private bool changing, busy, initialized, hasError;
    private int page = 1, pages = 1, total, columns, anchor = -1;
    private string identity = "";
    private string lastRoute = "";
    private int PageSize => sizes.SelectedIndex switch { 0 => 24, 2 => 72, _ => 50 };
    private bool IncludeCodes => app.IsAdmin && codes.IsChecked == true;
    private JsonObject[] Selected => tiles.Where(t => selected.Contains(t.Id)).Select(t => t.Data).ToArray();

    private sealed class Tile(JsonObject data, Border shell, Border ring, CheckBox box, Image thumbnail, string url, string key)
    {
        public JsonObject Data { get; } = data;
        public string Id { get; } = data.Str("id");
        public Border Shell { get; } = shell;
        public Border Ring { get; } = ring;
        public CheckBox Box { get; } = box;
        public Image Thumbnail { get; } = thumbnail;
        public string Url { get; } = url;
        public string Key { get; } = key;
        public bool Fetching { get; set; }
    }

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
        clearTags = ViewerUi.Icon("清空搜索", "\uE711", ClearTags);
        var add = ViewerUi.Icon("添加搜索标签", "\uE721", Commit);
        var search = ViewerUi.Columns((mode, false), (query, true), (add, false), (clearTags, false));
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
        cleanup = Ui.Async("清除失败任务", app, () => ExclusiveAsync(CleanAsync), false, "\uE74D");
        var refresh = ViewerUi.Icon("刷新本页", "\uE72C", () => Request(false));
        filters = new ViewerWrap(favorite, archived, conceal, kind, status, codes, cleanup);
        var heading = ViewerUi.Columns((Ui.Text("作品墙", 20, true), false), (totalText, true),
            (Ui.Button("全选本页", SelectAll), false), (refresh, false));
        var top = Ui.Stack(heading, filters, search, chips, privacyText);
        top.Spacing = 9;
        first = ViewerUi.Icon("首页", "\uE892", () => Go(1));
        previous = ViewerUi.Icon("上一页", "\uE76B", () => Go(page - 1));
        next = ViewerUi.Icon("下一页", "\uE76C", () => Go(page + 1));
        last = ViewerUi.Icon("末页", "\uE893", () => Go(pages));
        jump.KeyDown += (_, e) => { if (e.Key == VirtualKey.Enter) { e.Handled = true; Jump(); } };
        sizes.SelectedIndex = 1;
        sizes.SelectionChanged += (_, _) => Reset();
        pager = new ViewerWrap(first, previous, jump, Ui.Button("跳转", Jump), next, last, sizes);
        pager.Visibility = Visibility.Collapsed;
        bottomPager = new ViewerWrap(Ui.Button("上一页", () => Go(page - 1)), bottomPage, Ui.Button("下一页", () => Go(page + 1)),
            Ui.Button("回到顶部", () => scroll.ChangeView(null, 0, null, true))) { Visibility = Visibility.Collapsed };
        var noResults = Ui.Text("", 13, false, true);
        noResults.TextAlignment = TextAlignment.Center;
        emptyTitle.TextAlignment = TextAlignment.Center;
        empty = Ui.Stack(new FontIcon { Glyph = "\uEB9F", FontSize = 43, Foreground = ViewerUi.Tint(175) }, emptyTitle, noResults);
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        empty.Margin = new Thickness(12, 26, 12, 32);
        empty.Visibility = Visibility.Collapsed;
        state.Visibility = Visibility.Collapsed;
        state.HorizontalAlignment = HorizontalAlignment.Center;
        var body = Ui.Stack(top, pager, loading, empty, wall, bottomPager);
        body.Margin = new Thickness(18, 12, 18, 20);
        body.MaxWidth = 1760;
        scroll.Content = Ui.ScrollBody(body);
        scroll.ViewChanged += (_, _) => LoadVisible();
        wall.SizeChanged += (_, e) => { LayoutWall(e.NewSize.Width); LoadVisible(); };
        batchBar = Ui.Card(selection);
        batchBar.Padding = new Thickness(10, 7, 10, 7);
        batchBar.Margin = new Thickness(14, 4, 14, 4);
        batchBar.Visibility = Visibility.Collapsed;
        Content = ViewerUi.Rows((scroll, true), (state, false), (batchBar, false));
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

    private static bool Pressed(VirtualKey key) => (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;

    private static ComboBox Choice(params string[] choices)
    {
        var combo = new ComboBox { MinWidth = 0, CornerRadius = new CornerRadius(8) };
        foreach (var choice in choices) combo.Items.Add(choice);
        combo.SelectedIndex = 0;
        return combo;
    }

    private static ToggleButton Toggle(string title, string glyph) => ViewerUi.Hint(new ToggleButton
    {
        Content = Ui.Row(new FontIcon { Glyph = glyph, FontSize = 14 }, Ui.Text(title, 13)),
        Padding = new Thickness(10, 5, 10, 5), MinHeight = 34, CornerRadius = new CornerRadius(8)
    }, title);

    private void UpdateCodeLabel()
    {
        string label = Localize.T(codes.IsChecked == true ? "含使用码" : "不含使用码");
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
            ClearSelection();
            wall.Children.Clear(); tiles.Clear(); lastRoute = "";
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
        poll.Stop();
        life?.Cancel(); life?.Dispose(); life = null;
        fetch = null;
        foreach (var tile in tiles) tile.Fetching = false;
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
        chips.Visibility = tags.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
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
        var current = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
        fetch = current;
        _ = app.Observe(() => FetchAsync(current, silent));
    }

    private async Task FetchAsync(CancellationTokenSource current, bool silent)
    {
        var ct = current.Token;
        try
        {
            if (!silent)
            {
                loading.Visibility = Visibility.Visible;
                if (Route() != lastRoute) { wall.Visibility = bottomPager.Visibility = empty.Visibility = Visibility.Collapsed; }
            }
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
                totalText.Text = $"{total} 条   ·   第 {page} / {pages} 页";
                bottomPage.Text = $"第 {page} / {pages} 页";
                bottomPager.Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
                ((Button)bottomPager.Children[0]).IsEnabled = page > 1;
                ((Button)bottomPager.Children[2]).IsEnabled = page < pages;
                first.IsEnabled = previous.IsEnabled = page > 1;
                last.IsEnabled = next.IsEnabled = page < pages;
                pager.Visibility = pages > 1 || total > 24 ? Visibility.Visible : Visibility.Collapsed;
                Apply(result.Arr("items").OfType<JsonObject>().ToArray());
                break;
            }
        }
        catch (Exception ex)
        {
            if (current != fetch || ct.IsCancellationRequested) return;
            hasError = true;
            Report("刷新失败：" + ex.Message + "  ·  可点击右上角刷新重试");
            if (ex is ApiError { Status: 401 or 403 }) { ClearSelection(); tiles.Clear(); wall.Children.Clear(); }
        }
        finally
        {
            if (current == fetch)
            {
                fetch = null;
                loading.Visibility = Visibility.Collapsed;
                if (life != null && !busy)
                {
                    poll.Interval = TimeSpan.FromSeconds(hasError ? 15 : tiles.Any(t => t.Data.Str("status") == "running") ? 2 : 18);
                    poll.Start();
                }
            }
            current.Dispose();
        }
    }

    private void Report(string message)
    {
        state.Text = message;
        state.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Repaint() => Apply(tiles.Select(t => t.Data).ToArray());

    private void Apply(JsonObject[] records)
    {
        var old = tiles.ToDictionary(t => t.Id);
        var nextTiles = new List<Tile>();
        foreach (var task in records)
        {
            string id = task.Str("id");
            var key = string.Join("|", task.Str("updatedAt"), ViewerMedia.Status(task), task.Str("providerProfileName"),
                task.Str("isFavorite"), task.Str("isArchived"), task.Arr("outputImages").Count, task.Arr("outputVideos").Count,
                task.Obj("imageThumbnailUrlsById").Count, task.Obj("videoPosterUrlsById").Count, privacy.IsHidden(id),
                app.Prefs.Flag("showUsageCodeAliasOnTaskCard"), app.Prefs.Flag("alwaysShowRetryButton"));
            if (old.TryGetValue(id, out var tile) && tile.Key == key) nextTiles.Add(tile);
            else nextTiles.Add(BuildTile(task, key, tile));
        }
        if (!tiles.SequenceEqual(nextTiles))
        {
            foreach (var tile in tiles.Except(nextTiles)) wall.Children.Remove(tile.Shell);
            foreach (var tile in nextTiles.Except(tiles)) wall.Children.Add(tile.Shell);
            tiles.Clear(); tiles.AddRange(nextTiles);
            selected.IntersectWith(tiles.Select(t => t.Id));
            UpdateSelection();
            LayoutWall(wall.ActualWidth, true);
        }
        wall.Visibility = tiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (tiles.Count == 0)
        {
            bool filtered = tags.Count > 0 || kind.SelectedIndex > 0 || status.SelectedIndex > 0 || favorite.IsChecked == true || archived.IsChecked == true;
            emptyTitle.Text = filtered ? "没有找到匹配的记录" : "输入提示词，开始创作";
            ((TextBlock)empty.Children[2]).Text = filtered ? "试试其他标签，或调整筛选条件。" : "生成的图片和视频会出现在这里。";
            empty.Visibility = Visibility.Visible;
        }
        else { empty.Visibility = Visibility.Collapsed; LoadVisible(); }
    }

    private void LayoutWall(double width, bool force = false)
    {
        int count = Math.Clamp((int)((width + 12) / 269), 1, 6);
        if (!force && columns == count) return;
        columns = count;
        wall.ColumnDefinitions.Clear(); wall.RowDefinitions.Clear();
        for (int i = 0; i < columns; i++) wall.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < tiles.Count; i++)
        {
            if (i % columns == 0) wall.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(tiles[i].Shell, i / columns);
            Grid.SetColumn(tiles[i].Shell, i % columns);
        }
    }

    private void LoadVisible()
    {
        if (life == null || columns < 1 || tiles.Count == 0) return;
        double top = scroll.VerticalOffset - wall.ActualOffset.Y;
        double step = CardHeight + wall.RowSpacing;
        int start = Math.Max(0, (int)(top / step) - 2) * columns;
        int end = Math.Min(tiles.Count, ((int)((top + scroll.ViewportHeight) / step) + 4) * columns);
        for (int i = start; i < end; i++)
        {
            var tile = tiles[i];
            if (tile.Fetching || tile.Url.Length == 0 || tile.Thumbnail.Source != null) continue;
            tile.Fetching = true;
            _ = LoadThumbnailAsync(tile, life.Token);
        }
    }

    private async Task LoadThumbnailAsync(Tile tile, CancellationToken ct)
    {
        try
        {
            var bitmap = await ViewerMedia.PictureAsync(app, tile.Url, 330, ct);
            if (!ct.IsCancellationRequested && !privacy.IsHidden(tile.Id)) tile.Thumbnail.Source = bitmap;
        }
        catch (Exception) { /* Keep the view-original affordance if a preview is absent. */ }
    }

    private Tile BuildTile(JsonObject task, string key, Tile? old)
    {
        string id = task.Str("id");
        var file = ViewerMedia.Assets(task).FirstOrDefault(a => a.Output);
        bool hidden = privacy.IsHidden(id);
        bool running = task.Str("status") == "running", error = task.Str("status") == "error";
        bool starred = task.Flag("isFavorite"), stored = task.Flag("isArchived");
        var preview = new Grid { CornerRadius = new CornerRadius(14, 14, 0, 0), Background = ViewerUi.Tint(18, 100, 135, 182) };
        var image = new Image { Stretch = Stretch.UniformToFill };
        var url = hidden ? "" : file?.Preview ?? "";
        if (old != null && old.Url == url && url.Length != 0) image.Source = old.Thumbnail.Source;
        var hint = ViewerUi.Line(hidden ? "已隐藏预览" : file != null ? "查看原件" : error ? task.Str("error", "生成失败") : ViewerMedia.Status(task), 12, true, 3);
        hint.TextAlignment = TextAlignment.Center;
        var center = Ui.Stack(new FontIcon { Glyph = hidden ? "\uED1A" : file != null ? "\uE91B" : error ? "\uE7BA" : "\uE823", FontSize = 25,
            Foreground = error ? ViewerUi.Tint(220, 221, 88, 88) : ViewerUi.Tint(210) }, hint);
        center.Margin = new Thickness(9); center.VerticalAlignment = VerticalAlignment.Center; center.Spacing = 5;
        preview.Children.Add(center);
        preview.Children.Add(image);
        image.ImageOpened += (_, _) => center.Visibility = Visibility.Collapsed;
        if (file?.Video == true && !hidden)
            preview.Children.Add(new Border { Child = new FontIcon { Glyph = "\uE768", FontSize = 20, Foreground = ViewerUi.Tint(255, 255, 255, 255) },
                Padding = new Thickness(13), CornerRadius = new CornerRadius(24), Background = ViewerUi.Tint(145, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        if (file != null)
        {
            int count = task.Arr("outputImages").Count + task.Arr("outputVideos").Count;
            string badge = file.Video ? "视频" : count > 1 ? $"{count} 张" : file.Size;
            if (badge.Length > 0)
            {
                var text = ViewerUi.Line(badge, 11); text.Foreground = ViewerUi.Tint(255, 255, 255, 255);
                preview.Children.Add(new Border { Child = text, Background = ViewerUi.Tint(155, 10, 18, 32), CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(6), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom });
            }
        }
        var box = ViewerUi.Hint(new CheckBox { Content = null, MinWidth = 0, Width = 27, Height = 29, MinHeight = 0,
            Margin = new Thickness(5, 4, 0, 0), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left }, "选择这条记录");
        box.Click += (_, _) => ToggleSelection(id);
        var prompt = task.Str("prompt");
        var title = ViewerUi.Line(string.IsNullOrWhiteSpace(prompt) ? "（无提示词）" : prompt, 14, false, 2);
        title.VerticalAlignment = VerticalAlignment.Top;
        var p = task.Obj("params");
        var provider = task.Str("providerProfileName");
        var source = task.Str("ownerKind") == "usage_code" ? (app.IsAdmin && app.Prefs.Flag("showUsageCodeAliasOnTaskCard")
            ? task.Obj("ownerUsageCode").Str("name", task.Str("ownerLabel")) : task.Obj("ownerUsageCode").Str("code", task.Str("ownerLabel"))) : "";
        var spec = task.Str("taskType") == "video" ? ViewerUi.Join(p.Str("aspect_ratio"), p.Str("resolution"), p.Str("duration") + " 秒")
            : ViewerUi.Join(p.Str("size") == "auto" ? "自动尺寸" : p.Str("size"), p.Str("output_format").ToUpperInvariant(), task.Str("maskImageId").Length > 0 ? "遮罩" : "");
        var details = ViewerUi.Join(provider, source, spec, app.IsAdmin ? task.Str("providerProfileModel") : "");
        var meta = ViewerUi.Hint(ViewerUi.Line(details, 12, true), details);
        var stamp = ViewerUi.Line(ViewerUi.Join(ViewerMedia.Status(task), running ? ViewerMedia.Elapsed(task) : ViewerMedia.Time(task["createdAt"], true)), 12);
        if (error || running) stamp.Foreground = error ? ViewerUi.Tint(255, 218, 87, 87) : ViewerUi.Tint(255, 59, 145, 231);
        var info = ViewerUi.Rows((title, true), (meta, false), (stamp, false));
        info.RowSpacing = 4; info.Height = 96; info.Margin = new Thickness(12, 9, 12, 8);
        stamp.Margin = new Thickness(0, 4, 139, 4);
        if (running) preview.Children.Add(new ProgressBar { Value = Math.Clamp(task.Num("progressPercent"), 0, 100), Height = 4, VerticalAlignment = VerticalAlignment.Bottom });
        var star = ViewerUi.Icon(starred ? "取消收藏" : "收藏", starred ? "\uE735" : "\uE734", () => Change(task, "isFavorite"));
        if (starred) star.Foreground = ViewerUi.Tint(255, 232, 162, 26);
        var store = ViewerUi.Icon(stored ? "取消归档" : "归档", "\uE7B8", () => Change(task, "isArchived"));
        if (stored) store.Foreground = ViewerUi.Tint(255);
        var reuse = ViewerUi.Icon(error || app.Prefs.Flag("alwaysShowRetryButton") ? "重试（回填后确认）" : "复用配置", error ? "\uE72C" : "\uE7A7", () => app.Reuse(task));
        var more = ViewerUi.Icon("更多操作", "\uE712", () => { });
        var menu = new MenuFlyout();
        void Option(string text, Action action)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Option("查看详情", () => app.ShowDetail(id));
        if (file != null)
        {
            Option(file.Video ? "查看视频" : "查看大图", () => Viewer.Open(app, task, file.Id, _ => Repaint()));
            Option(hidden ? "显示此预览" : "隐藏此预览", () => { privacy.Toggle(id); Repaint(); });
            Option(file.Video ? "下载视频" : "下载原图", () => Invoke(ct => ViewerMedia.SaveAsync(app, file, ct)));
            if (!file.Video)
            {
                Option("复制原图", () => Invoke(ct => ViewerMedia.CopyAsync(app, file, ct)));
                Option("加入参考", () => Invoke(ct => ViewerMedia.ReferenceAsync(app, file, ct)));
            }
        }
        Option("复制提示词", () => app.Copy(prompt));
        Option("复制任务号", () => app.Copy(id));
        Option("删除记录…", () => Change(task, "delete"));
        more.Flyout = menu;
        var actions = Ui.Row(star, store, reuse, more); actions.Spacing = 5;
        var content = ViewerUi.Rows((preview, true), (info, false));
        var hit = new Button { Background = ViewerUi.Tint(0), BorderThickness = new Thickness(0), Padding = new Thickness(0),
            Content = content, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        ViewerUi.Hint(hit, "查看详情；按住 Ctrl 多选");
        hit.Click += (_, _) => { if (selected.Count > 0 || Pressed(VirtualKey.Control) || Pressed(VirtualKey.Shift)) ToggleSelection(id); else app.ShowDetail(id); };
        // Put actions and the checkbox above the card's single keyboard-accessible hit target.
        var body = new Grid();
        body.Children.Add(hit);
        body.Children.Add(box);
        actions.HorizontalAlignment = HorizontalAlignment.Right; actions.VerticalAlignment = VerticalAlignment.Bottom;
        actions.Margin = new Thickness(0, 0, 9, 8);
        body.Children.Add(actions);
        var ring = new Border { Child = body, CornerRadius = new CornerRadius(15), BorderThickness = new Thickness(2) };
        var shell = Ui.Card(ring); shell.Padding = new Thickness(0); shell.Height = CardHeight;
        hit.CornerRadius = new CornerRadius(14);
        return new(task, shell, ring, box, image, url, key);
    }

    private void ToggleSelection(string id)
    {
        int pos = tiles.FindIndex(t => t.Id == id);
        if (Pressed(VirtualKey.Shift) && anchor >= 0 && anchor < tiles.Count && pos >= 0)
            for (int i = Math.Min(anchor, pos); i <= Math.Max(anchor, pos); i++) selected.Add(tiles[i].Id);
        else if (!selected.Remove(id)) selected.Add(id);
        anchor = pos;
        UpdateSelection();
    }

    private void SelectAll()
    {
        if (busy || wall.Visibility != Visibility.Visible || Route() != lastRoute) return;
        if (selected.Count == tiles.Count) { ClearSelection(); return; }
        selected.UnionWith(tiles.Select(t => t.Id));
        UpdateSelection();
    }

    private void ClearSelection() { selected.Clear(); anchor = -1; UpdateSelection(); }

    private void UpdateSelection()
    {
        foreach (var tile in tiles)
        {
            var chosen = selected.Contains(tile.Id);
            tile.Box.IsChecked = chosen;
            tile.Ring.BorderBrush = ViewerUi.Tint((byte)(chosen ? 240 : 0));
        }
        selection.Children.Clear();
        batchBar.Visibility = selected.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (selected.Count == 0) return;
        var current = Selected;
        selection.Children.Add(Ui.Text($"已选 {current.Length} 条", 14, true));
        if (selected.Count != tiles.Count) selection.Children.Add(Ui.Button("全选本页", SelectAll));
        selection.Children.Add(Ui.Button("取消选择", ClearSelection));
        void Batch(string label, string field) => selection.Children.Add(Ui.Button(label, () => ChangeMany(current, field)));
        Batch(current.All(t => t.Flag("isFavorite")) ? "取消收藏" : "收藏", "isFavorite");
        Batch(current.All(t => t.Flag("isArchived")) ? "取消归档" : "归档", "isArchived");
        Batch("下载全部", "download");
        Batch("删除…", "delete");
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
