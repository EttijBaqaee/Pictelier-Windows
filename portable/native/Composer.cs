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
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 48, MaxHeight = 140,
        FontSize = 14, CornerRadius = new CornerRadius(16), Padding = new Thickness(15, 10, 42, 10), BorderThickness = new(1),
        PlaceholderText = Localize.English ? "Describe your idea…  @ references" : "描述想创作的画面…  输入 @ 引用参考图"
    };
    private readonly Segments mode = new([Localize.T("图片"), Localize.T("视频")], 40, true) { Width = 114 };
    private readonly ComboBox provider = new() { HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 56, MaxDropDownHeight = 360 };
    private readonly TextBlock summary = Ui.Text("参数", 13);
    private readonly TextBlock status = Ui.Text("", 13, false, true);
    private readonly ProgressRing progress = new() { Width = 18, Height = 18, IsActive = false, Visibility = Visibility.Collapsed };
    private readonly StackPanel thumbs = Ui.Row();
    private readonly ScrollViewer strip = new() { HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollMode = ScrollMode.Disabled, Visibility = Visibility.Collapsed };
    private readonly Button send, parameters, attach, more, size;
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
        more = IconButton("\uE712", "草稿与偏好", OpenMore);
        send = Ui.Button("生成图像", () => _ = app.Run(SubmitAsync), true);
        ToolTipService.SetToolTip(send, "提交任务  Ctrl+Enter");
        send.MinWidth = 112; send.Padding = new(10, 0, 10, 0); send.Height = 40;
        parameters = IconButton("\uE713", "创作参数", OpenParameters);
        summary.TextWrapping = TextWrapping.NoWrap;
        summary.TextTrimming = TextTrimming.CharacterEllipsis;
        size = Ui.Button("尺寸", OpenParameters); size.Content = summary; size.Width = 132; size.Height = 40;
        size.Padding = new(9, 0, 9, 0); size.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetName(prompt, "提示词");
        AutomationProperties.SetName(mode, "创作类型");
        AutomationProperties.SetName(provider, "节点及模型");
        ToolTipService.SetToolTip(prompt, "按 Enter 换行，Ctrl+Enter 提交；输入 @ 选择参考图。");
        strip.Content = thumbs;
        var clear = CardStyle.Flat(CardStyle.L("清空提示词", "Clear prompt"), CardStyle.Icon(CardStyle.Mark.Close, 16, 0xa1a1aa), () => prompt.Text = "", 26);
        clear.HorizontalAlignment = HorizontalAlignment.Right; clear.VerticalAlignment = VerticalAlignment.Top;
        clear.Margin = new(0, 10, 10, 0); clear.Visibility = Visibility.Collapsed;
        prompt.TextChanged += (_, _) => clear.Visibility = Visible(prompt.Text.Length > 0);
        var first = new Grid { Children = { prompt, clear } };
        var left = Ui.Row(mode, size, attach, parameters, more); left.Spacing = 6;
        var second = Columns((CardStyle.Rail(left), 1), (provider, 0), (send, 0));
        provider.Height = 40; provider.Width = 144;
        mentions.Visibility = Visibility.Collapsed;
        controls = Ui.Stack(strip, mentions, first, second);
        controls.Spacing = 12;
        var line = Columns((progress, 0), (status, 1));
        line.Visibility = Visibility.Collapsed;
        status.MaxLines = 2;
        status.TextTrimming = TextTrimming.CharacterEllipsis;
        status.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) => line.Visibility = Visible(status.Text.Length != 0));
        var content = Ui.Stack(controls, line);
        content.Spacing = 6;
        var card = CardStyle.Panel(content, 24, 16);
        foreach (var control in new Control[] { provider, parameters, attach, size, more, send }) control.CornerRadius = new(12);
        CardStyle.Theme(card, dark => {
            var tint = CardStyle.Paint(dark ? 0x18181b : 0xffffff).Color;
            card.Background = new AcrylicBrush { TintColor = tint, TintOpacity = dark ? .90 : .94, FallbackColor = tint };
            card.BorderBrush = CardStyle.Paint(dark ? 0xffffff : 0x18181b, 24);
            prompt.Background = provider.Background = size.Background = CardStyle.Paint(0xffffff, dark ? (byte)9 : (byte)150);
            prompt.BorderBrush = provider.BorderBrush = size.BorderBrush = CardStyle.Paint(dark ? 0xffffff : 0x18181b, 24);
            attach.Background = parameters.Background = more.Background = CardStyle.Paint(dark ? 0xffffff : 0x18181b, 19);
        });
        card.Shadow = new ThemeShadow(); card.Translation = new(0, 0, 16);
        Content = new ScrollViewer { Content = card, HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        MaxWidth = 864;
        SizeChanged += (_, e) =>
        {
            bool narrow = e.NewSize.Width < 610;
            card.CornerRadius = new(narrow ? 16 : 24); card.Padding = new(narrow ? 12 : 16);
            size.Visibility = Visible(e.NewSize.Width >= 706);
            mode.Width = narrow ? 98 : 114; provider.Width = narrow ? 106 : 144;
            send.MinWidth = narrow ? 86 : 112;
            controls.Spacing = narrow ? 8 : 12;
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
        button.Width = button.Height = 40; button.Padding = new(0); button.BorderThickness = new(0);
        ToolTipService.SetToolTip(button, Localize.T(label));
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
            summary.Text = isVideo ? $"{Label(p.Str("aspect_ratio"))} · {p.Str("resolution")} · {p.Num("duration")}s"
                : Localize.T("尺寸") + "   " + r.Label(p.Str("size"), p.Str("size_tier"));
            var hint = isVideo ? summary.Text : $"{summary.Text} · {Label(p.Str("quality"))} · {p.Str("output_format").ToUpperInvariant()} · ×{p.Num("n")}";
            ViewerUi.Hint(size, hint); ViewerUi.Hint(parameters, Localize.T("创作参数") + " · " + hint);
            attach.IsEnabled = references.Count < r.Limit;
            prompt.PlaceholderText = isVideo ? CardStyle.L("描述你想生成的视频。可添加参考图。", "Describe your video. You can add references.") : CardStyle.L("描述你想生成的图片。输入 @ 可引用当前参考图。", "Describe an image. Type @ to mention a reference.");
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
        send.Content = Ui.Row(CardStyle.Icon(CardStyle.Mark.Send, 16, 0xffffff), Ui.Text(label, 13));
        AutomationProperties.SetName(send, label);
        string? issue = !configured ? null : app.Auth.Flag("submissionsPaused") || app.Auth.Obj("maintenance").Flag("active")
            ? "服务器维护中，暂不接收新任务。" : Rules.InputError(Layer);
        status.Text = Localize.T(issue ?? "");
        send.IsEnabled = initialized && (!configured || (!string.IsNullOrWhiteSpace(prompt.Text) && issue == null));
        size.IsEnabled = parameters.IsEnabled = configured;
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
