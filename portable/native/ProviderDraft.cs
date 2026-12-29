namespace Pictelier;

// OpenAI and xAI share the images identifier, but not the same transport.
internal sealed record ProviderMode(string Service, string Id, string Label, string Url, string Model, string Edit = "")
{
    public const string OpenAI = "OpenAI 兼容接口", Xai = "xAI", Other = "其他协议";
    private const string OpenAIUrl = "https://api.openai.com/v1", MuseUrl = "https://api.meta.ai/v1";
    public const string SeedreamPro = "dola-seedream-5-0-pro-260628";
    public static readonly ProviderMode[] All =
    [
        new(OpenAI, "images", "Images · /v1/images", OpenAIUrl, "gpt-image-2"),
        new(OpenAI, "responses", "Responses · /v1/responses", OpenAIUrl, "gpt-5.5"),
        new(OpenAI, "completions", "Completions · /v1/chat/completions", "", ""),
        new(Xai, "images", "Images · /v1/images", "", "grok-imagine-image-2.0"),
        new(Xai, "videos", "Videos · /v1/videos", "", "grok-imagine-video"),
        new("谷歌 / Google", "gemini", "Gemini · /v1beta", "", "gemini-nano-banana-3"),
        new("字节跳动 / BytePlus", "ark_images", "火山方舟 · Seedream Images", "", "dola-seedream-5-5-261028"),
        new("Meta Muse", "muse_images", "Muse Images · /v1/images", MuseUrl, "muse-image-2.0"),
        new("Meta Muse", "muse_videos", "Muse Videos · /v1/videos", MuseUrl, "muse-video-2.0"),
        new(Other, "venice_images", "Venice Images · /image/*", "https://api.venice.ai/api/v1", "gpt-image-2"),
        new(Other, "wavespeed", "WaveSpeed · /api/v3", "https://api.wavespeed.ai/api/v3", "bytedance/seedream-v5.0-pro", "bytedance/seedream-v5.0-pro/edit"),
        new(Other, "kie", "Kie AI Jobs · /api/v1/jobs", "https://api.kie.ai/api/v1", "seedream/5-pro-text-to-image", "seedream/5-pro-image-to-image")
    ];

    public static ProviderMode? From(JsonObject profile)
    {
        var id = profile.Str("apiMode");
        return All.FirstOrDefault(m => m.Id == id && (id != "images" || (m.Service == Xai) == profile.Flag("grokApiCompat")));
    }

    public bool Multi => Id is "venice_images" or "wavespeed" or "kie";
    public bool Video => Id is "videos" or "muse_videos";
    public bool Muse => Id is "muse_images" or "muse_videos";
    public bool PublicLinks => Id is "images" or "completions" or "gemini" or "ark_images" or "muse_images";
    public int Limit => Id switch { "muse_videos" => 20, "ark_images" or "muse_images" => 10, _ => 16 };
    public int DefaultLimit => Multi ? 3 : Limit;
}

internal sealed class ProviderDraft
{
    private readonly Dictionary<ProviderMode, JsonObject> drafts = new();
    private readonly Dictionary<(ProviderMode?, string), JsonObject> extensions = new();
    public readonly string Id, OriginalUrl, UpdatedAt;
    public readonly bool HasKey, LockedDefault;
    public readonly JsonObject Common;
    public ProviderMode? Mode { get; private set; }
    public JsonObject Node { get; private set; } = new();
    public bool Dirty { get; set; }
    public static readonly string[] Resolutions = ["480p", "720p", "1080p"];
    public static readonly int[] Durations = [6, 10, 15];

