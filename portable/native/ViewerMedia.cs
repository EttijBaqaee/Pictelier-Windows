using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.CompilerServices;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage.Streams;

namespace Pictelier;

internal sealed record ViewerAsset(string Id, string Label, string Route, string Preview, string Name,
    bool Video, bool Output, int Width, int Height, long Bytes)
{
    public string Size => Width > 0 && Height > 0 ? $"{Width} × {Height}" : "";
    public string Description => ViewerUi.Join(Label, Size, ViewerMedia.FormatBytes(Bytes));
}

// Keep privacy overrides per window, never cache media across sessions.
internal sealed class ViewerPrivacy
{
    private static readonly ConditionalWeakTable<Studio, ViewerPrivacy> States = new();
    private readonly HashSet<string> exceptions = new();
    public static ViewerPrivacy For(Studio app) => States.GetValue(app, _ => new ViewerPrivacy());
    public bool Hidden { get; private set; }
    public bool IsHidden(string id) => Hidden != exceptions.Contains(id);
    public void Reset(bool hidden) { Hidden = hidden; exceptions.Clear(); }
    public void Toggle(string id) { if (!exceptions.Remove(id)) exceptions.Add(id); }
}

internal static class ViewerMedia
{
    private static readonly SemaphoreSlim PreviewSlots = new(4);
    private static bool needsWebpFallback;

    public static string TaskRoute(string taskId) => "/api/tasks/" + Uri.EscapeDataString(taskId);

    public static long Number(JsonNode? node) => long.TryParse(node?.ToString(), out var value) ? value : 0;

    public static string Time(JsonNode? node, bool compact = false)
    {
        long ms = Number(node);
        if (ms <= 0 || ms > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()) return "";
        return DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString(compact ? "MM-dd HH:mm" : "yyyy-MM-dd HH:mm:ss");
    }

    public static string Elapsed(JsonObject task)
    {
        var ms = Number(task["elapsed"]);
        if (task.Str("status") == "running" && Number(task["createdAt"]) > 0)
            ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - Number(task["createdAt"]);
        if (ms <= 0) return "";
        return ms < 60_000 ? $"{ms / 1000.0:0.#} 秒" : $"{ms / 60_000} 分 {ms / 1000 % 60} 秒";
    }

    public static string Step(string value) => value switch
    {
        "queued" or "pending" => "排队中", "preparing" => "准备中", "uploading" => "上传中",
        "submitted" or "submitting" => "提交中", "processing" or "running" or "generating" => "生成中",
        "polling" => "等待结果", "recovering" => "恢复中", "downloading" => "下载中", "saving" => "保存中",
        "succeeded" or "completed" or "done" => "已完成", "error" or "failed" => "失败",
        "canceled" or "cancelled" => "已取消", "partial" => "部分完成", "interrupted" => "已中断",
        _ => value
    };

    public static string Status(JsonObject task)
    {
        if (task["settlement"] is JsonObject s)
            return $"{(s.Num("saved") > 0 ? "部分完成" : "待核对")} {s.Num("saved")}/{s.Num("requested")}";
        if (task.Str("status") != "running") return Step(task.Str("serverStatus", task.Str("status")));
        if (task.Str("serverStatus") == "queued")
            return task.Num("queuePosition") > 0 ? $"排队中 · 第 {task.Num("queuePosition")} 位" : "排队中";
        var label = Step(task.Str("currentStep"));
        return $"{(label.Length == 0 ? "生成中" : label)}  {Math.Clamp(task.Num("progressPercent"), 0, 100)}%";
    }

    public static string FormatBytes(long bytes) => bytes switch
    {
        <= 0 => "", < 1024 => $"{bytes} B", < 1048576 => $"{bytes / 1024d:0.#} KB",
        < 1073741824 => $"{bytes / 1048576d:0.##} MB", _ => $"{bytes / 1073741824d:0.##} GB"
    };

