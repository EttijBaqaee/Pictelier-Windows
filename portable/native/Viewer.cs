using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;
using Windows.System;

namespace Pictelier;

// The same stage is used inline on the detail page and on Studio's full-window surface.
internal sealed partial class Viewer : UserControl
{
    private readonly Studio app;
    private readonly JsonObject task;
    private readonly List<ViewerAsset> assets, files;
    private readonly ViewerPrivacy privacy;
    private readonly bool full;
    private readonly Action<ViewerAsset>? changed;
    private readonly Grid surface = new() { Background = ViewerUi.Tint(20, 110, 130, 159) };
    private readonly Grid frame = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly ScrollViewer zoom = new()
    {
        ZoomMode = ZoomMode.Enabled, MinZoomFactor = 1, MaxZoomFactor = 10,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollMode = ScrollMode.Enabled,
        HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
    };
    private readonly Image primary = new() { Stretch = Stretch.Uniform };
    private readonly Image secondary = new() { Stretch = Stretch.Uniform };
    private readonly Border divider = new() { Background = ViewerUi.Tint(255, 255, 255, 255), Width = 3, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Thumb handle = new() { Width = 24, Height = 46, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
        Background = ViewerUi.Tint(230), CornerRadius = new CornerRadius(10) };
    private readonly TextBlock caption = ViewerUi.Line("", 13);
    private readonly TextBlock note = Ui.Text("", 13);
    private readonly TextBlock factor = Ui.Text("100%", 13, false, true);
    private readonly ProgressRing spinner = new() { Width = 32, Height = 32, IsActive = false };
    private readonly ComboBox compare = new() { MinWidth = 112, MaxWidth = 145, PlaceholderText = "选择对比图" };
    private readonly Slider split = new() { Minimum = 0, Maximum = 100, Value = 50, Width = 130, StepFrequency = 1 };
    private readonly ViewerWrap tools = new();
    private readonly StackPanel film = Ui.Row();
    private readonly ScrollViewer strip;
    private readonly TextBlock position = ViewerUi.Line("", 12);
    private readonly Border carousel;
    private readonly Button previous;
    private readonly Button next;
    private readonly Button retry;
    private readonly Border info;
    private readonly StackPanel stageNotice;
    private readonly Button? back;
    private readonly List<ViewerAsset> comparisons = new();
    private CancellationTokenSource? life, loading, comparing;
    private MediaPlayer? player;
    private MediaPlayerElement? playerView;
    private MediaSource? source;
    private IRandomAccessStream? playStream;
    private int index;
    private bool populating;
    private Point? drag;
    private double dragH, dragV;
    private ViewerAsset Current => files[index];
    private string TaskId => task.Str("id");
    private bool Hidden => privacy.IsHidden(TaskId);
    private string LayerMode => task.Obj("params").Str("annotation_mode") == "markup" ? "markup" : "mask";
    private ViewerAsset? Layer => Current.Id == task.Str("maskTargetImageId")
        ? assets.FirstOrDefault(a => a.Id == task.Str("maskImageId")) : null;

    public static void Open(Studio app, JsonObject task, string initial = "", Action<ViewerAsset>? returned = null, bool? outputs = null)
    {
        var view = new Viewer(app, task, initial, true, returned, outputs);
        if (view.files.Count == 0) { app.Notify("还没有可查看的作品。"); return; }
        app.ShowEditor(view);
    }

    public Viewer(Studio app, JsonObject task, string initial, bool full, Action<ViewerAsset>? changed, bool? outputs = null)
    {
        this.app = app;
        this.task = task;
        this.full = full;
        this.changed = changed;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        // The detail carousel navigates outputs only. Keep the full asset list for
        // comparison and layer editing, even in a references-only lightbox.
        assets = ViewerMedia.Assets(task);
        if (!full) outputs = true;
        files = outputs == null ? assets : assets.Where(a => a.Output == outputs &&
            (a.Output || a.Id != task.Str("maskImageId") || a.Id == initial)).ToList();
        privacy = ViewerPrivacy.For(app);
        index = Math.Max(0, files.FindIndex(a => a.Id == initial));
        previous = ViewerUi.Icon("上一张", "\uE76B", () => Select(index - 1));
        next = ViewerUi.Icon("下一张", "\uE76C", () => Select(index + 1));
        UpdateArrows();
        caption.VerticalAlignment = VerticalAlignment.Center;
        var header = ViewerUi.Columns((caption, true));
        if (full)
        {
            back = ViewerUi.Icon(Localize.T("关闭") + "  Esc", "\uE8BB", Close);
            back.CornerRadius = new(18); back.Height = back.Width = 36;
            header = ViewerUi.Columns((header, true), (back, false));
            RequestedTheme = ElementTheme.Dark;
            Background = ViewerUi.Tint(255, 20, 23, 30);
            Padding = new Thickness(14);
        }
        else
        {
            header = ViewerUi.Columns((header, true), (ViewerUi.Icon("全窗查看", "\uE740", Expand), false));
            surface.CornerRadius = new(16);
            surface.Background = ViewerUi.Tint(255, 19, 22, 29);
        }

        frame.Children.Add(secondary);
        frame.Children.Add(primary);
        frame.Children.Add(divider);
        frame.Children.Add(handle);
        zoom.Content = frame;
        surface.Children.Add(zoom);
        surface.SizeChanged += (_, _) => Fit();
        frame.SizeChanged += (_, _) => ApplySplit();
        zoom.ViewChanged += (_, _) => factor.Text = $"{zoom.ZoomFactor * 100:0}%";
        frame.DoubleTapped += (_, e) => { Zoom(zoom.ZoomFactor > 1.01 ? 1 : 2.5); e.Handled = true; };
        frame.PointerWheelChanged += (_, e) =>
        {
            var point = e.GetCurrentPoint(frame);
            if (point.Properties.IsHorizontalMouseWheel || (!full && !e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control))) return;
            Zoom(zoom.ZoomFactor * (point.Properties.MouseWheelDelta > 0 ? 1.2 : 1 / 1.2));
            e.Handled = true;
        };
        frame.PointerPressed += (_, e) =>
        {
            var p = e.GetCurrentPoint(surface);
            if (zoom.ZoomFactor <= 1 || !p.Properties.IsLeftButtonPressed || e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse) return;
            if (frame.CapturePointer(e.Pointer)) { drag = p.Position; dragH = zoom.HorizontalOffset; dragV = zoom.VerticalOffset; e.Handled = true; }
        };
        frame.PointerMoved += (_, e) =>
        {
            if (drag is not Point start) return;
            var p = e.GetCurrentPoint(surface).Position;
            zoom.ChangeView(dragH + start.X - p.X, dragV + start.Y - p.Y, null, true);
        };
        frame.PointerReleased += (_, e) => { if (drag.HasValue) frame.ReleasePointerCapture(e.Pointer); drag = null; };
        frame.PointerCaptureLost += (_, _) => drag = null;
        split.ValueChanged += (_, _) => ApplySplit();
        ViewerUi.Hint(split, "拖动调整左图与右图的分界");
        ViewerUi.Hint(handle, "拖动对比");
        handle.DragDelta += (_, e) =>
        {
            if (frame.ActualWidth > 0) split.Value = Math.Clamp(split.Value + 100 * e.HorizontalChange / frame.ActualWidth, 0, 100);
        };
        compare.SelectionChanged += (_, _) => { if (!populating) _ = app.Run(CompareAsync); };
        factor.VerticalAlignment = VerticalAlignment.Center;
        note.TextWrapping = TextWrapping.Wrap;
        note.TextAlignment = TextAlignment.Center;
        retry = Ui.Button("重试", () => { if (Hidden) { privacy.Toggle(TaskId); BuildStrip(); } Start(true); }, true);
        retry.HorizontalAlignment = HorizontalAlignment.Center;
        stageNotice = Ui.Stack(spinner, note, retry);
        stageNotice.HorizontalAlignment = HorizontalAlignment.Center;
        stageNotice.VerticalAlignment = VerticalAlignment.Center;
        stageNotice.MaxWidth = 390;
        info = Ui.Card(stageNotice);
        info.HorizontalAlignment = HorizontalAlignment.Center;
        info.VerticalAlignment = VerticalAlignment.Center;
        surface.Children.Add(info);
        foreach (var arrow in new[] { previous, next }) {
            arrow.Width = arrow.Height = 36; arrow.CornerRadius = new(18);
            arrow.RequestedTheme = ElementTheme.Dark;
            arrow.Background = ViewerUi.Tint(152, 16, 19, 26);
            arrow.Foreground = ViewerUi.Tint(255, 255, 255, 255);
            arrow.HorizontalAlignment = arrow == previous ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            arrow.VerticalAlignment = VerticalAlignment.Center;
            arrow.Margin = new Thickness(9, 0, 9, 0);
            surface.Children.Add(arrow);
        }
        film.Spacing = 4;
        strip = CardStyle.Rail(film);
        strip.HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden;
        strip.MaxWidth = full ? 560 : 288;
        strip.SizeChanged += (_, _) => CenterThumbnail();
        film.SizeChanged += (_, _) => CenterThumbnail();
        strip.PointerWheelChanged += (_, e) => {
            if (strip.ScrollableWidth <= 0) return;
            var wheel = e.GetCurrentPoint(strip).Properties;
            if (wheel.IsHorizontalMouseWheel) return;
            strip.ChangeView(Math.Clamp(strip.HorizontalOffset - wheel.MouseWheelDelta * .6, 0, strip.ScrollableWidth), null, null, true);
            e.Handled = true;
        };
        position.Foreground = CardStyle.Paint(0xffffff, 230);
        position.HorizontalAlignment = HorizontalAlignment.Center;
        var ribbon = Ui.Stack(strip, position); ribbon.Spacing = 4;
        carousel = new Border { Child = ribbon, Padding = new(8, 6, 8, 6), CornerRadius = new(16),
            Background = CardStyle.Paint(0, 145), HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom, Margin = new(0, 0, 0, full ? 0 : 12),
            Visibility = files.Count > 1 ? Visibility.Visible : Visibility.Collapsed };
        if (!full) surface.Children.Add(carousel);
        var toolbar = new ScrollViewer { Content = tools, MaxHeight = 80, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, HorizontalScrollMode = ScrollMode.Disabled };
        var grid = full ? ViewerUi.Rows((header, false), (surface, true), (carousel, false), (toolbar, false))
                        : ViewerUi.Rows((header, false), (surface, true), (toolbar, false));
        grid.RowSpacing = 7;
        SizeChanged += (_, e) => {
            toolbar.MaxHeight = e.NewSize.Height < 385 ? 38 : full ? 126 : 80;
            carousel.Visibility = files.Count > 1 && e.NewSize.Height >= 275 ? Visibility.Visible : Visibility.Collapsed;
            if (!full) strip.MaxWidth = Math.Clamp(e.NewSize.Width * .7 - 16, 80, 288);
            grid.RowSpacing = e.NewSize.Height < 260 ? 3 : 7;
        };
        Content = grid;
        if (full)
        {
            Key(VirtualKey.Escape, Close);
            Key(VirtualKey.Left, () => Select(index - 1));
            Key(VirtualKey.Right, () => Select(index + 1));
            Key(VirtualKey.Add, () => Zoom(zoom.ZoomFactor * 1.25));
            Key(VirtualKey.Subtract, () => Zoom(zoom.ZoomFactor / 1.25));
        }
        Loaded += (_, _) =>
        {
            if (life != null || files.Count == 0) return;
            life = new();
            BuildStrip();
            Start(false);
            back?.Focus(FocusState.Programmatic);
        };
        Unloaded += (_, _) => Shutdown();
    }