    public ProviderDraft(JsonObject? source, bool copy, bool first)
    {
        Id = copy ? "" : source.Str("id");
        UpdatedAt = source.Str("updatedAt");
        OriginalUrl = source.Str("baseUrl");
        HasKey = Id.Length != 0 && source.Flag("apiKeyConfigured", true);
        LockedDefault = first || (!copy && source.Flag("isDefault"));
        Common = new JsonObject
        {
            ["name"] = source.Str("name", first ? "默认节点" : "新 API 配置") + (copy ? " 副本" : ""),
            ["remarkName"] = source.Str("remarkName"), ["isDefault"] = LockedDefault,
            ["timeoutSeconds"] = source.Num("timeoutSeconds", 300),
            ["referenceImageMode"] = source.Str("referenceImageMode", "original"),
            ["autoAspectFromReference"] = source.Flag("autoAspectFromReference", true),
            ["proxyEnabled"] = source.Flag("proxyEnabled"), ["proxyUrl"] = source.Str("proxyUrl")
        };
        if (source == null) return;
        Mode = ProviderMode.From(source) ?? throw new InvalidOperationException("当前版本无法编辑此服务商协议，请先升级绘坊。");
        Node = source.DeepClone().AsObject();
        foreach (var key in Common.Select(p => p.Key)) Node.Remove(key);
        foreach (var key in new[] { "id", "createdAt", "updatedAt", "tagColor", "apiKey", "apiKeyMasked", "apiKeyConfigured" }) Node.Remove(key);
        if (copy)
        {
            Node["imageExtensions"] = EmptyExtensions();
            Node["publicReferenceVerification"] = "";
        }
        if (Node["imageExtensions"] is not JsonObject) Node["imageExtensions"] = EmptyExtensions();
        if (Node.Obj("imageExtensions")["models"] is not JsonObject) Node.Obj("imageExtensions")["models"] = new JsonObject();
        if (Mode.Multi)
        {
            var slots = Node.Arr("modelOptions");
            string Slot(int index, string fallback) => index < slots.Count ? slots[index]?.ToString() ?? fallback : fallback;
            Node["veniceGenerateModel"] ??= Slot(1, Node.Str("model"));
            Node["veniceEditModel"] ??= Slot(2, Node.Str("model"));
            Node["veniceMultiEditModel"] ??= Slot(3, Node.Str("veniceEditModel"));
        }
    }

    private static JsonObject EmptyExtensions() => new() { ["enabled"] = false, ["models"] = new JsonObject() };

    // Keep separate drafts so that a round trip through the picker does not
    // lose edits or pass incompatible switches between protocols.
    public void Select(ProviderMode next)
    {
        if (Mode == next) return;
        var previous = Mode;
        if (previous != null) drafts[previous] = Node;
        Mode = next;
        Dirty = true;
        if (drafts.TryGetValue(next, out var saved)) { Node = saved; return; }

        string url = Node.Str("baseUrl").Trim();
        if (url.Length == 0 || ProviderMode.All.Any(x => x.Url == url.TrimEnd('/'))) url = next.Url;
        int limit = Node.Num("maxReferenceImages");
        if (limit == 0 || limit == previous?.DefaultLimit) limit = next.DefaultLimit;
        bool xaiImage = next.Service == ProviderMode.Xai && next.Id == "images";
        string edit = next.Edit.Length > 0 ? next.Edit : next.Model;
        var options = new JsonArray();
        if (next.Model.Length > 0) options.Add(next.Model);
        if (next.Id == "ark_images") options.Add(ProviderMode.SeedreamPro);
        if (previous != null && !previous.Multi && !next.Multi)
        {
            foreach (var savedModel in Models().Prepend(Node.Str("model").Trim()).Distinct())
            {
                if (savedModel.Length == 0 || savedModel == ProviderMode.SeedreamPro || ProviderMode.All.Any(x => x.Model == savedModel)) continue;
                options.Add(savedModel);
            }
        }
        Node = new JsonObject
        {
            ["apiMode"] = next.Id, ["baseUrl"] = url, ["model"] = next.Model, ["modelOptions"] = options,
            ["veniceGenerateModel"] = next.Model, ["veniceEditModel"] = edit, ["veniceMultiEditModel"] = edit,
            ["veniceGenerateEnabled"] = true, ["veniceEditEnabled"] = true, ["veniceMultiEditEnabled"] = true,
            ["veniceSkipResolution"] = false, ["nsfwChecker"] = true, ["enableSyncMode"] = false, ["enableBase64Output"] = false,
            ["grokApiCompat"] = next.Service == ProviderMode.Xai, ["grokAddBlankReferenceForSingleImage"] = xaiImage,
            ["xaiImage2kEnabled"] = xaiImage, ["codexCli"] = false, ["responseFormatB64Json"] = false,
            ["maxReferenceImages"] = Math.Clamp(limit, 1, next.Limit), ["publicReferenceEnabled"] = false,
            ["publicReferenceBaseUrl"] = Node.Str("publicReferenceBaseUrl"), ["publicReferenceVerification"] = "",
            ["imageExtensions"] = EmptyExtensions(), ["videoMaxResolution"] = "480p", ["videoMaxDuration"] = 6,
            ["videoResolutionOptions"] = new JsonArray("480p"), ["videoDurationOptions"] = new JsonArray(6)
        };
    }

