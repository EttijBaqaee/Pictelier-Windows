using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Markup;
using ShapePath = Microsoft.UI.Xaml.Shapes.Path;

namespace Pictelier;

// Native equivalents of the gallery's Tailwind colors and outline icons. Only
// fixed application paths are parsed, never a label, a prompt or server input.
internal static class CardStyle
{
    public static SolidColorBrush Paint(int rgb, byte alpha = 255) =>
        ViewerUi.Tint(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    public static bool Dark(FrameworkElement e) => e.ActualTheme == ElementTheme.Dark;
    public static string L(string zh, string en) => Localize.English ? en : zh;
    public static void Theme(FrameworkElement element, Action<bool> render)
    {
        element.ActualThemeChanged += (_, _) => render(Dark(element));
        render(Dark(element));
    }

    public static Border Panel(UIElement content, double radius = 12, double padding = 0)
    {
        var panel = new Border { Child = content, CornerRadius = new(radius), Padding = new(padding), BorderThickness = new(1) };
        Theme(panel, dark => {
            panel.Background = Paint(dark ? 0x18181b : 0xffffff);
            panel.BorderBrush = dark ? Paint(0xffffff, 22) : Paint(0xe4e4e7);
        });
        return panel;
    }

    public static Button Flat(string hint, object content, Action click, double size = 0)
    {
        var button = new Button { Content = content, Padding = new(0), BorderThickness = new(0),
            Background = Paint(0, 0), CornerRadius = new(8), MinHeight = 0, MinWidth = 0 };
        if (size > 0) button.Width = button.Height = size;
        button.Click += (_, _) => click();
        return ViewerUi.Hint(button, hint);
    }

    internal enum Mark { Star, Archive, Reuse, Edit, Delete, Eye, Hide, Tick, Clock, Search, Add, Send, Close }
    private static readonly Dictionary<Mark, DataTemplate> shapes = new();
    public static Viewbox Icon(Mark name, double size, int rgb, bool solid = false)
    {
        if (!shapes.TryGetValue(name, out var shape))
        {
            var path = name switch {
                Mark.Star => "M11.05 2.93 C11.35 2 12.65 2 12.95 2.93 L14.47 7.6 Q14.7 8.29 15.42 8.29 H20.34 Q22.18 8.29 20.93 10.1 L16.95 12.99 Q16.35 13.4 16.59 14.11 L18.1 18.78 Q18.6 20.56 16.57 19.9 L12.59 17.01 Q12 16.6 11.41 17.01 L7.43 19.9 Q5.4 20.56 5.9 18.78 L7.41 14.11 Q7.65 13.4 7.05 12.99 L3.07 10.1 Q1.82 8.29 3.66 8.29 H8.58 Q9.3 8.29 9.53 7.6 Z",
                Mark.Archive => "M5 4 H19 Q20 4 20 5 V8 Q20 9 19 9 H5 Q4 9 4 8 V5 Q4 4 5 4 Z M6 9 V19 Q6 20 7 20 H17 Q18 20 18 19 V9 M10 13 H14",
                Mark.Reuse => "M3 10 H13 A8 8 0 0 1 21 18 V20 M3 10 L9 16 M3 10 L9 4",
                Mark.Edit => "M11 5 H6 A2 2 0 0 0 4 7 V18 A2 2 0 0 0 6 20 H17 A2 2 0 0 0 19 18 V13 M17.586 3.586 A2 2 0 1 1 20.414 6.414 L11.828 15 H9 V12.172 Z",
                Mark.Delete => "M19 7 L18.13 19.14 Q18 21 16.138 21 H7.86 Q6 21 5.87 19.14 L5 7 M10 11 V17 M14 11 V17 M15 7 V4 Q15 3 14 3 H10 Q9 3 9 4 V7 M4 7 H20",
                Mark.Hide => "M3 3 L21 21 M10.6 10.6 A2 2 0 0 0 13.4 13.4 M9.9 5.2 Q11 5 12 5 C18.5 5 22 12 22 12 Q20.7 14.4 18.9 16.2 M6.1 6.7 Q3.6 8.9 2 12 C2 12 5.5 19 12 19 Q14.5 19 16.7 17.9",
                Mark.Eye => "M2 12 C2 12 5.5 6 12 6 C18.5 6 22 12 22 12 C22 12 18.5 18 12 18 C5.5 18 2 12 2 12 Z M9 12 A3 3 0 1 1 15 12 A3 3 0 1 1 9 12",
                Mark.Tick => "M5 13 L9 17 L19 7",
                Mark.Clock => "M12 8 V12 L15 15 M3 12 A9 9 0 1 1 21 12 A9 9 0 1 1 3 12",
                Mark.Search => "M21 21 L15.5 15.5 M3 10 A7 7 0 1 1 17 10 A7 7 0 1 1 3 10",
                Mark.Add => "M5 12 H19 M12 5 V19",
                Mark.Send => "M13 7 L18 12 L13 17 M18 12 H6",
                _ => "M6 6 L18 18 M6 18 L18 6"
            };
            // WinUI geometry is owned by its Path. Cache the fixed template,
            // never the Geometry or the visual already attached to another icon.
            shapes[name] = shape = (DataTemplate)XamlReader.Load("<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><Path Width='24' Height='24' Stretch='None' StrokeLineJoin='Round' StrokeStartLineCap='Round' StrokeEndLineCap='Round' Data='" + path + "'/></DataTemplate>");
        }
        var pen = Paint(rgb);
        var stroke = (ShapePath)shape.LoadContent();
        stroke.StrokeThickness = name == Mark.Tick ? 3 : 2;
        stroke.Stroke = pen;
        if (solid) stroke.Fill = pen;
        return new Viewbox { Width = size, Height = size, Child = stroke };
    }

    public static Button ActionIcon(string label, Mark mark, Action click, bool active = false)
    {
        int accent = mark switch { Mark.Star => 0xfacc15, Mark.Archive => 0x64748b, Mark.Edit => 0x22c55e,
            Mark.Delete => 0xef4444, _ => 0x3b82f6 };
        var icon = Icon(mark, 16, active ? accent : 0x9ca3af, active);
        var b = Flat(label, icon, click, 28);
        b.Tag = mark.ToString(); b.CornerRadius = new(6);
        b.Resources["ButtonBackgroundPointerOver"] = Paint(accent, 26);
        var pen = (SolidColorBrush)((ShapePath)icon.Child).Stroke;
        b.PointerEntered += (_, _) => pen.Color = Paint(accent).Color;
        b.PointerExited += (_, _) => pen.Color = Paint(active ? accent : 0x9ca3af).Color;
        return b;
    }

    public static ScrollViewer Rail(UIElement content) => new() { Content = content, HorizontalScrollMode = ScrollMode.Enabled,
        VerticalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalContentAlignment = VerticalAlignment.Center,
        ZoomMode = ZoomMode.Disabled, IsTabStop = false };

    // The presenter has no ScrollBar template, including on pointer hover or
    // with always-visible system bars. Only the separate row can draw a thumb.
    public static Grid TagStrip(Microsoft.UI.Xaml.Controls.Primitives.ScrollPresenter rail)
    {
        var track = new Grid { Height = 6, Background = Paint(0, 0) };
        var thumb = new Border { Height = 4, CornerRadius = new(2), HorizontalAlignment = HorizontalAlignment.Left };
        track.Children.Add(thumb);
        Theme(thumb, dark => thumb.Background = Paint(dark ? 0x71717a : 0x9ca3af, 140));
        void Sync()
        {
            double w = track.ActualWidth;
            bool overflow = w > 0 && rail.ScrollableWidth > 0;
            track.IsHitTestVisible = overflow;
            thumb.Visibility = overflow ? Visibility.Visible : Visibility.Collapsed;
            if (!overflow) return;
            thumb.Width = Math.Min(w, Math.Max(18, w * rail.ViewportWidth / rail.ExtentWidth));
            thumb.Margin = new((w - thumb.Width) * rail.HorizontalOffset / rail.ScrollableWidth, 0, 0, 0);
        }
        track.SizeChanged += (_, _) => Sync();
        rail.ExtentChanged += (_, _) => Sync();
        rail.ViewChanged += (_, _) => Sync();
        rail.Loaded += (_, _) => Sync();
        double grab = 0;
        void Seek(double x)
        {
            double span = track.ActualWidth - thumb.Width;
            if (span > 0) rail.ScrollTo(Math.Clamp((x - grab) / span, 0, 1) * rail.ScrollableWidth, 0,
                new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
        }
        track.PointerPressed += (_, e) => {
            var p = e.GetCurrentPoint(track);
            if (!p.Properties.IsLeftButtonPressed || !track.CapturePointer(e.Pointer)) return;
            grab = p.Position.X - thumb.Margin.Left;
            if (grab < 0 || grab > thumb.Width) grab = thumb.Width / 2;
            Seek(p.Position.X); e.Handled = true;
        };
        track.PointerMoved += (_, e) => {
            if (track.PointerCaptures?.Any(p => p.PointerId == e.Pointer.PointerId) == true) Seek(e.GetCurrentPoint(track).Position.X);
        };
        track.PointerReleased += (_, e) => track.ReleasePointerCapture(e.Pointer);
        var strip = ViewerUi.Rows((rail, false), (track, false));
        strip.RowSpacing = 3;
        strip.Tag = "card-parameters";
        return strip;
    }

    public static Border Tag(string text, string? tip = null, int color = 0, bool mismatch = false)
    {
        var label = ViewerUi.Line(text, 12);
        var tag = new Border { Child = label, CornerRadius = new(4), Padding = new(6, 2, 6, 2),
            VerticalAlignment = VerticalAlignment.Center, MaxWidth = 222 };
        Theme(tag, dark => {
            tag.Background = mismatch ? (dark ? Paint(0xeab308, 54) : Paint(0xfef9c3)) : color != 0 ? Paint(color, 38)
                : dark ? Paint(0xffffff, 16) : Paint(0xf3f4f6);
            label.Foreground = Paint(mismatch ? dark ? 0xfde047 : 0x854d0e : color != 0 ? Tone(color, dark) : dark ? 0xd1d5db : 0x6b7280);
        });
        return ViewerUi.Hint(tag, tip ?? text);
    }

    private static int Tone(int color, bool dark)
    {
        int Adjust(int part) => dark ? (part + 255) / 2 : part * 2 / 3;
        return Adjust(color >> 16) << 16 | Adjust(color >> 8 & 255) << 8 | Adjust(color & 255);
    }
    private static readonly (string Name, int Color)[] colors = [("rose",0xf43f5e),("orange",0xf97316),("amber",0xf59e0b),
        ("lime",0x84cc16),("emerald",0x10b981),("cyan",0x06b6d4),("sky",0x0ea5e9),("blue",0x3b82f6),("violet",0x8b5cf6),("fuchsia",0xd946ef)];
    public static int ProviderColor(JsonObject task)
    {
        var key = task.Str("providerProfileTagColor");
        foreach (var color in colors) if (key == color.Name) return color.Color;
        uint hash = 0;
        foreach (char c in task.Str("providerProfileId", task.Str("providerProfileName"))) hash = unchecked(hash * 33 + c);
        return colors[hash % colors.Length].Color;
    }
    public static (string Requested, string Display, bool Changed) Parameter(JsonObject task, string key, JsonObject? actualForImage = null)
    {
        var p = task.Obj("params");
        bool google = task.Str("providerProfileApiMode") == "gemini";
        string requested = google && key == "output_format" ? "auto" : google && key == "size" && p.Str("size_tier") != ""
            ? p.Str("size_tier") : p.Str(key, key == "n" ? "1" : "auto");
        int count = task.Arr("outputImages").Count;
        var values = key == "n" || actualForImage == null ? task.Obj("actualParams") : actualForImage;
        string actual = key == "n" && count > 0 ? count.ToString() : values.Str(key, requested);
        return (requested, actual, requested != "auto" && actual != requested);
    }
}

// A single selected item, without ComboBox chrome or a hidden input control.
internal sealed partial class Segments : UserControl
{
    private readonly List<Button> buttons = [];
    private int index;
    private readonly bool contrast;
    public event EventHandler? SelectionChanged;
    public int SelectedIndex
    {
        get => index;
        set {
            if (value == index || value < 0 || value >= buttons.Count) return;
            index = value; Render(); SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }
    public Segments(string[] labels, double height = 44, bool contrast = false)
    {
        this.contrast = contrast;
        HorizontalContentAlignment = HorizontalAlignment.Stretch; VerticalContentAlignment = VerticalAlignment.Stretch;
        var row = new Grid();
        foreach (string label in labels)
        {
            int i = buttons.Count;
            var option = CardStyle.Flat(label, label, () => SelectedIndex = i);
            option.HorizontalAlignment = HorizontalAlignment.Stretch; option.VerticalAlignment = VerticalAlignment.Stretch;
            option.FontSize = height <= 32 ? 12 : 14;
            row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            Grid.SetColumn(option, i); row.Children.Add(option); buttons.Add(option);
        }
        Height = height;
        Content = CardStyle.Panel(row, height <= 32 ? 9 : 12, height <= 32 ? 2 : 3);
        CardStyle.Theme(this, _ => Render());
    }
    private void Render()
    {
        bool dark = CardStyle.Dark(this);
        for (int i = 0; i < buttons.Count; i++)
        {
            var b = buttons[i]; bool on = index == i;
            b.Foreground = CardStyle.Paint(!on ? dark ? 0xa1a1aa : 0x71717a : contrast ? dark ? 0x18181b : 0xffffff : dark ? 0x93c5fd : 0x2563eb);
            b.Background = !on ? CardStyle.Paint(0, 0) : contrast ? CardStyle.Paint(dark ? 0xffffff : 0x18181b)
                : dark ? CardStyle.Paint(0x3b82f6, 26) : CardStyle.Paint(0xeff6ff);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(b, on ? CardStyle.L("已选中", "Selected") : "");
        }
    }
}
