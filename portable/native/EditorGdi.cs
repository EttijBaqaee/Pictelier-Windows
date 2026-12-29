using System.Numerics;
using System.Runtime.InteropServices;

namespace Pictelier;

internal sealed partial class EditorRenderer
{
    private const string Gdi = "gdiplus.dll";
    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInput { public uint Version; public nint Callback; public int NoThread, NoCodecs; }
    [StructLayout(LayoutKind.Sequential)]
    private struct RectF { public float X, Y, W, H; }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdiplusStartup(out nint token, ref StartupInput input, nint output);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern void GdiplusShutdown(nint token);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipCreateBitmapFromScan0(int w, int h, int stride, int pixelFormat, nint scan, out nint bmp);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipDisposeImage(nint image);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipGetImageGraphicsContext(nint image, out nint g);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipDeleteGraphics(nint g);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipSetPageUnit(nint g, int unit);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipSetSmoothingMode(nint g, int mode);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipSetPixelOffsetMode(nint g, int mode);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipSetInterpolationMode(nint g, int mode);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipSetCompositingMode(nint g, int mode);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipSetTextRenderingHint(nint g, int hint);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipDrawImageRect(nint g, nint image, float x, float y, float w, float h);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipCreateMatrix2(float xx, float xy, float yx, float yy, float x, float y, out nint matrix);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipSetWorldTransform(nint g, nint matrix);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipDeleteMatrix(nint matrix);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipCreatePen1(uint color, float width, int unit, out nint pen);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipSetPenStartCap(nint pen, int cap);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipSetPenEndCap(nint pen, int cap);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipSetPenLineJoin(nint pen, int join);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipDeletePen(nint pen);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipCreateSolidFill(uint color, out nint brush);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipDeleteBrush(nint brush);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipFillEllipse(nint g, nint brush, float x, float y, float w, float h);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipDrawEllipse(nint g, nint pen, float x, float y, float w, float h);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipFillRectangle(nint g, nint brush, float x, float y, float w, float h);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipDrawRectangle(nint g, nint pen, float x, float y, float w, float h);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipDrawLines(nint g, nint pen, [In] Vector2[] points, int count);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipDrawPolygon(nint g, nint pen, [In] Vector2[] points, int count);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipFillPolygon(nint g, nint brush, [In] Vector2[] points, int count, int mode);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi, ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GdipCreateFontFamilyFromName(string name, nint collection, out nint family);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipGetGenericFontFamilySansSerif(out nint family);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipDeleteFontFamily(nint family);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipCreateFont(nint family, float size, int style, int unit, out nint font);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi)] private static extern int GdipDeleteFont(nint font);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi, ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GdipDrawString(nint g, string text, int length, nint font, ref RectF rect, nint format, nint brush);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Gdi, ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GdipMeasureString(nint g, string text, int length, nint font, ref RectF rect, nint format, out RectF bounds, out int fitted, out int lines);
}
