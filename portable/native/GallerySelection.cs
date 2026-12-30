using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;

namespace Pictelier;

internal sealed partial class Gallery
{
    private readonly Canvas marquee = new() { IsHitTestVisible = false };
    private readonly Border rectangle = new() { Background = CardStyle.Paint(0x3b82f6, 46), BorderBrush = CardStyle.Paint(0x3b82f6, 144),
        BorderThickness = new(1), Visibility = Visibility.Collapsed };
    private Point? startPoint;
    private uint pointerId;
    private bool dragged, blank;
    private long ignoreClickUntil;
    private readonly HashSet<string> initial = new();

    private void OpenOrSelect(string id)
    {
        if (dragged || Environment.TickCount64 < ignoreClickUntil || busy) return;
        if (selected.Count > 0 || Pressed(VirtualKey.Control) || Pressed(VirtualKey.Shift)) ToggleSelection(id);
        else app.ShowDetail(id);
    }

    private void WireTouch(Button hit, string id)
    {
        hit.IsHoldingEnabled = true;
        hit.Holding += (_, e) => {
            if (e.HoldingState != Microsoft.UI.Input.HoldingState.Started || e.GetPosition(hit).X < 160) return;
            ignoreClickUntil = Environment.TickCount64 + 650;
            ToggleSelection(id); e.Handled = true;
        };
        hit.ManipulationMode = ManipulationModes.System | ManipulationModes.TranslateX;
        hit.ManipulationCompleted += (_, e) => {
            if (e.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse || Math.Abs(e.Cumulative.Translation.X) <= 40) return;
            ignoreClickUntil = Environment.TickCount64 + 350;
            ToggleSelection(id); e.Handled = true;
        };
    }

    private void WireSelection()
    {
        marquee.Children.Add(rectangle);
        // Buttons capture the pointer. Observe handled events too, but only
        // start a rectangle on the empty grid or the card's main hit target.
        wall.AddHandler(PointerPressedEvent, new PointerEventHandler((_, e) => {
            if (busy || e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse || !e.GetCurrentPoint(wall).Properties.IsLeftButtonPressed) return;
            var node = e.OriginalSource as DependencyObject;
            while (node != null && node != wall && node is not Button) node = VisualTreeHelper.GetParent(node);
            if (node != wall && node is not Button { Tag: "task-hit" }) return;
            blank = node == wall;
            if (blank && !wall.CapturePointer(e.Pointer)) return;
            startPoint = e.GetCurrentPoint(marquee).Position;
            pointerId = e.Pointer.PointerId;
            dragged = false; initial.Clear(); initial.UnionWith(selected);
        }), true);
        wall.AddHandler(PointerMovedEvent, new PointerEventHandler((_, e) => {
            if (startPoint is not Point start || pointerId != e.Pointer.PointerId) return;
            var point = e.GetCurrentPoint(marquee);
            if (!point.Properties.IsLeftButtonPressed) { EndDrag(); return; }
            var end = point.Position;
            if (!dragged && Math.Pow(end.X - start.X, 2) + Math.Pow(end.Y - start.Y, 2) < 36) return;
            dragged = true;
            var rect = new Rect(start, end);
            Canvas.SetLeft(rectangle, rect.Left); Canvas.SetTop(rectangle, rect.Top);
            rectangle.Width = rect.Width; rectangle.Height = rect.Height; rectangle.Visibility = Visibility.Visible;
            SelectArea(rect);
        }), true);
        wall.AddHandler(PointerReleasedEvent, new PointerEventHandler((_, e) => {
            if (startPoint == null || pointerId != e.Pointer.PointerId) return;
            if (blank && !dragged && !Pressed(VirtualKey.Control)) ClearSelection();
            EndDrag();
            if (blank) wall.ReleasePointerCapture(e.Pointer);
        }), true);
        wall.AddHandler(PointerCaptureLostEvent, new PointerEventHandler((_, e) => { if (pointerId == e.Pointer.PointerId) EndDrag(); }), true);
        wall.PointerCanceled += (_, _) => EndDrag();
    }

    private void SelectArea(Rect rect)
    {
        var selection = new HashSet<string>(initial);
        foreach (var tile in tiles)
        {
            Point p = tile.Shell.TransformToVisual(marquee).TransformPoint(default);
            if (p.X > rect.Right || p.Y > rect.Bottom || p.X + tile.Shell.ActualWidth < rect.Left || p.Y + tile.Shell.ActualHeight < rect.Top) continue;
            if (!selection.Remove(tile.Id)) selection.Add(tile.Id);
        }
        if (selected.SetEquals(selection)) return;
        selected.Clear(); selected.UnionWith(selection); anchor = -1; UpdateSelection();
    }

    private void EndDrag()
    {
        if (dragged) ignoreClickUntil = Environment.TickCount64 + 150;
        rectangle.Visibility = Visibility.Collapsed;
        startPoint = null; dragged = false; initial.Clear();
    }
}
