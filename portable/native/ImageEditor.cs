using System.Numerics;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace Pictelier;

internal sealed partial class ImageEditor : UserControl
{
    private readonly Studio _app;
    private readonly string _mode;
    private bool IsEdit => _mode == "edit";
    private bool IsMask => _mode == "mask";
    private readonly TaskCompletionSource<EditResult?> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly List<EditorDocument> _undo = [], _redo = [];
    private EditorPixels _source = null!;
    private EditorDocument _doc = null!;
    private bool _started, _closed, _busy;
    private bool CanEdit => !_closed && !_busy && _doc != null;
    private EditorTool _tool;
    private int _selected = -1;
    private EditorMark? Selected => _selected >= 0 && _selected < _doc.Marks.Length ? _doc.Marks[_selected] : null;

    public static Task<EditResult?> EditAsync(Studio app, byte[] input, string mode) => EditAsync(app, input, mode, null);

    public static Task<EditResult?> EditAsync(Studio app, byte[] input, string mode, byte[]? initialOverlay)
    {
        if (mode is not ("edit" or "mask" or "markup")) throw new ArgumentException("未知的参考图编辑模式。", nameof(mode));
        var editor = new ImageEditor(app, mode);
        editor.Loaded += Start;
        void Start(object sender, RoutedEventArgs args)
        {
            editor.Loaded -= Start;
            if (editor._started || editor._closed) return;
            editor._started = true;
            _ = editor.LoadAsync(input, initialOverlay);
        }
        editor.Unloaded += (_, _) => editor.Finish(null, restore: false);
        app.ShowEditor(editor);
        return editor._completion.Task;
    }

    public static Task<byte[]> PreviewAsync(byte[] input, byte[] overlay, string mode) => Task.Run(async () =>
    {
        var source = await EditorPixels.DecodeAsync(input);
        var layer = await source.DecodeLayerAsync(overlay, mode);
        return await EditorRenderer.Composite(source, layer, mode == "mask", 640).PngAsync();
    });

    private ImageEditor(Studio app, string mode)
    {
        _app = app;
        _mode = mode;
        _tool = IsEdit ? EditorTool.Select : EditorTool.Pen;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        IsTabStop = true;
        Content = BuildLayout();
        WireViewport();
        Busy(true, "正在加载图片…");
    }

    private async Task LoadAsync(byte[] input, byte[]? initialOverlay)
    {
        var ct = _lifetime.Token;
        try
        {
            var data = await Task.Run(async () =>
            {
                var source = await EditorPixels.DecodeAsync(input, _mode == "markup", ct);
                var draft = !IsEdit && initialOverlay is { Length: > 0 }
                    ? await source.DecodeLayerAsync(initialOverlay, _mode, ct) : null;
                return (source, draft);
            }, ct);
            if (_closed) return;
            _source = data.source;
            _doc = new(_source.Width, _source.Height, Matrix3x2.Identity, data.draft, []);
            RefreshDocument(true);
            Busy(false);
            Choose(_tool);
            Focus(FocusState.Programmatic);
        }
        catch (Exception e)
        {
            if (_closed) return;
            Finish(null);
            _app.Notify("无法打开图片：" + e.Message, true);
        }
    }

    private void Finish(EditResult? result, bool restore = true)
    {
        if (_closed) return;
        _closed = true;
        _lifetime.Cancel();
        _frame.Stop();
        _frame.Tick -= FrameTick;
        _stage.ReleasePointerCaptures();
        _photo.Source = _ink.Source = null;
        _undo.Clear(); _redo.Clear(); _pending = null;
        _source = _committed = _scratch = null!;
        _doc = null!;
        try { if (restore) _app.CloseEditor(); }
        catch (Exception e) { _app.Notify(e.Message, true); }
        finally { _completion.TrySetResult(result); }
    }

    private void Guard(Action action)
    {
        if (!CanEdit) return;
        try { action(); }
        catch (Exception e) { _app.Notify(e.Message, true); }
    }

    private void Busy(bool busy, string status = "")
    {
        _busy = busy;
        _save.IsEnabled = _controls.IsEnabled = !busy;
        _stage.IsHitTestVisible = !busy;
        _progress.IsActive = busy;
        _progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        _status.Text = status;
        _status.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task RunAsync(string status, Func<CancellationToken, Task> action)
    {
        if (!CanEdit || _drag != Drag.None) return;
        Busy(true, status);
        try { await action(_lifetime.Token); }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception e) { if (!_closed) _app.Notify(e.Message, true); }
        finally { if (!_closed) Busy(false); }
    }

