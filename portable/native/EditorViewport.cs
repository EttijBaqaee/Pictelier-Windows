using System.Numerics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;

namespace Pictelier;

internal sealed partial class ImageEditor
{
    private readonly Image _photo = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    private readonly Image _ink = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    private readonly Canvas _guides = new() { IsHitTestVisible = false };
    private readonly Ellipse _cursor = new()
    {
        Stroke = Paint(230, 255, 255, 255), StrokeThickness = 1.5,
        Fill = Paint(48, 40, 102, 216), IsHitTestVisible = false, Visibility = Visibility.Collapsed
    };
    private readonly RectangleGeometry _clip = new();
    private DispatcherQueueTimer _frame = null!;
    private EditorPixels _committed = null!, _scratch = null!;
    private EditorBox? _crop;
    private Vector2 _origin;
    private float _scale = 1;
    private Vector2 ViewCenter => new((float)_stage.ActualWidth / 2, (float)_stage.ActualHeight / 2);
    private Vector2 ToImage(Vector2 p) => (p - _origin) / _scale;
    private Vector2 ToView(Vector2 p) => p * _scale + _origin;
    private float FitScale => Math.Max(.0001f, Math.Min((float)(_stage.ActualWidth - 32) / _doc.Width,
        (float)(_stage.ActualHeight - 32) / _doc.Height));

