using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Core;

namespace Pictelier;

internal sealed partial class Composer : UserControl
{
    private readonly Studio app;
    private readonly string directory;
    private readonly TextBox prompt = new()
    {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 52, MaxHeight = 108,
        FontSize = 15, CornerRadius = new CornerRadius(13), Padding = new Thickness(13, 9, 13, 9),
        PlaceholderText = Localize.English ? "Describe your idea…  @ references" : "描述想创作的画面…  输入 @ 引用参考图"
    };
    private readonly ComboBox mode = new() { MinWidth = 76, ItemsSource = new[] { Localize.T("图像"), Localize.T("视频") }, SelectedIndex = 0 };
    private readonly ComboBox provider = new() { HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 56, MaxDropDownHeight = 360 };
    private readonly TextBlock summary = Ui.Text("参数", 13);
    private readonly TextBlock status = Ui.Text("", 13, false, true);
    private readonly ProgressRing progress = new() { Width = 18, Height = 18, IsActive = false, Visibility = Visibility.Collapsed };
    private readonly StackPanel thumbs = Ui.Row();
    private readonly ScrollViewer strip = new() { HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollMode = ScrollMode.Disabled, Visibility = Visibility.Collapsed };
    private readonly Button send, parameters, attach, paste, more;
    private readonly StackPanel controls;
    private readonly List<Reference> references = [];
    private readonly Dictionary<string, string> pending = new();
    private List<JsonObject> providers = [];
    private JsonObject selected = new(), image = new(), video = new(), museVideo = new();
    private string imageId = "", videoId = "", temporaryId = "";
    private bool isVideo, changing, busy, initialized, sending;
    private CancellationTokenSource? page;
    // Navigation cancels page reads, not an already authorized submission. A
    // logout, service change or workspace replacement invalidates both.
    private readonly CancellationTokenSource workspace = new();
    private Task? initialization;
    private ComposeRules Rules => new(selected, references.Count);
    private string Layer => references.FirstOrDefault()?.Layer ?? "";
    private JsonObject VideoDraft => Rules.Muse ? museVideo : video;
    private string CurrentId => temporaryId.Length != 0 ? temporaryId : isVideo ? videoId : imageId;
    private bool SameAccount => !workspace.IsCancellationRequested && app.IsAdmin && directory == app.LocalDir;
    public bool HasVolatileInput => (!Persist || !initialized) && (prompt.Text.Length!=0 || references.Count!=0);
    public bool HasActiveWork => busy || sending;
    public bool CanRestartForUpdate(bool unattended) => !HasActiveWork && !HasVolatileInput && (!unattended || initialized);
    public void Retire() { workspace.Cancel(); page?.Cancel(); debounce?.Cancel(); }
    private static Visibility Visible(bool show) => show ? Visibility.Visible : Visibility.Collapsed;

