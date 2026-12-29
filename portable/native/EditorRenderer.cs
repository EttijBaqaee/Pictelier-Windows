using System.Numerics;
using System.Runtime.InteropServices;

namespace Pictelier;

// Windows' built-in GDI+ flat API. The renderer owns no HWND or persistent
// device context: a bitmap is pinned only during a synchronous rendering pass.
internal sealed partial class EditorRenderer : IDisposable
{
    private static readonly nint Token;
    private readonly Surface _surface;
    private nint _g;

    static EditorRenderer()
    {
        var input = new StartupInput { Version = 1 };
        Check(GdiplusStartup(out Token, ref input, 0));
        AppDomain.CurrentDomain.ProcessExit += (_, _) => GdiplusShutdown(Token);
    }

    private static void Check(int status)
    {
        if (status != 0) throw new InvalidOperationException($"Windows 图片绘制失败（{status}）。");
    }

    private sealed class Surface : IDisposable
    {
        private GCHandle _pin;
        public readonly nint Bitmap;
        public Surface(EditorPixels target)
        {
            _pin = GCHandle.Alloc(target.Bytes, GCHandleType.Pinned);
            try
            {
                const int format32bppPArgb = 0x000E200B;
                Check(GdipCreateBitmapFromScan0(target.Width, target.Height, target.Width * 4,
                    format32bppPArgb, _pin.AddrOfPinnedObject(), out Bitmap));
            }
            catch { _pin.Free(); throw; }
        }
        public void Dispose()
        {
            if (!_pin.IsAllocated) return;
            GdipDisposeImage(Bitmap);
            _pin.Free();
        }
    }

    private EditorRenderer(EditorPixels target)
    {
        _surface = new Surface(target);
        try
        {
            Check(GdipGetImageGraphicsContext(_surface.Bitmap, out _g));
            Check(GdipSetPageUnit(_g, 2)); // UnitPixel
            Check(GdipSetSmoothingMode(_g, 4));
            Check(GdipSetPixelOffsetMode(_g, 4)); // pixel centres at (x+.5,y+.5)
            Check(GdipSetTextRenderingHint(_g, 4)); // greyscale, not ClearType on alpha
        }
        catch { Dispose(); throw; }
    }

    public void Dispose()
    {
        if (_g != 0) { GdipDeleteGraphics(_g); _g = 0; }
        _surface.Dispose();
    }

    private void Transform(Matrix3x2 m)
    {
        Check(GdipCreateMatrix2(m.M11, m.M12, m.M21, m.M22, m.M31, m.M32, out var matrix));
        try { Check(GdipSetWorldTransform(_g, matrix)); }
        finally { GdipDeleteMatrix(matrix); }
    }

    private void Image(EditorPixels pixels, EditorBox rect, bool exact = false)
    {
        using var src = new Surface(pixels);
        Check(GdipSetInterpolationMode(_g, exact ? 5 : 7)); // nearest or HQ bicubic
        Check(GdipDrawImageRect(_g, src.Bitmap, rect.X, rect.Y, rect.W, rect.H));
    }

    public static EditorPixels Background(EditorPixels source, EditorDocument doc, int width, int height)
    {
        if (doc.BasePose.IsIdentity && source.Width == width && source.Height == height &&
            doc.Width == width && doc.Height == height) return source;
        var bitmap = new EditorPixels(width, height);
        using var g = new EditorRenderer(bitmap);
        g.Transform(doc.BasePose * Matrix3x2.CreateScale((float)width / doc.Width, (float)height / doc.Height));
        g.Image(source, new(0, 0, source.Width, source.Height), doc.Width == width && doc.Height == height);
        return bitmap;
    }

    public static void Render(EditorPixels target, EditorDocument doc, EditorMark? extra = null,
        int replaceIndex = -1, bool incremental = false, CancellationToken ct = default)
    {
        var scale = Matrix3x2.CreateScale((float)target.Width / doc.Width, (float)target.Height / doc.Height);
        if (!incremental)
        {
            if (scale.IsIdentity && doc.Draft != null) doc.Draft.Bytes.CopyTo(target.Bytes, 0);
            else Array.Clear(target.Bytes);
            if (doc.Marks.Length == 0 && extra == null && (scale.IsIdentity || doc.Draft == null)) return;
        }
        using var g = new EditorRenderer(target);
        if (!incremental)
        {
            if (!scale.IsIdentity && doc.Draft is { } draft)
            {
                g.Transform(scale);
                g.Image(draft, new(0, 0, doc.Width, doc.Height));
            }
            for (int i = 0; i < doc.Marks.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                g.Draw(i == replaceIndex && extra != null ? extra : doc.Marks[i], scale);
            }
        }
        if (replaceIndex < 0 && extra != null) g.Draw(extra, scale);
    }

