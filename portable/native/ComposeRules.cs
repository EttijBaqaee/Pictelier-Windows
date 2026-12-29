using System.Text;
using System.Text.RegularExpressions;

namespace Pictelier;

// Whitelist request fields; historical tasks can include worker-only properties.
internal sealed class ComposeRules(JsonObject profile, int inputs)
{
    public string Mode => profile.Str("apiMode");
    public bool Video => Mode is "videos" or "muse_videos";
    public bool Muse => Mode is "muse_images" or "muse_videos";
    public bool Gemini => Mode == "gemini";
    public bool Ark => Mode == "ark_images";
    private bool Multi => Mode is "venice_images" or "wavespeed" or "kie";
    public string Model => Multi ? profile.Str(inputs switch { 0 => "veniceGenerateModel", 1 => "veniceEditModel", _ => "veniceMultiEditModel" }, profile.Str("model")) : profile.Str("model");
    public bool Fast => Ark && Regex.IsMatch(Model, @"seedream[-_/]5[.-]0[-_]pro(?:[-_/]|$)", RegexOptions.IgnoreCase);
    public bool Mask => (Mode is "images" or "responses") && !profile.Flag("grokApiCompat");
    public bool LockedAspect => Video && !Muse && inputs > 0;
    public bool Basic => Gemini || Ark || Muse;
    public int CountLimit => Muse ? 10 : 16;
    public JsonObject Caps => Mode == "images" && !profile.Flag("codexCli") && !profile.Flag("grokApiCompat") && profile.Obj("imageExtensions").Flag("enabled")
        ? profile.Obj("imageExtensions").Obj("models").Obj(Model.Trim()) : new();
    public int MaxFrames => Math.Clamp(Caps.Num("gifMaxFrames", 16), 2, 64);
    public int Limit
    {
        get
        {
            int hard = Mode switch { "muse_videos" => 20, "ark_images" or "muse_images" => 10, _ => 16 };
            if (Multi && !profile.Flag("veniceMultiEditEnabled", true)) return profile.Flag("veniceEditEnabled", true) ? 1 : 0;
            return Math.Clamp(profile.Num("maxReferenceImages", Multi ? 3 : hard), 1, hard);
        }
    }
    public string? InputError(string layer)
    {
        if (inputs > Limit) return $"当前节点最多支持 {Limit} 张参考图，请移除多出的 {inputs - Limit} 张或更换节点。";
        if (Multi && inputs == 0 && !profile.Flag("veniceGenerateEnabled", true)) return "当前节点已禁用文生图，请添加参考图。";
        if (Multi && inputs == 1 && !profile.Flag("veniceEditEnabled", true)) return "当前节点已禁用单图编辑。";
        if (layer == "mask" && !Mask) return "此节点不支持蒙版，请移除蒙版或更换节点。";
        if (layer == "markup" && !Caps.Flag("markup")) return "此模型未启用标注，请移除标注或更换节点。";
        return null;
    }
    public string[] Formats
    {
        get
        {
            if (Gemini) return ["png"];
            if (Ark) return ["png", "jpeg"];
            var list = new List<string> { "png", "jpeg", "webp" };
            if (inputs == 0 && Caps.Flag("svg")) list.Add("svg");
            if (inputs == 0 && Caps.Flag("gif")) list.Add("gif");
            return list.ToArray();
        }
    }
    public string[] Qualities => Basic || profile.Flag("codexCli") ? ["auto"] : Caps.Flag("extendedQuality")
        ? ["auto", "low", "medium", "high", "xhigh", "max"] : ["auto", "low", "medium", "high"];
    public static readonly string[] Tiers = ["1K", "2K", "4K", "8K"];
    public static readonly string[] Ratios = ["1:1", "3:2", "2:3", "16:9", "9:16", "4:3", "3:4", "21:9"];
    public static readonly string[] Efforts = ["", "none", "minimal", "low", "medium", "high", "xhigh", "max"];
    public string[] Aspects => LockedAspect ? ["auto"] : Muse ? ["16:9", "9:16", "4:3", "3:4", "1:1", "21:9"] : ["auto", "1:1", "16:9", "9:16", "4:3", "3:4", "3:2", "2:3"];
    public string[] Resolutions => Muse ? ["720p"] : VideoOptions("Resolution", ["480p", "720p", "1080p"]);
    public string[] Durations => Muse ? Enumerable.Range(4, 27).Select(n => n.ToString()).ToArray() : VideoOptions("Duration", ["6", "10", "15"]);
    private string[] VideoOptions(string field, string[] all)
    {
        if (!profile.Flag("grokApiCompat")) return [all[0]];
        var allowed = profile.Arr("video" + field + "Options").Select(v => v?.ToString()).ToHashSet();
        var enabled = all.Where(allowed.Contains).ToArray();
        if (enabled.Length > 0) return enabled;
        return all.Take(Math.Max(1, Array.IndexOf(all, profile.Str("videoMax" + field)) + 1)).ToArray();
    }
    public JsonObject VideoParams(JsonObject source)
    {
        var durations = Durations;
        var resolutions = Resolutions;
        var aspect = source.Str("aspect_ratio");
        var duration = source.Str("duration", Muse ? "10" : "6");
        var resolution = source.Str("resolution", "480p");
        return new()
        {
            ["aspect_ratio"] = Aspects.Contains(aspect) ? aspect : Aspects[0],
            ["resolution"] = resolutions.Contains(resolution) ? resolution : resolutions[^1],
            ["duration"] = int.Parse(durations.Contains(duration) ? duration : durations[^1])
        };
    }
    public JsonObject ImageParams(JsonObject source, bool markup = false)
    {
        string fmt = source.Str("output_format"), quality = source.Str("quality");
        if (!Formats.Contains(fmt)) fmt = "png";
        if (!Qualities.Contains(quality)) quality = (quality is "xhigh" or "max") && Qualities.Contains("high") ? "high" : "auto";
        var result = new JsonObject
        {
            ["size"] = source.Str("size", "auto"), ["quality"] = quality, ["output_format"] = fmt,
            ["output_compression"] = null, ["moderation"] = !Basic && source.Str("moderation") == "low" ? "low" : "auto",
            ["n"] = fmt == "svg" ? 1 : Math.Clamp(source.Num("n", 1), 1, CountLimit)
        };
        if (!Basic && (fmt is "jpeg" or "webp") && source["output_compression"] != null)
            result["output_compression"] = Math.Clamp(source.Num("output_compression"), 0, 100);
        if (Gemini && Tiers.Contains(source.Str("size_tier"))) result["size_tier"] = source.Str("size_tier");
        if (Fast) result["ark"] = new JsonObject { ["quality"] = source.Obj("ark").Str("quality") == "fast" ? "fast" : "standard" };
        if (Caps.Flag("complexity") && source.Str("complexity") is "low" or "medium" or "high") result["complexity"] = source.Str("complexity");
        if (fmt == "gif")
        {
            if (source["frame_count"] != null) result["frame_count"] = Math.Clamp(source.Num("frame_count"), 2, MaxFrames);
            if (source["frame_duration_ms"] != null) result["frame_duration_ms"] = Math.Clamp(source.Num("frame_duration_ms"), 20, 2000);
        }
        string model = source.Obj("svg").Str("model").Trim();
        if (fmt == "svg" && Caps.Flag("svgModelSelection") && model.Length > 0)
        {
            var svg = new JsonObject { ["model"] = model };
            string effort = source.Obj("svg").Obj("reasoning").Str("effort");
            if (effort.Length > 0 && Efforts.Contains(effort)) svg["reasoning"] = new JsonObject { ["effort"] = effort };
            result["svg"] = svg;
        }
        if (markup) result["annotation_mode"] = "markup";
        return result;
    }
    public string Prompt(string text)
    {
        text = text.Replace("\u2063", "").Replace("\u2064", "").Trim();
        if (text.Length == 0) throw new InvalidOperationException("请先输入提示词。");
        if (text.Contains("@已移除图片")) throw new InvalidOperationException("提示词引用了已移除的图片，请修正引用。");
        text = Regex.Replace(text, @"@图([0-9]+)", m =>
        {
            if (!int.TryParse(m.Groups[1].Value, out int n) || n < 1 || n > inputs) throw new InvalidOperationException("请检查提示词中的参考图编号。");
            return Muse ? $"@Image{n}" : Video ? $"<IMAGE_{n}>" : $"[image {n}]";
        });
        if (Encoding.UTF8.GetByteCount(text) > 1024 * 1024) throw new InvalidOperationException("提示词不能超过 1 MB。");
        if (Muse)
        {
            if (Video && text.EnumerateRunes().Count() > 32000) throw new InvalidOperationException("Muse 视频提示词不能超过 32,000 个字符。");
            var used = new HashSet<int>();
            var mentions = Regex.Matches(text, @"@Image([0-9]+)");
            foreach (Match m in mentions)
            {
                if (!int.TryParse(m.Groups[1].Value, out int n) || n < 1 || n > inputs) throw new InvalidOperationException("请检查 Muse 参考图编号。");
                used.Add(n);
            }
            if (!Video && mentions.Count + inputs - used.Count > 10) throw new InvalidOperationException("Muse 图片最多引用 10 次，重复引用也计入次数。");
        }
        return text;
    }
}