    public void ChangeAddress(string next)
    {
        var before = Node.Str("baseUrl").Trim().TrimEnd('/');
        var after = next.Trim().TrimEnd('/');
        if (before != after)
        {
            var old = Node.Obj("imageExtensions");
            if (old.Flag("enabled") || old.Obj("models").Count > 0) extensions[(Mode, before)] = old;
            else extensions.Remove((Mode, before));
            Node["imageExtensions"] = extensions.Remove((Mode, after), out var restored) ? restored : EmptyExtensions();
        }
        Node["baseUrl"] = next;
        Dirty = true;
    }

    public List<string> Models() => Node.Arr("modelOptions").Select(x => x?.ToString().Trim() ?? "")
        .Where(x => x.Length > 0).Distinct(StringComparer.Ordinal).ToList();

    public static JsonArray Strings(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (var value in values) array.Add(value);
        return array;
    }

    // Same path rules as the web client. Older, unchanged custom endpoints
    // must not be rewritten when editing an unrelated setting.
    private string Address(ProviderMode mode)
    {
        var value = Node.Str("baseUrl").Trim();
        if (value.Length == 0) throw new InvalidOperationException("请填写 API 地址。");
        if (!value.Contains("://", StringComparison.Ordinal)) value = "https://" + value;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0 || uri.UserInfo.Length > 0)
            throw new InvalidOperationException("请填写有效的 HTTP 或 HTTPS 地址，不要在地址中放入密钥。");
        if (value == OriginalUrl) return value;
        var origin = uri.GetLeftPart(UriPartial.Authority);
        if (mode.Id is "wavespeed" or "kie" or "gemini" or "ark_images") return origin + uri.AbsolutePath.TrimEnd('/');
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (parts.Count == 0) return origin;
        int v1 = parts.IndexOf("v1");
        if (v1 < 0) parts.Add("v1");
        else parts.RemoveRange(v1 + 1, parts.Count - v1 - 1);
        return origin + "/" + string.Join("/", parts);
    }

    // Only transport fields may go to the balance endpoint. The password is
    // attached by the page only for the duration of a single request.
    public JsonObject Connection()
    {
        var mode = Mode ?? throw new InvalidOperationException("请先选择服务商类型。");
        int timeout = Common.Num("timeoutSeconds");
        if (timeout is < 1 or > 1800) throw new InvalidOperationException("请求超时须为 1 至 1800 秒的整数。");
        string proxy = Common.Str("proxyUrl").Trim();
        bool enabled = Common.Flag("proxyEnabled");
        if (enabled && proxy.Length == 0) throw new InvalidOperationException("启用代理后，请填写代理地址。");
        return new JsonObject
        {
            ["apiMode"] = mode.Id, ["baseUrl"] = Address(mode), ["timeoutSeconds"] = timeout,
            ["proxyEnabled"] = enabled, ["proxyUrl"] = proxy
        };
    }

    public bool VideoSelected(string key, string fallback, string option)
    {
        var choices = Node.Arr(key);
        return choices.Count == 0 ? fallback == option : choices.Any(item => item?.ToString() == option);
    }

    public JsonObject Payload()
    {
        var connection = Connection();
        var mode = Mode!;
        var result = Node.DeepClone().AsObject();
        foreach (var pair in Common.Concat(connection)) result[pair.Key] = pair.Value?.DeepClone();
        var name = Common.Str("name").Trim();
        var remark = Common.Str("remarkName").Trim();
        if (name.Length == 0) throw new InvalidOperationException("请填写配置名称。");
        result["name"] = name;
        result["remarkName"] = remark.Length > 0 ? remark : null;
        result["maxReferenceImages"] = Math.Clamp(Node.Num("maxReferenceImages", mode.DefaultLimit), 1, mode.Limit);
        if (Node.Flag("publicReferenceEnabled") && mode.PublicLinks && !Node.Flag("codexCli"))
        {
            if (Node.Str("publicReferenceVerification").Length == 0) throw new InvalidOperationException("请先检测公网访问，检测通过后再保存。");
        }
        else result["publicReferenceEnabled"] = false;

        string model = Node.Str("model").Trim();
        if (mode.Multi)
        {
            // Slot 0 is the fallback; 1/2/3 are positional and MAY be equal.
            // The three venice*Model DTO properties are read-only projections.
            string generate = Node.Str("veniceGenerateModel").Trim();
            string single = Node.Str("veniceEditModel").Trim();
            string multi = Node.Str("veniceMultiEditModel").Trim();
            string basic = Node.Arr("modelOptions").FirstOrDefault()?.ToString().Trim() ?? "";
            if (basic.Length == 0) basic = model.Length > 0 ? model : mode.Model;
            if (generate.Length == 0) generate = basic;
            if (single.Length == 0) single = basic;
            if (multi.Length == 0) multi = single;
            result["model"] = generate;
            result["modelOptions"] = new JsonArray(basic, generate, single, multi);
        }
        else
        {
            if (model.Length == 0) throw new InvalidOperationException("请填写模型 ID。");
            var models = Models().Prepend(model).Distinct(StringComparer.Ordinal).ToList();
            if (models.Count > 32) throw new InvalidOperationException("每个节点最多保存 32 个模型，请先移除不需要的模型。");
            result["model"] = model;
            result["modelOptions"] = Strings(models);
        }
        result.Remove("veniceGenerateModel");
        result.Remove("veniceEditModel");
        result.Remove("veniceMultiEditModel");
        var features = result.Obj("imageExtensions").Obj("models");
        if (features.Count > 64 || features.Any(p => p.Key.Length is < 1 or > 256))
            throw new InvalidOperationException("扩展能力最多绑定 64 个完整模型名，每个名称最多 256 个字符。");

        if (mode.Video)
        {
            var resolutions = Resolutions.Where(r => mode.Muse ? r == "720p" : VideoSelected("videoResolutionOptions", Node.Str("videoMaxResolution", "480p"), r)).ToList();
            var durations = Durations.Where(d => mode.Muse ? d == 10 : VideoSelected("videoDurationOptions", Node.Str("videoMaxDuration", "6"), d.ToString())).ToList();
            if (resolutions.Count == 0 || durations.Count == 0) throw new InvalidOperationException("视频分辨率和时长各需至少选择一项。");
            result["videoMaxResolution"] = resolutions[^1];
            result["videoResolutionOptions"] = Strings(resolutions);
            result["videoMaxDuration"] = durations[^1];
            var times = new JsonArray();
            foreach (int d in durations) times.Add(d);
            result["videoDurationOptions"] = times;
        }
        return result;
    }
}