    private Task SaveAsync(bool toFile) => RunAsync("正在导出 PNG…", async ct =>
    {
        var doc = _tool == EditorTool.Crop && _crop is { W: >= 1, H: >= 1 } box ? _doc.Crop(box) : _doc;
        var source = _source;
        var result = await Task.Run(async () =>
        {
            if (IsEdit && doc.Marks.Length == 0)
            {
                var pixels = EditorRenderer.Background(source, doc, doc.Width, doc.Height);
                ct.ThrowIfCancellationRequested();
                return new EditResult(await pixels.PngAsync(), null, _mode);
            }
            var overlay = new EditorPixels(doc.Width, doc.Height);
            EditorRenderer.Render(overlay, doc, ct: ct);
            ct.ThrowIfCancellationRequested();
            if (IsEdit)
            {
                var background = EditorRenderer.Background(source, doc, doc.Width, doc.Height);
                var final = EditorRenderer.Composite(background, overlay);
                ct.ThrowIfCancellationRequested();
                return new EditResult(await final.PngAsync(), null, _mode);
            }
            overlay.PrepareLayer(_mode);
            var png = await overlay.PngAsync();
            if (!IsMask && png.Length > 50 * 1024 * 1024) throw new InvalidOperationException("标注层不能超过 50 MB。");
            ct.ThrowIfCancellationRequested();
            return new EditResult(toFile ? Array.Empty<byte>() : await source.PngAsync(), png, _mode);
        }, ct);
        ct.ThrowIfCancellationRequested();
        if (!toFile) { Finish(result); return; }
        var path = await _app.SaveAsAsync((IsEdit ? "参考图" : IsMask ? "遮罩" : "标注层") + ".png");
        if (path == null || _closed) return;
        await File.WriteAllBytesAsync(path, result.Overlay ?? result.Image);
        if (!_closed) _app.Notify("已导出 PNG。");
    });

    private Task StickerAsync(bool paste) => RunAsync("正在导入贴图…", async ct =>
    {
        byte[] data;
        if (paste)
        {
            var content = Clipboard.GetContent();
            if (content.Contains(StandardDataFormats.Bitmap))
            {
                var bitmap = await content.GetBitmapAsync();
                using var stream = await bitmap.OpenReadAsync();
                using var image = stream.AsStreamForRead();
                using var bytes = new MemoryStream();
                await image.CopyToAsync(bytes, ct);
                data = bytes.ToArray();
            }
            else if (content.Contains(StandardDataFormats.StorageItems) &&
                (await content.GetStorageItemsAsync()).OfType<StorageFile>().FirstOrDefault() is { } file)
                data = await File.ReadAllBytesAsync(file.Path, ct);
            else throw new InvalidOperationException("剪贴板中没有可用的图片。");
        }
        else
        {
            var paths = await _app.PickFilesAsync(false, ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif", ".tif", ".tiff");
            if (paths.Length == 0 || _closed) return;
            data = await File.ReadAllBytesAsync(paths[0], ct);
        }
        var sticker = await Task.Run(() => EditorPixels.DecodeAsync(data, ct: ct), ct);
        ct.ThrowIfCancellationRequested();
        float scale = Math.Min(.55f * _doc.Width / sticker.Width, .55f * _doc.Height / sticker.Height);
        var half = new Vector2(sticker.Width, sticker.Height) * scale / 2;
        var mark = new EditorMark(EditorTool.Sticker, _doc.Center - half, _doc.Center + half, 1, 0) { Sticker = sticker };
        Append(mark, true);
    });

    private void Commit(EditorDocument next, int selected = -1)
    {
        if (next == _doc) return;
        _undo.Add(_doc);
        _redo.Clear();
        if (_undo.Count > 60) _undo.RemoveAt(0);
        Restore(next, selected);
    }

    private void History(bool redo)
    {
        if (_drag != Drag.None) return;
        var from = redo ? _redo : _undo;
        if (from.Count == 0) return;
        (redo ? _undo : _redo).Add(_doc);
        var next = from[^1];
        from.RemoveAt(from.Count - 1);
        Restore(next, -1);
    }

    private void Restore(EditorDocument next, int selected)
    {
        bool changed = next.BasePose != _doc.BasePose || next.Width != _doc.Width || next.Height != _doc.Height;
        _doc = next;
        _selected = selected;
        _crop = null;
        if (_tool == EditorTool.Crop) _tool = EditorTool.Select;
        RefreshDocument(changed);
        UpdateTools();
    }

    private void Append(EditorMark mark, bool select)
    {
        if (select) _tool = EditorTool.Select;
        Commit(_doc with { Marks = [.. _doc.Marks, mark] }, select ? _doc.Marks.Length : -1);
    }

    private void Replace(EditorMark mark)
    {
        if (Selected == null) return;
        var marks = _doc.Marks.ToArray();
        marks[_selected] = mark;
        Commit(_doc with { Marks = marks }, _selected);
    }

    private void DeleteSelected()
    {
        if (Selected == null) return;
        Commit(_doc with { Marks = _doc.Marks.Where((_, i) => i != _selected).ToArray() });
    }

    private void RaiseSelected()
    {
        if (Selected is not { } item || _selected == _doc.Marks.Length - 1) return;
        Commit(_doc with { Marks = [.. _doc.Marks.Where((_, i) => i != _selected), item] }, _doc.Marks.Length - 1);
    }

    private void ModifySelected(float factor = 1, float degrees = 0, bool flipX = false, bool flipY = false)
    {
        if (Selected is not { } m) return;
        var center = m.Bounds.Center;
        var delta = Matrix3x2.CreateScale(flipX ? -factor : factor, flipY ? -factor : factor, center)
            * Matrix3x2.CreateRotation(degrees * MathF.PI / 180, center);
        Replace(m.Transform(delta));
    }
}
