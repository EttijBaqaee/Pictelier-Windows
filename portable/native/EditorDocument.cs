using System.Numerics;

namespace Pictelier;

internal sealed record EditResult(byte[] Image, byte[]? Overlay, string Mode);

internal enum EditorTool { Select, Pan, Crop, Pen, Erase, Line, Arrow, Box, Oval, Triangle, Text, Sticker }

internal readonly record struct EditorBox(float X, float Y, float W, float H)
{
    public float Right => X + W;
    public float Bottom => Y + H;
    public Vector2 Center => new(X + W / 2, Y + H / 2);
    public Vector2[] Corners => [new(X, Y), new(Right, Y), new(Right, Bottom), new(X, Bottom)];
    public bool Contains(Vector2 p, float pad = 0) =>
        p.X >= X - pad && p.X <= Right + pad && p.Y >= Y - pad && p.Y <= Bottom + pad;
    public EditorBox Expand(float pad) => new(X - pad, Y - pad, W + 2 * pad, H + 2 * pad);
    public static EditorBox Between(Vector2 a, Vector2 b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
    public static EditorBox Around(Vector2[] points)
    {
        var min = points[0]; var max = min;
        foreach (var p in points) { min = Vector2.Min(min, p); max = Vector2.Max(max, p); }
        return Between(min, max);
    }
}

// Image pixels, never DIPs. History entries share immutable point and image
// buffers. Cropping and turning don't resample or flatten objects.
internal sealed record EditorMark(EditorTool Tool, Vector2 Start, Vector2 End, float Width, uint Color)
{
    public Matrix3x2 Pose { get; init; } = Matrix3x2.Identity;
    public Vector2[] Points { get; init; } = [];
    public bool Filled { get; init; }
    public string Text { get; init; } = "";
    public float FontSize { get; init; }
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    public EditorPixels? Sticker { get; init; }
    public EditorBox LocalBounds => Points.Length > 0 ? EditorBox.Around(Points) : EditorBox.Between(Start, End);
    public EditorBox Bounds
    {
        get
        {
            float margin = Tool switch
            {
                EditorTool.Text or EditorTool.Sticker => 0,
                EditorTool.Arrow => 1.5f * Width,
                _ => Filled ? 0 : Width / 2
            };
            var corners = LocalBounds.Expand(margin).Corners;
            for (int i = 0; i < corners.Length; i++) corners[i] = Vector2.Transform(corners[i], Pose);
            return EditorBox.Around(corners);
        }
    }
    public EditorMark Transform(Matrix3x2 after) => this with { Pose = Pose * after };

    public bool Hit(Vector2 position, float tolerance)
    {
        if (!Matrix3x2.Invert(Pose, out var inverse)) return false;
        var p = Vector2.Transform(position, inverse);
        float pad = tolerance * MathF.Sqrt(Math.Abs(inverse.GetDeterminant())) + Width / 2;
        var r = LocalBounds;
        if (!r.Contains(p, pad)) return false;
        if (Tool == EditorTool.Line || Tool == EditorTool.Arrow) return Near(Start, End);
        if (Points.Length > 0)
        {
            if (Vector2.Distance(p, Points[0]) <= pad) return true;
            for (int i = 1; i < Points.Length; i++) if (Near(Points[i - 1], Points[i])) return true;
            return false;
        }
        if (!Filled && Tool == EditorTool.Box) return !r.Contains(p, -pad);
        if (Tool == EditorTool.Oval)
        {
            var d = p - r.Center;
            float distance = new Vector2(d.X * 2 / Math.Max(1, r.W), d.Y * 2 / Math.Max(1, r.H)).Length();
            return (Filled && distance <= 1) || Math.Abs(distance - 1) * Math.Min(r.W, r.H) / 2 <= pad;
        }
        if (!Filled && Tool == EditorTool.Triangle)
        {
            var top = new Vector2(r.Center.X, r.Y);
            return Near(top, new(r.X, r.Bottom)) || Near(top, new(r.Right, r.Bottom)) || Math.Abs(p.Y - r.Bottom) <= pad;
        }
        return true;

        bool Near(Vector2 a, Vector2 b)
        {
            var v = b - a;
            float t = Math.Clamp(Vector2.Dot(p - a, v) / Math.Max(.0001f, v.LengthSquared()), 0, 1);
            return Vector2.DistanceSquared(p, a + t * v) <= pad * pad;
        }
    }
}

internal sealed record EditorDocument(int Width, int Height, Matrix3x2 BasePose, EditorPixels? Draft, EditorMark[] Marks)
{
    public Vector2 Center => new(Width * .5f, Height * .5f);
    public EditorDocument Transform(Matrix3x2 change, int width, int height) =>
        new(width, height, BasePose * change, Draft, Marks.Select(m => m.Transform(change)).ToArray());
    public EditorDocument Rotate(bool right) => Transform(right
        ? new Matrix3x2(0, 1, -1, 0, Height, 0)
        : new Matrix3x2(0, -1, 1, 0, 0, Width), Height, Width);
    public EditorDocument Flip(bool horizontal) => Transform(
        Matrix3x2.CreateScale(horizontal ? -1 : 1, horizontal ? 1 : -1, Center), Width, Height);
    public EditorDocument Crop(EditorBox region)
    {
        int left = Math.Clamp((int)MathF.Round(region.X), 0, Width - 1);
        int top = Math.Clamp((int)MathF.Round(region.Y), 0, Height - 1);
        int w = Math.Clamp((int)MathF.Round(region.W), 1, Width - left);
        int h = Math.Clamp((int)MathF.Round(region.H), 1, Height - top);
        return Transform(Matrix3x2.CreateTranslation(-left, -top), w, h);
    }
}
