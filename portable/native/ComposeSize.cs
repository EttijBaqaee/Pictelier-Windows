using System.Globalization;
using System.Text.RegularExpressions;

namespace Pictelier;

internal static class ComposeSize
{
    public static (int W, int H)? Dimensions(string size)
    {
        var m = Regex.Match(size, @"^\s*([0-9]{1,5})\s*[xX×]\s*([0-9]{1,5})\s*$");
        if (!m.Success) return null;
        int w = int.Parse(m.Groups[1].Value), h = int.Parse(m.Groups[2].Value);
        return w > 0 && h > 0 ? (w, h) : null;
    }

    public static string Size(this ComposeRules rules, string value)
    {
        if (value.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase)) return "auto";
        if (rules.Ark && ComposeRules.Tiers.Contains(value.ToUpperInvariant())) return value.ToUpperInvariant();
        var (w, h) = Dimensions(value) ?? throw new InvalidOperationException("请输入有效的宽高，例如 1536×1024。");
        if (rules.Muse)
        {
            if (w > h * 4 || h > w * 4) throw new InvalidOperationException("Muse 宽高比须在 1:4 到 4:1 之间。");
            long pixels = (long)((w + 15) / 16) * ((h + 15) / 16) * 256;
            if (pixels is < 262144 or > 4608000) throw new InvalidOperationException("Muse 以 16 像素向上对齐后，总像素须为 262,144–4,608,000。");
        }
        else if (!rules.Ark) (w, h) = Normalize(w, h, false);
        return $"{w}x{h}";
    }

    public static string Preset(this ComposeRules rules, string tier, string ratio, int percent)
    {
        var m = Regex.Match(ratio, @"^\s*([0-9]+(?:\.[0-9]+)?)\s*[:：xX×]\s*([0-9]+(?:\.[0-9]+)?)\s*$");
        if (!m.Success || !double.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, out var rw)
            || !double.TryParse(m.Groups[2].Value, CultureInfo.InvariantCulture, out var rh) || !(rw > 0 && rh > 0) || !double.IsFinite(rw + rh))
            throw new InvalidOperationException("比例示例：16:9 或 2.35:1。");
        if (rules.Muse && (rw > rh * 4 || rh > rw * 4)) throw new InvalidOperationException("Muse 宽高比须在 1:4 到 4:1 之间。");
        double aspect = Math.Clamp(rw / rh, rules.Muse ? 0.25 : 1.0 / 3, rules.Muse ? 4 : 3);
        int edge = tier switch { "1K" => 1024, "2K" => 2048, "4K" => 3840, _ => 7680 };
        double w = (aspect >= 1) == (tier == "1K") ? Round(edge * aspect) : edge;
        double h = (aspect < 1) == (tier == "1K") ? Round(edge / aspect) : edge;
        w *= percent / 100d; h *= percent / 100d;
        if (rules.Muse) return rules.Size($"{Math.Ceiling(w)}x{Math.Ceiling(h)}");
        var result = Normalize(w, h, tier != "8K");
        return $"{result.W}x{result.H}";
    }

    public static string Label(this ComposeRules rules, string size, string tier)
    {
        if (size == "auto") return tier == "" ? "自动尺寸" : tier + " · 自动比例";
        if (!rules.Gemini || Dimensions(size) is not { } d) return size.Replace('x','×');
        string[] ratios = ["1:1","2:3","3:2","3:4","4:3","4:5","5:4","9:16","16:9","21:9","1:4","4:1","1:8","8:1"];
        string? nearest = ratios.MinBy(r => { var pair = r.Split(':'); return Math.Abs(Math.Log((double)d.W * int.Parse(pair[1]) / d.H / int.Parse(pair[0]))); });
        int edge = Math.Max(d.W, d.H);
        if (tier == "") tier = edge > 5600 ? "8K" : edge >= 2800 ? "4K" : Math.Min(d.W,d.H) == 1024 && edge != 2048 ? "1K" : edge >= 1536 ? "2K" : "1K";
        return tier + " · " + nearest;
    }

    private static int Round(double n) => Math.Max(16, (int)Math.Round(n / 16, MidpointRounding.AwayFromZero) * 16);
    private static (int W, int H) Normalize(double width, double height, bool standard)
    {
        static int Down(double n) => Math.Max(16, (int)Math.Floor(n / 16) * 16);
        static int Up(double n) => Math.Max(16, (int)Math.Ceiling(n / 16) * 16);
        int w = Round(width), h = Round(height), edge = standard ? 3840 : 7680;
        double maxArea = standard ? 8294400 : 58982400;
        for (int i = 0; i < 4; i++)
        {
            double fit = (double)edge / Math.Max(w, h);
            if (fit < 1) (w, h) = (Down(w * fit), Down(h * fit));
            w = Math.Min(w, h * 3); h = Math.Min(h, w * 3);
            double area = (double)w * h;
            if (area > maxArea) { var s = Math.Sqrt(maxArea / area); (w, h) = (Down(w * s), Down(h * s)); }
            if (area < 655360) { var s = Math.Sqrt(655360 / area); (w, h) = (Up(w * s), Up(h * s)); }
        }
        return (w, h);
    }
}