    public static EditorPixels Composite(EditorPixels source, EditorPixels overlay, bool mask = false, int maxWidth = 0)
    {
        if (mask)
            for (int i = 0; i < overlay.Bytes.Length; i++) overlay.Bytes[i] = (byte)((overlay.Bytes[i] * 58 + 50) / 100);
        float scale = maxWidth > 0 ? Math.Min(1f, (float)maxWidth / Math.Max(source.Width, source.Height)) : 1;
        int w = Math.Max(1, (int)MathF.Round(source.Width * scale)), h = Math.Max(1, (int)MathF.Round(source.Height * scale));
        var result = new EditorPixels(w, h);
        using var g = new EditorRenderer(result);
        g.Image(source, new(0, 0, w, h), scale == 1);
        g.Image(overlay, new(0, 0, w, h), scale == 1);
        return result;
    }

    private void Draw(EditorMark m, Matrix3x2 scale)
    {
        Transform(m.Pose * scale);
        bool erase = m.Tool == EditorTool.Erase;
        // SourceCopy with a transparent brush erases only the ink layer, never the photo.
        Check(GdipSetCompositingMode(_g, erase ? 1 : 0));
        var r = m.LocalBounds;
        if (m.Sticker != null) { Image(m.Sticker, r); return; }
        uint color = erase ? 0 : m.Color;
        nint pen = 0, brush = 0;
        try
        {
            Check(GdipCreateSolidFill(color, out brush));
            Check(GdipCreatePen1(color, m.Width, 0, out pen));
            Check(GdipSetPenStartCap(pen, 2));
            Check(GdipSetPenEndCap(pen, 2));
            Check(GdipSetPenLineJoin(pen, 2));
            switch (m.Tool)
            {
                case EditorTool.Pen:
                case EditorTool.Erase:
                    if (m.Points.Length < 2)
                        Check(GdipFillEllipse(_g, brush, m.Start.X - m.Width / 2, m.Start.Y - m.Width / 2, m.Width, m.Width));
                    else Check(GdipDrawLines(_g, pen, m.Points, m.Points.Length));
                    break;
                case EditorTool.Arrow:
                case EditorTool.Line:
                    var d = m.End - m.Start;
                    float length = d.Length();
                    if (length < .01f) break;
                    Check(GdipDrawLines(_g, pen, [m.Start, m.End], 2));
                    if (m.Tool != EditorTool.Arrow) break;
                    var head = d / length * Math.Min(length * .7f, 3 * m.Width);
                    var centre = m.End - head * .8660254f;
                    var wing = new Vector2(-head.Y, head.X) * .5f;
                    Check(GdipDrawLines(_g, pen, [centre + wing, m.End, centre - wing], 3));
                    break;
                case EditorTool.Box when r.W > 0 && r.H > 0:
                    Check(m.Filled ? GdipFillRectangle(_g, brush, r.X, r.Y, r.W, r.H) : GdipDrawRectangle(_g, pen, r.X, r.Y, r.W, r.H));
                    break;
                case EditorTool.Oval when r.W > 0 && r.H > 0:
                    Check(m.Filled ? GdipFillEllipse(_g, brush, r.X, r.Y, r.W, r.H) : GdipDrawEllipse(_g, pen, r.X, r.Y, r.W, r.H));
                    break;
                case EditorTool.Triangle when r.W > 0 && r.H > 0:
                    Vector2[] vertices = [new(r.Center.X, r.Y), new(r.Right, r.Bottom), new(r.X, r.Bottom)];
                    Check(m.Filled ? GdipFillPolygon(_g, brush, vertices, 3, 0) : GdipDrawPolygon(_g, pen, vertices, 3));
                    break;
                case EditorTool.Text:
                    Text(m, brush);
                    break;
            }
        }
        finally
        {
            if (pen != 0) GdipDeletePen(pen);
            if (brush != 0) GdipDeleteBrush(brush);
        }
    }

    public static EditorMark Measure(EditorMark text)
    {
        using var g = new EditorRenderer(new EditorPixels(1, 1));
        return text with { End = text.Start + g.Text(text, 0) };
    }

    private Vector2 Text(EditorMark m, nint brush)
    {
        nint font = 0, family = 0;
        try
        {
            if (GdipCreateFontFamilyFromName("Microsoft YaHei UI", 0, out family) != 0)
                Check(GdipGetGenericFontFamilySansSerif(out family));
            int style = (m.Bold ? 1 : 0) | (m.Italic ? 2 : 0);
            Check(GdipCreateFont(family, m.FontSize, style, 2, out font));
            var rect = new RectF { X = m.Start.X, Y = m.Start.Y };
            if (brush != 0)
            {
                Check(GdipDrawString(_g, m.Text, m.Text.Length, font, ref rect, 0, brush));
                return default;
            }
            Check(GdipMeasureString(_g, m.Text, m.Text.Length, font, ref rect, 0, out var bounds, out _, out _));
            return new(bounds.W, bounds.H);
        }
        finally
        {
            if (font != 0) GdipDeleteFont(font);
            if (family != 0) GdipDeleteFontFamily(family);
        }
    }
}
