using System.Numerics;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;

namespace Pictelier;

internal sealed partial class ImageEditor
{
    private enum Drag { None, Draw, Pan, Pinch, Move, Scale, CropSize, CropMove }
    private Drag _drag;
    private readonly Dictionary<uint, Vector2> _pointers = [];
    private readonly List<Vector2> _stroke = [];
    private Vector2 _down, _anchor, _panOrigin;
    private float _pinchDistance, _pinchScale;
    private EditorMark? _pending;
    private EditorBox? _cropBefore;

    private static bool Down(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;
    private static Vector2 At(Windows.Foundation.Point point) => new((float)point.X, (float)point.Y);
    private bool Inside(Vector2 p) => p.X >= 0 && p.Y >= 0 && p.X <= _doc.Width && p.Y <= _doc.Height;
    private void WireInput()
    {
        _stage.PointerPressed += (_, e) => Guard(() => Press(e));
        _stage.PointerMoved += (_, e) => Guard(() => Move(e));
        _stage.PointerReleased += (_, e) => Guard(() => Release(e, false));
        _stage.PointerCanceled += (_, e) => Guard(() => Release(e, true));
        _stage.PointerCaptureLost += (_, e) => Guard(() => Release(e, true));
        _stage.PointerExited += (_, _) => _cursor.Visibility = Visibility.Collapsed;
        _stage.PointerWheelChanged += (_, e) => Guard(() =>
        {
            if (_drag != Drag.None) return;
            var point = e.GetCurrentPoint(_stage);
            ZoomAt(At(point.Position), _scale * MathF.Pow(1.15f, point.Properties.MouseWheelDelta / 120f));
            e.Handled = true;
        });
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                if (_drag != Drag.None) { Guard(CancelGesture); return; }
                if (CanEdit && _tool == EditorTool.Crop) { Choose(EditorTool.Select); return; }
                Finish(null);
                return;
            }
            Guard(() => HandleKey(e));
        };
    }

    private void HandleKey(KeyRoutedEventArgs e)
    {
        if (_drag != Drag.None) return;
        bool ctrl = Down(VirtualKey.Control);
        if (ctrl && e.Key == VirtualKey.S) { e.Handled = true; _ = SaveAsync(false); return; }
        if (_text.FocusState != FocusState.Unfocused || e.OriginalSource is TextBox) return;
        switch (e.Key)
        {
            case VirtualKey.Z when ctrl: History(Down(VirtualKey.Shift)); break;
            case VirtualKey.Y when ctrl: History(true); break;
            case VirtualKey.V when ctrl && IsEdit: _ = StickerAsync(true); break;
            case VirtualKey.Delete when Selected != null: DeleteSelected(); break;
            case VirtualKey.Enter when _tool == EditorTool.Crop: ApplyCrop(); break;
            case VirtualKey.Number0 when ctrl: Fit(); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Press(PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(_stage);
        var screen = At(point.Position);
        var p = ToImage(screen);
        bool pan = _tool == EditorTool.Pan || Down(VirtualKey.Space) || point.Properties.IsMiddleButtonPressed || point.Properties.IsRightButtonPressed;
        if (_pointers.Count >= 2 || _pointers.ContainsKey(e.Pointer.PointerId)) return;
        if (_pointers.Count == 0 && !pan && !Inside(p) && _tool != EditorTool.Crop && Selected == null) return;
        if (!_stage.CapturePointer(e.Pointer)) return;
        _pointers[e.Pointer.PointerId] = screen;
        e.Handled = true;
        Focus(FocusState.Programmatic);
        if (_pointers.Count == 2)
        {
            DiscardPreview();
            _drag = Drag.Pinch;
            var pair = _pointers.Values.ToArray();
            _anchor = ToImage((pair[0] + pair[1]) / 2);
            _pinchDistance = Math.Max(1, Vector2.Distance(pair[0], pair[1]));
            _pinchScale = _scale;
            return;
        }
        _down = screen;
        _anchor = p;
        _cropBefore = _crop;
        if (pan) { _drag = Drag.Pan; _panOrigin = _origin; return; }
        ShowInk();
        if (_tool == EditorTool.Crop && _crop is { } crop)
        {
            var corners = crop.Corners;
            int hit = Array.FindIndex(corners, c => Vector2.Distance(ToView(c), screen) <= 14);
            if (hit >= 0) { _anchor = corners[(hit + 2) % 4]; _drag = Drag.CropSize; }
            else if (crop.Contains(p)) _drag = Drag.CropMove;
            else { _anchor = Vector2.Clamp(p, Vector2.Zero, new(_doc.Width, _doc.Height)); _drag = Drag.CropSize; }
            return;
        }
        if (_tool == EditorTool.Select)
        {
            if (Selected is { } old && old.Bounds.Corners.Any(c => Vector2.Distance(ToView(c), screen) <= 12))
            {
                _anchor = old.Bounds.Center;
                _drag = Drag.Scale;
                return;
            }
            _selected = Array.FindLastIndex(_doc.Marks, m => m.Tool != EditorTool.Erase && m.Hit(p, 5 / _scale));
            if (Selected is { } item) { ReadStyle(item); _drag = Drag.Move; }
            UpdateTools();
            return;
        }
        var tool = _tool == EditorTool.Pen && (Down(VirtualKey.Menu) || point.Properties.IsEraser) ? EditorTool.Erase : _tool;
        if (tool == EditorTool.Text && string.IsNullOrWhiteSpace(_text.Text))
        {
            _app.Notify("请先填写文字内容，再在图片上点按放置。");
            _text.Focus(FocusState.Programmatic);
            return;
        }
        _pending = StyleMark(new(tool, p, p, 1, 0));
        _drag = Drag.Draw;
        if (tool is EditorTool.Pen or EditorTool.Erase) _stroke.Add(p);
        QueuePreview();
    }

    private void Move(PointerRoutedEventArgs e)
    {
        var screen = At(e.GetCurrentPoint(_stage).Position);
        BrushCursor(screen);
        if (!_pointers.ContainsKey(e.Pointer.PointerId)) return;
        e.Handled = true;
        _pointers[e.Pointer.PointerId] = screen;
        if (_drag == Drag.Pinch)
        {
            var pair = _pointers.Values.ToArray();
            if (pair.Length != 2) return;
            var middle = (pair[0] + pair[1]) / 2;
            _scale = Math.Clamp(_pinchScale * Vector2.Distance(pair[0], pair[1]) / _pinchDistance,
                Math.Min(.1f, FitScale * .25f), Math.Max(40, FitScale * 4));
            _origin = middle - _anchor * _scale;
            PositionView();
            return;
        }
        if (_stroke.Count > 0)
        {
            var points = e.GetIntermediatePoints(_stage);
            for (int i = points.Count - 1; i >= 0; i--)
                AddSample(ToImage(At(points[i].Position)));
        }
        UpdateDrag(screen);
    }

    private void AddSample(Vector2 point)
    {
        if (Vector2.DistanceSquared(point, _stroke[^1]) * _scale * _scale > .05f) _stroke.Add(point);
    }

    private void UpdateDrag(Vector2 screen)
    {
        var p = ToImage(screen);
        var delta = (screen - _down) / _scale;
        switch (_drag)
        {
            case Drag.Pan:
                _origin = _panOrigin + screen - _down;
                PositionView();
                break;
            case Drag.CropMove when _cropBefore is { } before:
                _crop = before with
                {
                    X = Math.Clamp(before.X + delta.X, 0, Math.Max(0, _doc.Width - before.W)),
                    Y = Math.Clamp(before.Y + delta.Y, 0, Math.Max(0, _doc.Height - before.H))
                };
                DrawGuides();
                break;
            case Drag.CropSize:
                if (Vector2.DistanceSquared(screen, _down) > 1) ResizeCrop(_anchor, p);
                break;
            case Drag.Move when Selected is { } item:
                if (_pending == null && delta.LengthSquared() < .0001f) break;
                _pending = item.Transform(Matrix3x2.CreateTranslation(delta));
                QueuePreview();
                break;
            case Drag.Scale when Selected is { } selection:
                float ratio = Vector2.Distance(p, _anchor) / Math.Max(.001f, Vector2.Distance(ToImage(_down), _anchor));
                _pending = selection.Transform(Matrix3x2.CreateScale(Math.Clamp(ratio, .05f, 20), _anchor));
                QueuePreview();
                break;
            case Drag.Draw when _pending is { } drawing:
                if (_stroke.Count > 0) AddSample(p);
                else if (drawing.Tool == EditorTool.Text) _pending = drawing with { Pose = Matrix3x2.CreateTranslation(delta) };
                else _pending = drawing with { End = p };
                QueuePreview();
                break;
        }
    }

    private EditorMark? PendingMark() => _pending != null && _stroke.Count > 0
        ? _pending with { Points = _stroke.ToArray() } : _pending;

    private void Release(PointerRoutedEventArgs e, bool cancel)
    {
        if (!_pointers.Remove(e.Pointer.PointerId)) return;
        if (!cancel) _stage.ReleasePointerCapture(e.Pointer);
        if (_drag == Drag.Pinch && _pointers.Count == 1)
        {
            _drag = Drag.Pan; _panOrigin = _origin; _down = _pointers.Values.First();
            return;
        }
        if (cancel) { CancelGesture(); return; }
        var drag = _drag;
        UpdateDrag(At(e.GetCurrentPoint(_stage).Position));
        var mark = PendingMark();
        _frame.Stop();
        _pending = null; _stroke.Clear(); _drag = Drag.None;
        if (mark == null) return;
        if (drag == Drag.Draw)
        {
            if (mark.Tool is EditorTool.Box or EditorTool.Oval or EditorTool.Triangle && (mark.LocalBounds.W < 1 || mark.LocalBounds.H < 1) ||
                mark.Tool is EditorTool.Arrow or EditorTool.Line && Vector2.Distance(mark.Start, mark.End) < 1)
            {
                PaintInk(_committed);
                return;
            }
            Append(mark, mark.Tool == EditorTool.Text || (IsEdit && mark.Tool != EditorTool.Pen && mark.Tool != EditorTool.Erase));
        }
        else if (drag is Drag.Move or Drag.Scale) Replace(mark);
    }

    private void DiscardPreview()
    {
        _frame.Stop();
        if (_pending != null) PaintInk(_committed);
        if (_drag is Drag.CropSize or Drag.CropMove) _crop = _cropBefore;
        _pending = null; _stroke.Clear(); _drag = Drag.None;
        DrawGuides();
    }

    private void CancelGesture()
    {
        _pointers.Clear();
        _stage.ReleasePointerCaptures();
        DiscardPreview();
    }
}