    private void Key(VirtualKey key, Action action)
    {
        var accelerator = new KeyboardAccelerator { Key = key };
        accelerator.Invoked += (_, e) => { action(); e.Handled = true; };
        KeyboardAccelerators.Add(accelerator);
    }

    private void UpdateArrows()
    {
        previous.Visibility = index > 0 ? Visibility.Visible : Visibility.Collapsed;
        next.Visibility = index + 1 < files.Count ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CenterThumbnail()
    {
        if (film.Children.Count <= index || strip.ViewportWidth <= 0) return;
        var button = (Button)film.Children[index];
        var x = button.TransformToVisual(film).TransformPoint(default).X + button.ActualWidth / 2;
        strip.ChangeView(Math.Clamp(x - strip.ViewportWidth / 2, 0, strip.ScrollableWidth), null, null, true);
    }

    internal void RefreshPrivacy()
    {
        if (life == null) return;
        BuildStrip(); Start(false);
    }

    private void BuildStrip()
    {
        film.Children.Clear();
        if (files.Count < 2 || life == null) return;
        var ct = life.Token;
        for (int i = 0; i < files.Count; i++)
        {
            var file = files[i];
            int n = i;
            var cell = new Grid { CornerRadius = new(4) };
            var number = ViewerUi.Line((i + 1).ToString(), 11);
            number.Foreground = CardStyle.Paint(0xffffff, 200);
            number.HorizontalAlignment = HorizontalAlignment.Center;
            cell.Children.Add(number);
            var img = new Image { Stretch = Stretch.UniformToFill };
            img.ImageOpened += (_, _) => number.Visibility = Visibility.Collapsed;
            cell.Children.Add(img);
            var button = new Button { Content = cell, Width = full ? 52 : 36, Height = full ? 52 : 36,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
                Padding = new(0), BorderThickness = new(2), CornerRadius = new(6), Background = CardStyle.Paint(0xffffff, 22) };
            button.Click += (_, _) => Select(n);
            button.PointerEntered += (_, _) => button.Opacity = 1;
            button.PointerExited += (_, _) => button.Opacity = n == index ? 1 : .7;
            film.Children.Add(ViewerUi.Hint(button, file.Description));
            if (Hidden) continue;
            var url = file.Preview;
            if (url.Length == 0 && !file.Video && file.Bytes is > 0 and <= 2097152) url = file.Route;
            if (url.Length == 0) continue;
            _ = DrawAsync(img, url, ct);
        }
    }

    private async Task DrawAsync(Image target, string route, CancellationToken ct)
    {
        try
        {
            var image = await ViewerMedia.PictureAsync(app, route, 152, ct);
            if (!ct.IsCancellationRequested && !Hidden) target.Source = image;
        }
        catch (Exception) { /* A missing thumbnail must not prevent opening the original. */ }
    }

    internal bool Step(int delta) {
        int before = index; Select(index + delta); return before != index;
    }

    private void Select(int value)
    {
        if (value < 0 || value >= files.Count || value == index || life == null) return;
        index = value;
        Start(false);
    }

    private void Expand()
    {
        player?.Pause();
        Open(app, task, Current.Id, file =>
        {
            if (life == null) return;
            index = Math.Max(0, files.FindIndex(a => a.Id == file.Id));
            BuildStrip();
            Start(false);
        }, outputs: true);
    }

    private void Close()
    {
        if (life == null || !full) return;
        Shutdown();
        app.CloseEditor();
        changed?.Invoke(Current);
    }

    private static void Cancel(ref CancellationTokenSource? source)
    {
        var old = source;
        source = null;
        old?.Cancel();
        old?.Dispose();
    }

    private void ClearStage()
    {
        Cancel(ref comparing);
        Cancel(ref loading);
        StopVideo();
        primary.Source = secondary.Source = null;
        spinner.IsActive = false;
        zoom.ChangeView(0, 0, 1, true);
        drag = null;
        ApplySplit();
    }

    private void Shutdown()
    {
        Cancel(ref life);
        ClearStage();
        film.Children.Clear();
    }

    private void Start(bool play, bool showLayer = false)
    {
        if (life == null) return;
        ClearStage();
        loading = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
        var ct = loading.Token;
        var file = Current;
        if (!full) changed?.Invoke(file);
        caption.Text = files.Count > 1 ? $"{index + 1} / {files.Count}    {file.Description}" : file.Description;
        ViewerUi.Hint(caption, file.Description);
        UpdateArrows();
        zoom.Visibility = file.Video || Hidden ? Visibility.Collapsed : Visibility.Visible;
        position.Text = $"{index + 1} / {files.Count}";
        for (int i = 0; i < film.Children.Count; i++)
        {
            var button = (Button)film.Children[i];
            button.BorderBrush = i == index ? CardStyle.Paint(0x60a5fa) : CardStyle.Paint(0xffffff, 76);
            button.Opacity = i == index ? 1 : .7;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(button, i == index ? CardStyle.L("已选中", "Selected") : "");
        }
        CenterThumbnail();
        BuildTools(ct, showLayer);
        if (Hidden) { Notice("已隐藏本任务的图片和视频", "显示作品"); return; }
        if (file.Video && !play)
        {
            Notice(ViewerUi.Join("视频", ViewerMedia.FormatBytes(file.Bytes)), "播放视频");
            if (file.Preview.Length > 0) _ = PosterAsync(file, ct);
            return;
        }
        _ = app.Run(() => LoadAsync(file, ct, showLayer));
    }

    private async Task PosterAsync(ViewerAsset file, CancellationToken ct)
    {
        try
        {
            var poster = await ViewerMedia.PictureAsync(app, file.Preview, 960, ct);
            if (ct.IsCancellationRequested) return;
            primary.Source = poster;
            zoom.Visibility = Visibility.Visible;
            Fit();
        }
        catch (Exception) { /* Playing the file does not require a poster. */ }
    }

    private void Notice(string message, string? action = null)
    {
        info.VerticalAlignment = VerticalAlignment.Center;
        info.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        note.Text = message;
        spinner.IsActive = message.Length > 0 && action == null;
        spinner.Visibility = spinner.IsActive ? Visibility.Visible : Visibility.Collapsed;
        retry.Visibility = action == null ? Visibility.Collapsed : Visibility.Visible;
        if (action != null) retry.Content = action;
    }

    private void BuildTools(CancellationToken ct, bool showLayer)
    {
        tools.Children.Clear();
        var file = Current;
        var menu = new MenuFlyout();
        void Command(string title, Func<Task> run, string? glyph = null)
        {
            async Task Execute() {
                try { if (!ct.IsCancellationRequested) await run(); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            }
            if (glyph != null || full) tools.Children.Add(Ui.Async(title, app, Execute, false, glyph));
            else {
                var entry = new MenuFlyoutItem { Text = Localize.T(title) };
                entry.Click += (_, _) => _ = app.Run(Execute);
                menu.Items.Add(entry);
            }
        }
        if (!file.Video && !Hidden)
        {
            tools.Children.Add(ViewerUi.Icon("缩小", "\uE71F", () => Zoom(zoom.ZoomFactor / 1.25)));
            tools.Children.Add(factor);
            tools.Children.Add(ViewerUi.Icon("放大", "\uE8A3", () => Zoom(zoom.ZoomFactor * 1.25)));
            tools.Children.Add(Ui.Button("适应", () => Zoom(1)));
            populating = true;
            comparisons.Clear();
            comparisons.AddRange(assets.Where(a => !a.Video && a != file).OrderBy(a => a.Output == file.Output));
            compare.Items.Clear();
            compare.Items.Add("不对比");
            foreach (var candidate in comparisons) compare.Items.Add("对比 " + candidate.Label);
            compare.SelectedIndex = 0;
            populating = false;
            if (comparisons.Count != 0) { tools.Children.Add(compare); tools.Children.Add(split); }
            if (Layer != null)
                tools.Children.Add(Ui.Button(showLayer ? "查看底图" : LayerMode == "markup" ? "叠加标注" : "叠加遮罩", () => Start(false, !showLayer)));
        }
        Command(file.Video ? "下载视频" : "下载原图", () => ViewerMedia.SaveAsync(app, file, ct), "\uE896");
        if (!file.Video)
        {
            Command("复制原图", () => ViewerMedia.CopyAsync(app, file, ct));
            Command("加入参考", () => ViewerMedia.ReferenceAsync(app, file, ct, full ? Close : null), "\uE710");
            Command("高级编辑", () => EditAsync(file, "edit", ct));
            Command(Layer != null && LayerMode == "mask" ? "继续编辑遮罩" : "遮罩编辑", () => EditAsync(file, "mask", ct));
            Command(Layer != null && LayerMode == "markup" ? "继续标注" : "标注", () => EditAsync(file, "markup", ct));
        }
        Command(Hidden ? "显示预览" : "隐藏预览", () => { privacy.Toggle(TaskId); BuildStrip(); Start(false); return Task.CompletedTask; });
        if (menu.Items.Count > 0) {
            var more = ViewerUi.Icon(Localize.T("更多操作"), "\uE712", () => { });
            more.Flyout = menu; tools.Children.Insert(0, more);
        }
    }

    internal Task EditOutputAsync(string mode, CancellationToken token)
    {
        var file = Current is { Output: true, Video: false } ? Current : files.FirstOrDefault(f => f.Output && !f.Video);
        return file == null ? Task.CompletedTask : EditAsync(file, mode, token);
    }

    private async Task EditAsync(ViewerAsset file, string mode, CancellationToken ct)
    {
        var bytes = await app.Api.BytesAsync(ViewerMedia.Required(file), ct);
        ct.ThrowIfCancellationRequested();
        var overlay = mode == LayerMode && Layer is { } layer ? await app.Api.BytesAsync(ViewerMedia.Required(layer), ct) : null;
        ct.ThrowIfCancellationRequested();
        if (full) Close();
        var result = await ImageEditor.EditAsync(app, bytes, mode, overlay);
        if (result != null) app.AddEditedReference(result, Path.ChangeExtension(file.Name, ".png"));
    }

    private async Task ShowWhileLoadingAsync(ViewerAsset file, CancellationToken ct)
    {
        try
        {
            var preview = await ViewerMedia.PictureAsync(app, file.Preview, 720, ct);
            if (ct.IsCancellationRequested || Hidden || primary.Source != null || !spinner.IsActive) return;
            primary.Source = preview;
            info.VerticalAlignment = VerticalAlignment.Top;
            Fit();
        }
        catch (Exception) { /* The optional preview never blocks the original. */ }
    }

    private async Task LoadAsync(ViewerAsset file, CancellationToken ct, bool showLayer)
    {
        Notice(file.Video ? "正在加载视频…" : "正在加载原图…");
        try
        {
            if (file.Video) await PlayAsync(file, ct);
            else if (showLayer && Layer is { } layer)
            {
                var image = await ViewerMedia.LayerPreviewAsync(app, file, layer, LayerMode, ct);
                ct.ThrowIfCancellationRequested();
                primary.Source = image;
                caption.Text = ViewerUi.Join(file.Label, LayerMode == "markup" ? "标注预览" : "遮罩预览", "下载和复制保留原图");
                Fit();
            }
            else
            {
                if (file.Bytes > 1048576 && file.Preview.Length > 0 && file.Preview != file.Route)
                    _ = ShowWhileLoadingAsync(file, ct);
                var image = await ViewerMedia.PictureAsync(app, ViewerMedia.Required(file), 0, ct);
                ct.ThrowIfCancellationRequested();
                primary.Source = image;
                Fit();
            }
            if (!ct.IsCancellationRequested) Notice("");
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            StopVideo();
            Notice("加载失败，可重试或下载原文件。\n" + ex.Message, "重新加载");
        }
    }

    private async Task CompareAsync()
    {
        Cancel(ref comparing);
        secondary.Source = null;
        ApplySplit();
        int n = compare.SelectedIndex - 1;
        if (n < 0 || n >= comparisons.Count || loading == null) return;
        comparing = CancellationTokenSource.CreateLinkedTokenSource(loading.Token);
        var ct = comparing.Token;
        var asset = comparisons[n];
        try
        {
            var image = await ViewerMedia.PictureAsync(app, ViewerMedia.Required(asset), 0, ct);
            if (ct.IsCancellationRequested) return;
            secondary.Source = image;
            split.Value = 50;
            ApplySplit();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            compare.SelectedIndex = 0;
            app.Notify("对比图加载失败：" + ex.Message, true);
        }
        catch (Exception) when (ct.IsCancellationRequested) { }
    }

    private void ApplySplit()
    {
        bool active = secondary.Source != null && primary.Source != null;
        split.Visibility = divider.Visibility = handle.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (!active) { primary.Clip = null; return; }
        var x = frame.ActualWidth * split.Value / 100;
        primary.Clip = new RectangleGeometry { Rect = new Rect(0, 0, x, frame.ActualHeight) };
        divider.Margin = new Thickness(Math.Max(0, x - 1.5), 0, 0, 0);
        handle.Margin = new Thickness(Math.Clamp(x - 12, 0, Math.Max(0, frame.ActualWidth - 24)), 0, 0, 0);
    }

    private void Fit()
    {
        if (files.Count == 0 || surface.ActualWidth <= 0 || surface.ActualHeight <= 0) return;
        double width = Current.Width, height = Current.Height;
        if (primary.Source is BitmapImage bitmap && bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0)
        { width = bitmap.PixelWidth; height = bitmap.PixelHeight; }
        if (width <= 0 || height <= 0) { width = surface.ActualWidth; height = surface.ActualHeight; }
        double scale = Math.Min(surface.ActualWidth / width, surface.ActualHeight / height);
        frame.Width = Math.Max(1, width * scale);
        frame.Height = Math.Max(1, height * scale);
        ApplySplit();
    }

    private void Zoom(double target)
    {
        var value = (float)Math.Clamp(target, 1, 10);
        double ratio = value / zoom.ZoomFactor;
        double horizontal = (zoom.HorizontalOffset + zoom.ViewportWidth / 2) * ratio - zoom.ViewportWidth / 2;
        double vertical = (zoom.VerticalOffset + zoom.ViewportHeight / 2) * ratio - zoom.ViewportHeight / 2;
        zoom.ChangeView(value == 1 ? 0 : Math.Max(0, horizontal), value == 1 ? 0 : Math.Max(0, vertical), value, true);
    }

    private async Task PlayAsync(ViewerAsset file, CancellationToken ct)
    {
        // The media engine cannot reuse our authenticated HTTP session. Give it only a
        // local seekable stream, held open until the player is detached and disposed.
        string temp = Path.Combine(Path.GetTempPath(), $"Pictelier-{Guid.NewGuid():N}{Path.GetExtension(file.Name)}");
        try
        {
            var progress = new Progress<long>(bytes =>
            {
                if (ct.IsCancellationRequested || !spinner.IsActive) return;
                note.Text = file.Bytes > 0 ? $"正在加载视频  {Math.Min(100, bytes * 100d / file.Bytes):0}%"
                    : "正在加载视频  " + ViewerMedia.FormatBytes(bytes);
            });
            await app.Api.DownloadAsync(ViewerMedia.Required(file), temp, ct, progress);
            ct.ThrowIfCancellationRequested();
            var local = new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                65536, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            try { playStream = local.AsRandomAccessStream(); }
            catch { local.Dispose(); throw; }
            string mime = Path.GetExtension(file.Name) switch { ".webm" => "video/webm", ".mov" => "video/quicktime", _ => "video/mp4" };
            source = MediaSource.CreateFromStream(playStream, mime);
            player = new MediaPlayer { AutoPlay = false };
            var dispatcher = DispatcherQueue;
            player.MediaFailed += (_, e) =>
            {
                string detail = e.ErrorMessage;
                dispatcher.TryEnqueue(() =>
                {
                    if (ct.IsCancellationRequested) return;
                    StopVideo();
                    Notice("播放失败，请检查系统解码器或下载原视频。\n" + detail, "重试播放");
                });
            };
            playerView = new MediaPlayerElement { AreTransportControlsEnabled = true, Stretch = Stretch.Uniform };
            playerView.SetMediaPlayer(player);
            surface.Children.Insert(1, playerView);
            player.Source = source;
            player.Play();
        }
        finally
        {
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private void StopVideo()
    {
        if (playerView != null)
        {
            playerView.SetMediaPlayer(null);
            surface.Children.Remove(playerView);
            playerView = null;
        }
        if (player != null) { player.Source = null; player.Dispose(); player = null; }
        source?.Dispose(); source = null;
        playStream?.Dispose(); playStream = null;
    }
}