    private static string Local(string route) => route.StartsWith('/') && !route.StartsWith("//", StringComparison.Ordinal)
        && !route.Contains('\\') && route.Contains("/media/", StringComparison.Ordinal) ? route : "";

    public static List<ViewerAsset> Assets(JsonObject task)
    {
        var result = new List<ViewerAsset>();
        var prefix = new string(task.Str("id").Where(char.IsAsciiLetterOrDigit).Take(12).ToArray());
        void Add(string id, string label, string kind, int n, bool video, bool output)
        {
            if (id.Length == 0) return;
            string url = Local(task.Obj("mediaUrlsById").Str(id));
            if (url.Length == 0) url = Local(task.Obj("imageUrlsById").Str(id));
            var preview = Local(task.Obj(video ? "videoPosterUrlsById" : "imageThumbnailUrlsById").Str(id));
            if (!video && preview.Length == 0) preview = Local(task.Obj("imagePreviewUrlsById").Str(id));
            var ext = Path.GetExtension(url.Split('?', '#')[0]).ToLowerInvariant();
            if (video && ext is not (".mp4" or ".webm" or ".mov" or ".m4v")) ext = ".mp4";
            if (!video && ext is not (".jpg" or ".png" or ".jpeg" or ".gif" or ".webp" or ".svg" or ".bmp" or ".avif")) ext = ".png";
            var dim = task.Obj("imageSizesById").Obj(id);
            var name = $"绘坊-{prefix}-{kind}-{n:00}{ext}";
            result.Add(new(id, label, url, preview, name, video, output, dim.Num("width"), dim.Num("height"), Number(task.Obj("imageBytesById")[id])));
        }
        void Series(string key, string label, bool video, bool output)
        {
            int index = 0;
            foreach (var node in task.Arr(key))
            {
                index++;
                Add(node?.ToString() ?? "", $"{label} {index}", label, index, video, output);
            }
        }
        Series("outputImages", "作品", false, true);
        Series("outputVideos", "视频", true, true);
        Series("inputImageIds", "参考图", false, false);
        var mask = task.Obj("params").Str("annotation_mode") == "markup" ? "标注图" : "遮罩";
        Add(task.Str("maskImageId"), mask, mask, 1, false, false);
        return result;
    }

    public static string Required(ViewerAsset file) => file.Route.Length > 0 ? file.Route : throw new IOException("作品缺少本机媒体地址。");