    public Composer(Studio app)
    {
        this.app = app;
        directory = app.LocalDir;
        attach = IconButton("\uE723", "添加参考图（可拖入或粘贴）", () => _ = app.Run(PickAsync));
        paste = IconButton("\uE77F", "粘贴参考图或提示词", () => _ = app.Run(() => PasteAsync(Clipboard.GetContent())));
        more = IconButton("\uE712", "草稿与偏好", OpenMore);
        send = Ui.Button("生成图像", () => _ = app.Run(SubmitAsync), true);
        ToolTipService.SetToolTip(send, "提交任务  Ctrl+Enter");
        send.MinWidth = 90;
        parameters = Ui.Button("参数", OpenParameters);
        summary.TextWrapping = TextWrapping.NoWrap;
        summary.TextTrimming = TextTrimming.CharacterEllipsis;
        parameters.Content = Ui.Row(new FontIcon { Glyph = "\uE9E9", FontSize = 15 }, summary);
        parameters.HorizontalAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetName(prompt, "提示词");
        AutomationProperties.SetName(mode, "创作类型");
        AutomationProperties.SetName(provider, "节点及模型");
        ToolTipService.SetToolTip(prompt, "按 Enter 换行，Ctrl+Enter 提交；输入 @ 选择参考图。");
        strip.Content = thumbs;
        var first = Columns((attach, 0), (prompt, 1), (paste, 0));
        var second = Columns((mode, 0), (provider, 1.25), (parameters, 1), (more, 0), (send, 0));
        mentions.Visibility = Visibility.Collapsed;
        controls = Ui.Stack(strip, mentions, first, second);
        controls.Spacing = 8;
        var line = Columns((progress, 0), (status, 1));
        line.Visibility = Visibility.Collapsed;
        status.MaxLines = 2;
        status.TextTrimming = TextTrimming.CharacterEllipsis;
        status.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) => line.Visibility = Visible(status.Text.Length != 0));
        var content = Ui.Stack(controls, line);
        content.Spacing = 6;
        var card = Ui.Card(content);
        card.Padding = new Thickness(12, 10, 12, 10);
        card.CornerRadius = new CornerRadius(22);
        send.CornerRadius = new CornerRadius(17);
        foreach (var control in new Control[] { mode, provider, parameters, attach, paste, more }) control.CornerRadius = new CornerRadius(12);
        Content = card;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        MaxWidth = 1120;
        SizeChanged += (_, e) =>
        {
            bool narrow = e.NewSize.Width < 610;
            paste.Visibility = Visible(!narrow);
            summary.MaxWidth = Math.Max(32, (e.NewSize.Width - 268) / 2.25 - 48);
            second.ColumnDefinitions[2].Width = narrow ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
            summary.Visibility = Visible(!narrow);
            parameters.MinWidth = narrow ? 34 : 74;
        };
        mode.SelectionChanged += (_, _) =>
        {
            if (changing || mode.SelectedIndex < 0) return;
            isVideo = mode.SelectedIndex == 1;
            temporaryId = "";
            RefreshOptions();
        };
        provider.SelectionChanged += (_, _) =>
        {
            if (!changing && provider.SelectedItem is ComboBoxItem { Tag: string id } && id != CurrentId)
            {
                temporaryId = "";
                if (isVideo) videoId = id; else imageId = id;
                RefreshOptions();
            }
        };
        prompt.TextChanged += (_, _) => { if (!changing) { ScheduleSave(); UpdateSubmit(); UpdateMentions(); } };
        prompt.PreviewKeyDown += PromptKeyDown;
        AllowDrop = true;
        DragOver += OnDragOver;
        Drop += OnDrop;
        Loaded += (_, _) =>
        {
            page?.Cancel(); page?.Dispose(); page = new();
            var ct = page.Token;
            _ = app.Run(() => LoadAsync(ct));
        };
        Unloaded += (_, _) => { page?.Cancel(); _ = app.Run(FlushDraftAsync); };
        IsEnabled = false;
    }

    private static Grid Columns(params (FrameworkElement Child, double Weight)[] items)
    {
        var row = new Grid { ColumnSpacing = 8 };
        foreach (var (child, weight) in items)
        {
            Grid.SetColumn(child, row.ColumnDefinitions.Count);
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = weight == 0 ? GridLength.Auto : new GridLength(weight, GridUnitType.Star) });
            child.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(child);
        }
        return row;
    }

    private static Button IconButton(string glyph, string label, Action action)
    {
        var button = Ui.Button(label, action);
        button.Content = new FontIcon { Glyph = glyph, FontSize = 17 };
        button.Width = 36; button.Padding = new Thickness(6);
        ToolTipService.SetToolTip(button, label);
        return button;
    }

    private void PromptKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if ((InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & CoreVirtualKeyStates.Down) == 0)
        {
            HandleMentionKey(e);
            return;
        }
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            if (!e.KeyStatus.WasKeyDown) _ = app.Run(SubmitAsync);
        }
        if (e.Key == VirtualKey.V)
        {
            try
            {
                var data = Clipboard.GetContent();
                if (!HasImage(data)) return;
                e.Handled = true;
                _ = app.Run(() => PasteAsync(data));
            }
            catch (Exception ex) { app.Notify(ex.Message, true); }
        }
    }

    public void RefreshProviders() { if (page is { IsCancellationRequested: false }) _ = app.Run(() => LoadAsync(page.Token)); }

    private async Task LoadAsync(CancellationToken ct)
    {
        try
        {
            await EnsureReadyAsync();
            if (ct.IsCancellationRequested || !SameAccount) return;
            var result = await app.Api.GetAsync("/api/provider-options", ct);
            if (ct.IsCancellationRequested || !SameAccount) return;
            providers = result.Arr("items").OfType<JsonObject>().Where(o => o.Str("id").Length > 0).ToList();
            RefreshOptions();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally { if (!ct.IsCancellationRequested) { IsEnabled = initialized && !busy; UpdateSubmit(); } }
    }

    private Task EnsureReadyAsync() => initialization ??= RestoreAsync();

    private void RefreshOptions()
    {
        changing = true;
        try
        {
            mode.SelectedIndex = isVideo ? 1 : 0;
            var options = providers.Where(o => new ComposeRules(o, 0).Video == isVideo).ToList();
            var active = options.FirstOrDefault(o => o.Str("id") == CurrentId) ?? options.FirstOrDefault(o => o.Flag("isDefault")) ?? options.FirstOrDefault();
            selected = active ?? new();
            if (active != null && selected.Str("id") != temporaryId)
            {
                temporaryId = "";
                if (isVideo) videoId = selected.Str("id"); else imageId = selected.Str("id");
            }
            provider.Items.Clear();
            provider.PlaceholderText = Localize.T(isVideo ? "未配置视频节点" : "未配置图像节点");
            foreach (var option in options)
            {
                var rules = new ComposeRules(option, references.Count);
                var label = option.Str("remarkName").Trim();
                if (label.Length == 0) label = option.Str("name");
                var display = (option.Str("id") == temporaryId ? "临时 · " : "") + label + "  ·  " + rules.Model;
                var item = new ComboBoxItem { Tag = option.Str("id"), Content = display };
                ToolTipService.SetToolTip(item, display);
                provider.Items.Add(item);
                if (option == active) { provider.SelectedItem = item; ToolTipService.SetToolTip(provider, display); }
            }
            var r = Rules;
            var p = isVideo ? r.VideoParams(VideoDraft) : r.ImageParams(image);
            summary.Text = isVideo ? $"{Label(p.Str("aspect_ratio"))}  ·  {p.Str("resolution")}  ·  {p.Num("duration")} 秒"
                : $"{r.Label(p.Str("size"), p.Str("size_tier"))}  ·  {Label(p.Str("quality"))}  ·  {p.Str("output_format").ToUpperInvariant()}  ·  {p.Num("n")} 张";
            ToolTipService.SetToolTip(parameters, "创作参数  ·  " + summary.Text);
            prompt.PlaceholderText = Localize.T(isVideo ? "描述镜头、动作与氛围，或拖入参考图…" : "描述想创作的画面，或拖入参考图…");
            RenderReferences();
        }
        finally { changing = false; }
        UpdateSubmit();
        ScheduleSave();
    }

    private void UpdateSubmit()
    {
        if (busy) return;
        bool configured = selected.Str("id").Length > 0;
        var label = Localize.T(!configured ? "配置节点" : isVideo ? "生成视频" : Layer switch { "mask" => "蒙版编辑", "markup" => "标注编辑", _ => "生成图像" });
        send.Content = label;
        AutomationProperties.SetName(send, label);
        string? issue = !configured ? null : app.Auth.Flag("submissionsPaused") || app.Auth.Obj("maintenance").Flag("active")
            ? "服务器维护中，暂不接收新任务。" : Rules.InputError(Layer);
        status.Text = Localize.T(issue ?? "");
        send.IsEnabled = initialized && (!configured || (!string.IsNullOrWhiteSpace(prompt.Text) && issue == null));
        parameters.IsEnabled = configured;
    }

    private void SetBusy(string? message)
    {
        busy = !string.IsNullOrEmpty(message);
        IsEnabled = initialized && !busy;
        progress.IsActive = busy;
        progress.Visibility = Visible(busy);
        if (busy) status.Text = Localize.T(message!);
        else UpdateSubmit();
    }

    private void OpenMore()
    {
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.Top };
        void Add(string text, Func<Task> run, bool enabled = true)
        {
            var item = new MenuFlyoutItem { Text = Localize.T(text), IsEnabled = enabled };
            item.Click += (_, _) => _ = app.Run(run);
            menu.Items.Add(item);
        }
        Add("粘贴参考图或提示词", () => PasteAsync(Clipboard.GetContent()));
        Add("清空参考图", () => ClearAsync(false), references.Count > 0);
        Add("清空草稿", () => ClearAsync(true), references.Count > 0 || prompt.Text.Length > 0);
        Add("重置创作参数", () => { if (!isVideo) image = new(); else if (Rules.Muse) museVideo = new(); else video = new(); RefreshOptions(); return Task.CompletedTask; });
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("刷新节点", () => LoadAsync(page?.Token ?? default));
        Add("管理节点与模型", () => { app.Navigate("providers"); return Task.CompletedTask; });
        Add("草稿与提交偏好", () => { app.Navigate("settings"); return Task.CompletedTask; });
        menu.ShowAt(more);
    }
}