    private void WireViewport()
    {
        _stage.Clip = _clip;
        _stage.Children.Add(_photo); _stage.Children.Add(_ink);
        _stage.Children.Add(_guides); _stage.Children.Add(_cursor);
        _stage.SizeChanged += (_, e) =>
        {
            _clip.Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height);
            if (_doc != null && !_closed) Fit();
        };
        _frame = DispatcherQueue.CreateTimer();
        _frame.IsRepeating = false;
        _frame.Interval = TimeSpan.FromMilliseconds(16);
        _frame.Tick += FrameTick;
        WireInput();
    }

    // Only previews are size-limited. The same marks are rendered again at native
    // resolution for export; viewport transforms never enter the document.
    private void RefreshDocument(bool changed)
    {
        _frame.Stop();
        if (changed)
        {
            float k = Math.Min(1, 2048f / Math.Max(_doc.Width, _doc.Height));
            int w = Math.Max(1, (int)MathF.Round(_doc.Width * k));
            int h = Math.Max(1, (int)MathF.Round(_doc.Height * k));
            var photo = EditorRenderer.Background(_source, _doc, w, h);
            _photo.Source = photo.WriteTo(_photo.Source as WriteableBitmap);
            _committed = new(w, h); _scratch = new(w, h);
            Fit();
        }
        EditorRenderer.Render(_committed, _doc);
        PaintInk(_committed);
    }

    private void PaintInk(EditorPixels pixels) => _ink.Source = pixels.WriteTo(_ink.Source as WriteableBitmap);

    private void QueuePreview()
    {
        if (!_frame.IsRunning) _frame.Start();
    }

    private void FrameTick(DispatcherQueueTimer sender, object args) => Guard(() =>
    {
        var mark = PendingMark();
        if (mark == null) return;
        if (_drag == Drag.Draw)
        {
            _committed.Bytes.CopyTo(_scratch.Bytes, 0);
            EditorRenderer.Render(_scratch, _doc, mark, incremental: true);
        }
        else EditorRenderer.Render(_scratch, _doc, mark, _selected);
        PaintInk(_scratch);
        DrawGuides();
    });

    private void Fit()
    {
        _scale = FitScale;
        _origin = ViewCenter - _doc.Center * _scale;
        PositionView();
    }

    private void ZoomAt(Vector2 p, float scale)
    {
        var anchor = ToImage(p);
        _scale = Math.Clamp(scale, Math.Min(.1f, FitScale * .25f), Math.Max(40, FitScale * 4));
        _origin = p - anchor * _scale;
        PositionView();
    }

    private void PositionView()
    {
        float width = _doc.Width * _scale, height = _doc.Height * _scale;
        var limit = ViewCenter * 2;
        float gapX = Math.Min(32, Math.Min(width, limit.X) / 2), gapY = Math.Min(32, Math.Min(height, limit.Y) / 2);
        _origin = Vector2.Clamp(_origin, new(gapX - width, gapY - height), limit - new Vector2(gapX, gapY));
        foreach (var image in new[] { _photo, _ink })
        {
            image.Width = width; image.Height = height;
            Place(image, _origin);
        }
        _zoomLabel.Text = _scale < .1f ? $"{_scale * 100:0.0}%" : $"{_scale * 100:0}%";
        _cursor.Visibility = Visibility.Collapsed;
        DrawGuides();
    }

    private static void Place(UIElement element, Vector2 p)
    {
        Canvas.SetLeft(element, p.X); Canvas.SetTop(element, p.Y);
    }

    private void BrushCursor(Vector2 p)
    {
        var actual = ToImage(p);
        bool visible = (_tool is EditorTool.Pen or EditorTool.Erase) && (_drag is Drag.None or Drag.Draw) && Inside(actual);
        _cursor.Visibility = Visible(visible);
        if (!visible) return;
        float size = Math.Max(3, (float)_width.Value * _scale);
        _cursor.Width = _cursor.Height = size;
        Place(_cursor, p - new Vector2(size / 2));
    }

    private void DrawGuides()
    {
        _guides.Children.Clear();
        var region = _crop ?? (_pending ?? Selected)?.Bounds;
        if (!region.HasValue || (_crop == null && _drag == Drag.Draw)) return;
        var box = region.Value;
        float width = box.W * _scale, height = box.H * _scale;
        var p = ToView(new(box.X, box.Y));
        var blue = Paint(255, 59, 130, 246);
        var white = Paint(244, 255, 255, 255);
        if (_crop != null)
        {
            _cropLabel.Text = $"裁剪后  {Math.Max(1, MathF.Round(box.W))} × {Math.Max(1, MathF.Round(box.H))} px";
            var dim = Paint(156, 10, 16, 26);
            Rect(_origin, _doc.Width * _scale, p.Y - _origin.Y, dim);
            Rect(new(_origin.X, p.Y + height), _doc.Width * _scale, (_doc.Height - box.Bottom) * _scale, dim);
            Rect(new(_origin.X, p.Y), p.X - _origin.X, height, dim);
            Rect(new(p.X + width, p.Y), (_doc.Width - box.Right) * _scale, height, dim);
            var rule = Paint(145, 255, 255, 255);
            for (int i = 1; i < 3; i++)
            {
                Rect(p + new Vector2(i * width / 3, 0), 1, height, rule);
                Rect(p + new Vector2(0, i * height / 3), width, 1, rule);
            }
        }
        Rect(p, width, height, null, _crop == null ? blue : white);
        foreach (var corner in box.Corners) Rect(ToView(corner) - new Vector2(5), 10, 10, white, blue);

        void Rect(Vector2 origin, float w, float h, Brush? fill, Brush? border = null)
        {
            if (w <= 0 || h <= 0) return;
            var shape = new Rectangle { Width = w, Height = h, Fill = fill, Stroke = border, StrokeThickness = border == null ? 0 : 1.5 };
            Place(shape, origin); _guides.Children.Add(shape);
        }
    }

    private float CropRatio => _aspect.SelectedIndex switch
    {
        1 => (float)_doc.Width / _doc.Height, 2 => 1, 3 => 4f / 3, 4 => 3f / 4,
        5 => 1.5f, 6 => 2f / 3, 7 => 16f / 9, 8 => 9f / 16, 9 => 21f / 9, _ => 0
    };

    private void ResetCrop()
    {
        float ratio = CropRatio, width = _doc.Width, height = _doc.Height;
        if (ratio == 0) { width *= .8f; height *= .8f; }
        else if (width > height * ratio) width = height * ratio;
        else height = width / ratio;
        width = Math.Clamp(MathF.Round(width), 1, _doc.Width);
        height = Math.Clamp(MathF.Round(height), 1, _doc.Height);
        _crop = new(MathF.Floor((_doc.Width - width) / 2), MathF.Floor((_doc.Height - height) / 2), width, height);
        DrawGuides();
    }

    private void ResizeCrop(Vector2 anchor, Vector2 end)
    {
        end = Vector2.Clamp(end, Vector2.Zero, new(_doc.Width, _doc.Height));
        var delta = end - anchor;
        if (CropRatio is > 0 and var ratio)
        {
            float availableW = delta.X < 0 ? anchor.X : _doc.Width - anchor.X;
            float availableH = delta.Y < 0 ? anchor.Y : _doc.Height - anchor.Y;
            float width = Math.Min(Math.Min(availableW, availableH * ratio), Math.Max(Math.Abs(delta.X), Math.Abs(delta.Y) * ratio));
            delta = new(MathF.CopySign(width, delta.X), MathF.CopySign(width / ratio, delta.Y));
        }
        var box = EditorBox.Between(anchor, anchor + delta);
        if (box.W >= 1 && box.H >= 1) _crop = box;
        DrawGuides();
    }

    private void ApplyCrop()
    {
        if (_crop is { } box) Commit(_doc.Crop(box));
    }
}
