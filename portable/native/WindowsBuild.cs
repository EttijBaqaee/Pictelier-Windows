using System.Globalization;

namespace Pictelier;

internal static class WindowsBuild
{
    public static readonly string Core=typeof(WindowsBuild).Assembly.GetName().Version!.ToString(4);
    public static readonly int Revision=ReadRevision();
    public static string Tag=>FormattableString.Invariant($"v{Core}-win.{Revision}");
    public static string Display=>FormattableString.Invariant($"v{Core} R{Revision}");
    public static string Title(string name)=>$"{name} · Windows {Display}";
    private static int ReadRevision(){
        using var stamp=typeof(WindowsBuild).Assembly.GetManifestResourceStream("Pictelier.WindowsVersion")!;
        using var reader=new StreamReader(stamp);
        var tag=reader.ReadToEnd().Trim();string prefix="v"+Core+"-win.";
        if(!tag.StartsWith(prefix,StringComparison.Ordinal)||!int.TryParse(tag.AsSpan(prefix.Length),NumberStyles.None,CultureInfo.InvariantCulture,out int revision)||revision<=0)
            throw new InvalidDataException("Windows build tag does not match the desktop version.");
        return revision;
    }
}