    private static async Task<InMemoryRandomAccessStream> AsStreamAsync(byte[] bytes)
    {
        var stream = new InMemoryRandomAccessStream();
        try
        {
            using var writer = new DataWriter(stream);
            writer.WriteBytes(bytes);
            await writer.StoreAsync();
            writer.DetachStream();
            stream.Seek(0);
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }

    public static async Task<ImageSource> PictureAsync(Studio app, string route, int width, CancellationToken ct)
    {
        if (route.Length == 0) throw new IOException("未找到预览图。");
        if (width > 0) await PreviewSlots.WaitAsync(ct);
        try
        {
            if (width == 0 && !route.Split('?', '#')[0].EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
                return await app.Api.ReadMediaAsync(route, async input =>
                {
                    using var stream = input.AsRandomAccessStream();
                    var bitmap = new BitmapImage();
                    await bitmap.SetSourceAsync(stream).AsTask(ct);
                    return bitmap;
                }, ct);
            bool webpThumb = width > 0 && route.Contains("/media/thumbs/", StringComparison.Ordinal) &&
                route.Split('?', '#')[0].EndsWith(".webp", StringComparison.OrdinalIgnoreCase);
            string AsPng() => route + (route.Contains('?') ? "&" : "?") + "desktopThumb=png";
            bool convert = webpThumb && needsWebpFallback;
            var bytes = await app.Api.BytesAsync(convert ? AsPng() : route, ct);
            ct.ThrowIfCancellationRequested();
            if (!route.Split('?', '#')[0].EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            {
                try { return await Ui.BitmapAsync(bytes, width); }
                catch (Exception ex) when (webpThumb && !convert && ex.HResult == unchecked((int)0x88982F8B))
                {
                    // WINCODEC_ERR_COMPONENTNOTFOUND. Remember codec availability, not media.
                    needsWebpFallback = true;
                    bytes = await app.Api.BytesAsync(AsPng(), ct);
                    ct.ThrowIfCancellationRequested();
                    return await Ui.BitmapAsync(bytes, width);
                }
            }
            using var stream = await AsStreamAsync(bytes);
            var svg = new SvgImageSource { RasterizePixelWidth = width > 0 ? width : 3072 };
            if (await svg.SetSourceAsync(stream) != SvgImageSourceLoadStatus.Success) throw new IOException("无法显示此 SVG 图像，请保存原图。");
            return svg;
        }
        finally { if (width > 0) PreviewSlots.Release(); }
    }

    public static async Task<ImageSource> LayerPreviewAsync(Studio app, ViewerAsset file, ViewerAsset layer, string mode, CancellationToken ct)
    {
        var photo = await app.Api.BytesAsync(Required(file), ct);
        var overlay = await app.Api.BytesAsync(Required(layer), ct);
        ct.ThrowIfCancellationRequested();
        var combined = await ImageEditor.PreviewAsync(photo, overlay, mode);
        ct.ThrowIfCancellationRequested();
        return await Ui.BitmapAsync(combined);
    }

    public static async Task CopyAsync(Studio app, ViewerAsset asset, CancellationToken ct)
    {
        var bytes = await app.Api.BytesAsync(Required(asset), ct);
        using var stream = await AsStreamAsync(bytes);
        ct.ThrowIfCancellationRequested();
        var data = new DataPackage();
        data.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
        if (asset.Name.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) data.SetText(System.Text.Encoding.UTF8.GetString(bytes));
        Clipboard.SetContent(data);
        Clipboard.Flush();
        app.Notify("已复制原图");
    }

    public static async Task ReferenceAsync(Studio app, ViewerAsset asset, CancellationToken ct, Action? leave = null)
    {
        var bytes = await app.Api.BytesAsync(Required(asset), ct);
        ct.ThrowIfCancellationRequested();
        leave?.Invoke();
        app.AddReference(bytes, asset.Name);
    }

    public static async Task SaveAsync(Studio app, ViewerAsset file, CancellationToken ct)
    {
        var path = await app.SaveAsAsync(file.Name);
        if (string.IsNullOrWhiteSpace(path)) return;
        await SaveToAsync(app, file, path, true, ct);
        app.Notify("已保存：" + Path.GetFileName(path));
    }

    // Stage a complete download before replacing the file confirmed in the save picker.
    // Folder exports never overwrite an existing file, even on name collisions.
    private static async Task SaveToAsync(Studio app, ViewerAsset file, string path, bool replace, CancellationToken ct)
    {
        var directory = Path.GetDirectoryName(path)!;
        string staging = Path.Combine(directory, $".pictelier-{Guid.NewGuid():N}.part");
        try
        {
            await app.Api.DownloadAsync(Required(file), staging, ct);
            ct.ThrowIfCancellationRequested();
            var destination = path;
            for (int n = 2; !replace && File.Exists(destination); n++)
                destination = Path.Combine(directory, $"{Path.GetFileNameWithoutExtension(path)} ({n}){Path.GetExtension(path)}");
            File.Move(staging, destination, replace);
        }
        finally { try { File.Delete(staging); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    public static async Task ExportAsync(Studio app, IEnumerable<JsonObject> tasks, CancellationToken ct, Action<string> report)
    {
        var files = tasks.SelectMany(Assets).Where(a => a.Output).ToArray();
        if (files.Length == 0) { app.Notify("所选记录中没有可下载的作品。"); return; }
        var folder = await app.PickFolderAsync();
        if (string.IsNullOrWhiteSpace(folder)) return;
        int done = 0;
        string? error = null;
        for (int i = 0; i < files.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            report($"正在下载 {i + 1} / {files.Length}");
            try { await SaveToAsync(app, files[i], Path.Combine(folder, files[i].Name), false, ct); done++; }
            catch (Exception ex) when (!ct.IsCancellationRequested) { error ??= ex.Message; }
        }
        app.Notify($"已保存 {done} / {files.Length} 个文件。" + error, error != null);
    }

    public static Task<bool> ConfirmDeleteAsync(Studio app, JsonObject[] tasks)
    {
        var warning = tasks.Any(t => t.Str("ownerKind") == "usage_code" || t.Str("status") == "running")
            ? "\n若任务正在提交、生成或下载，删除不保证上游停止生成，也不会返还已扣次数。" : "";
        return app.ConfirmAsync("删除记录", $"将永久删除 {tasks.Length} 条记录及没有被其他任务引用的图片或视频。此操作无法撤销。{warning}", "确认删除");
    }
}

internal static class ViewerUi
{
    public static string Join(params string[] parts) => string.Join("  ·  ", parts.Where(s => !string.IsNullOrWhiteSpace(s)));
    public static SolidColorBrush Tint(byte alpha, byte r = 68, byte g = 146, byte b = 240) => new(Windows.UI.Color.FromArgb(alpha, r, g, b));
    public static TextBlock Line(string value, double size = 13, bool muted = false, int lines = 1)
    {
        var label = Ui.Text(value, size, false, muted);
        label.TextWrapping = lines == 1 ? TextWrapping.NoWrap : TextWrapping.Wrap;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        label.MaxLines = lines;
        return label;
    }

    public static T Hint<T>(T element, string label) where T : FrameworkElement
    {
        ToolTipService.SetToolTip(element, label);
        AutomationProperties.SetName(element, label);
        return element;
    }

    public static Button Icon(string label, string glyph, Action click)
    {
        var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 15 }, Padding = new Thickness(0),
            Width = 30, Height = 30, MinWidth = 0, MinHeight = 0, CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(0), Background = Tint(12, 128, 128, 128) };
        button.Click += (_, _) => click();
        return Hint(button, label);
    }

    public static Grid Rows(params (FrameworkElement element, bool flexible)[] rows)
    {
        var grid = new Grid();
        foreach (var (element, flexible) in rows)
        {
            Grid.SetRow(element, grid.RowDefinitions.Count);
            grid.RowDefinitions.Add(new RowDefinition { Height = flexible ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            grid.Children.Add(element);
        }
        return grid;
    }

    public static Grid Columns(params (FrameworkElement element, bool flexible)[] columns)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        foreach (var (element, flexible) in columns)
        {
            Grid.SetColumn(element, grid.ColumnDefinitions.Count);
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = flexible ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            grid.Children.Add(element);
        }
        return grid;
    }
}

// Wrapping action rows keep all commands reachable without a horizontal page scroll.
internal sealed partial class ViewerWrap : Panel
{
    public ViewerWrap(params UIElement[] children) { foreach (var child in children) Children.Add(child); }
    protected override Size MeasureOverride(Size availableSize) => Layout(availableSize.Width, true);
    protected override Size ArrangeOverride(Size finalSize) { Layout(finalSize.Width, false); return finalSize; }

    private Size Layout(double maxWidth, bool measure)
    {
        double x = 0, y = 0, row = 0, used = 0;
        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            if (measure) child.Measure(new Size(maxWidth, double.PositiveInfinity));
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > maxWidth + .1) { x = 0; y += row + 7; row = 0; }
            if (!measure) child.Arrange(new Rect(x, y, size.Width, size.Height));
            used = Math.Max(used, x + size.Width);
            x += size.Width + 7;
            row = Math.Max(row, size.Height);
        }
        return new Size(used, y + row);
    }
}
