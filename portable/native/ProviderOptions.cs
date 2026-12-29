namespace Pictelier;

internal sealed partial class ProviderPage
{
    private FrameworkElement References(ProviderDraft draft, Action refresh, Action validate)
    {
        var mode = draft.Mode!;
        var node = draft.Node;
        var panel = Ui.Stack(Ui.Text("参考图", 16, true));
        var count = Ui.Field($"参考图上限（1–{mode.Limit} 张）", Number(draft, node, "maxReferenceImages", 1, mode.Limit, mode.DefaultLimit));
        if (!mode.Video)
        {
            string[] values = ["original", "lossless", "pixel"];
            var select = Picker(["原版不变（默认）", "无损文件扰动", "轻微像素扰动"],
                Math.Max(0, Array.IndexOf(values, draft.Common.Str("referenceImageMode"))), index =>
                {
                    draft.Common["referenceImageMode"] = values[index];
                    draft.Dirty = true;
                });
            panel.Children.Add(Pair(count, Ui.Field("参考图传输方案", select)));
            panel.Children.Add(Hint("仅影响新任务，不改动原图。无损方案只改变文件字节；像素方案轻微调整颜色并转为 WebP，可能有损压缩。SVG、APNG 和动画 AVIF 请用原版或无损方案。"));
        }
        else panel.Children.Add(count);
        if (mode.Multi) panel.Children.Add(Hint("关闭多图编辑时最多上传 1 张。单图、多图均关闭时，不能上传参考图。"));
        if (!mode.Muse && mode.Id != "gemini")
            panel.Children.Add(Flag(draft, draft.Common, "autoAspectFromReference", "自动尺寸采用第一张参考图的比例（关闭时使用 1:1）", fallback: true));
        if (mode.Id is "images" or "responses" or "completions" or "gemini" or "ark_images")
        {
            panel.Children.Add(Flag(draft, node, "grokAddBlankReferenceForSingleImage", "单张参考图时附加空白图"));
            panel.Children.Add(Hint("仅发送给上游，不加入图库。附加图为 64×64 的白色 PNG，模型需要支持多图输入。"));
        }
        if (!mode.PublicLinks) return Ui.Card(panel);
        panel.Children.Add(Flag(draft, node, "publicReferenceEnabled", "参考图使用公网 URL", enabled =>
        {
            node["publicReferenceVerification"] = "";
            if (enabled) node["codexCli"] = false;
            refresh();
        }));
        if (!node.Flag("publicReferenceEnabled")) return Ui.Card(panel);

        panel.Children.Add(Hint(mode.Id switch
        {
            "gemini" => "上游须支持通过 fileData 读取 HTTPS 临时链接。关闭后使用 Base64。",
            "ark_images" => "使用火山方舟的 image 字段发送临时链接。关闭后使用 Base64。",
            "muse_images" => "通过 images[].image_url 提交临时链接。关闭后使用 Base64。",
            "completions" => "通过 image_url 消息块提交临时链接。关闭后使用 Base64。",
            _ when node.Flag("grokApiCompat") => "采用 Grok JSON 提交临时链接。关闭后使用 Base64。",
            _ => "采用 OpenAI JSON 提交临时链接。关闭后直接上传图片文件。"
        }));
        const string pending = "保存前需检测通过。检测最多等待 10 秒，不消耗供应商额度。";
        var status = Hint(node.Str("publicReferenceVerification").Length > 0 ? "已通过服务器访问检测。" : pending);
        var address = Input(draft, node, "publicReferenceBaseUrl", "https://example.com", () =>
        {
            node["publicReferenceVerification"] = "";
            status.Text = pending;
        });
        address.TextChanged += (_, _) => validate();
        address.MaxLength = 2048;
        panel.Children.Add(Ui.Field("绘坊公网访问地址", address,
            "填写 HTTPS 域名或 HTTP 公网 IP 和端口，不含路径、账号或参数。临时链接至少有效 1 小时，过期后需重新提交。"));
        panel.Children.Add(Command("检测公网访问", async ct =>
        {
            try { await CheckReference(draft, address, status, ct); }
            finally { if (!ct.IsCancellationRequested) validate(); }
        }));
        panel.Children.Add(status);
        return Ui.Card(panel);
    }

    private static StackPanel ProtocolOptions(ProviderDraft draft, Action refresh)
    {
        var mode = draft.Mode!;
        var node = draft.Node;
        var options = Ui.Stack();
        void Option(string key, string label, Action<bool>? changed = null, bool fallback = false) =>
            options.Children.Add(Flag(draft, node, key, label, changed, fallback));
        if (mode.Id == "venice_images")
        {
            Option("grokApiCompat", "Grok API 兼容", active =>
            {
                if (active) node["codexCli"] = false;
                else node["xaiImage2kEnabled"] = false;
                refresh();
            });
            options.Children.Add(Hint("将图片尺寸换算为上游支持的比例与分辨率。启用后不提交遮罩编辑。"));
            Option("veniceSkipResolution", "Venice 编辑时不传递分辨率");
        }
        if (mode.Service != ProviderMode.Xai && mode.Id is "images" or "responses" or "venice_images")
        {
            Option("codexCli", "Codex CLI 模式", active =>
            {
                if (active)
                {
                    node["grokApiCompat"] = false;
                    node["xaiImage2kEnabled"] = false;
                    node["publicReferenceEnabled"] = false;
                    node["publicReferenceVerification"] = "";
                }
                refresh();
            });
            options.Children.Add(Hint("使用兼容的多图提交方式，停用不支持的质量参数、Grok 兼容和公网参考图。"));
        }
        if (node.Flag("grokApiCompat") && mode.Id is "images" or "responses" or "venice_images")
            Option("xaiImage2kEnabled", mode.Id == "venice_images" ? "高质量时允许提交 2K 图片" : "允许 xAI 输出 2K 图片");
        if (mode.Id is "images" or "responses" or "venice_images" or "ark_images")
        {
            Option("responseFormatB64Json", "返回 Base64 图片数据（b64_json）");
            if (mode.Id == "venice_images") options.Children.Add(Hint("Venice 目前直接返回文件流，此开关不会影响实际返回格式。"));
        }
        if (mode.Id == "wavespeed")
        {
            Option("xaiImage2kEnabled", "高质量时允许提交 2K 分辨率");
            Option("enableSyncMode", "同步模式 · 等待接口直接返回结果");
            Option("enableBase64Output", "Base64 输出 · 返回链接时仍会自动下载");
        }
        if (mode.Id == "kie")
        {
            Option("nsfwChecker", "NSFW 安全审核", fallback: true);
            Option("xaiImage2kEnabled", "允许高质量输出（2K）");
        }
        if (options.Children.Count > 0) options.Children.Insert(0, Ui.Text("接口选项", 16, true));
        return options;
    }

    private FrameworkElement VideoCard(ProviderDraft draft)
    {
        var node = draft.Node;
        var panel = Ui.Stack(Ui.Text("视频规格", 16, true));
        if (draft.Mode!.Muse)
        {
            panel.Children.Add(Hint("Muse 支持文生视频和图生视频。分辨率固定为 720p，创作时可选 4–30 秒，默认 10 秒。"));
            return Ui.Card(panel);
        }
        FrameworkElement Choices(string property, string fallback, string[] choices, bool duration)
        {
            var row = Ui.Row();
            var boxes = new List<CheckBox>();
            foreach (var value in choices)
            {
                var check = new CheckBox
                {
                    Content = duration ? value + " 秒" : value, MinWidth = 0,
                    IsChecked = draft.VideoSelected(property, fallback, value)
                };
                boxes.Add(check);
                row.Children.Add(check);
                check.Click += (_, _) =>
                {
                    var selected = new JsonArray();
                    for (int i = 0; i < boxes.Count; ++i)
                    {
                        if (boxes[i].IsChecked != true) continue;
                        if (duration) selected.Add(ProviderDraft.Durations[i]);
                        else selected.Add(choices[i]);
                    }
                    if (selected.Count == 0)
                    {
                        check.IsChecked = true;
                        app.Notify("分辨率和时长各需至少保留一项。", true);
                        return;
                    }
                    node[property] = selected;
                    draft.Dirty = true;
                };
            }
            return row;
        }
        var resolution = Choices("videoResolutionOptions", node.Str("videoMaxResolution", "480p"), ProviderDraft.Resolutions, false);
        var duration = Choices("videoDurationOptions", node.Str("videoMaxDuration", "6"), ProviderDraft.Durations.Select(d => d.ToString()).ToArray(), true);
        panel.Children.Add(Pair(Ui.Field("可选分辨率", resolution), Ui.Field("可选时长", duration), 640));
        panel.Children.Add(Hint("勾选上游支持的档位。上限由所选的最高分辨率和最长时长决定。"));
        return Ui.Card(panel);
    }

    private static FrameworkElement ExtensionCard(ProviderDraft draft, Action refresh)
    {
        var config = draft.Node.Obj("imageExtensions");
        var key = draft.Node.Str("model").Trim();
        var panel = Ui.Stack(Flag(draft, config, "enabled", "启用图像扩展能力", _ => refresh()),
            Hint("仅对本节点和完整模型名生效。请按供应商文档开启，不支持的参数可能导致报错或产生费用。"));
        if (!config.Flag("enabled")) return Ui.Card(panel);
        if (key.Length is 0 or > 256)
        {
            panel.Children.Add(Hint("请先填写完整模型名（1–256 个字符）。"));
            return Ui.Card(panel);
        }
        var models = config.Obj("models");
        panel.Children.Add(Ui.Text("当前模型  ·  " + key, 14, true));
        var features = models.Obj(key);
        if (!models.ContainsKey(key) && models.Count >= 64)
        {
            panel.Children.Add(Hint("已达到 64 个模型的扩展配置上限。请切换到不再使用的模型并清除其扩展。"));
            return Ui.Card(panel);
        }
        // Do not allocate a model record for each intermediate keystroke.
        CheckBox Feature(string id, string title, Action<bool>? update = null) => Flag(draft, features, id, title, active =>
        {
            if (!models.ContainsKey(key)) models[key] = features;
            update?.Invoke(active);
        });
        panel.Children.Add(Pair(Feature("complexity", "规划程度"), Feature("extendedQuality", "扩展质量（xhigh / max）")));
        panel.Children.Add(Pair(Feature("markup", "透明标注层编辑"), Feature("gif", "GIF 动画输出", _ => refresh())));
        var svgModel = Feature("svgModelSelection", "自选 SVG 编写模型");
        svgModel.IsEnabled = features.Flag("svg");
        panel.Children.Add(Pair(Feature("svg", "SVG 矢量输出", active => svgModel.IsEnabled = active), svgModel));
        if (features.Flag("gif")) panel.Children.Add(Ui.Field("GIF 帧数上限", Number(draft, features, "gifMaxFrames", 2, 64, 16),
            "可选 2–64 帧，默认 16 帧。仅在供应商支持时提高。"));
        panel.Children.Add(Ui.Button("清除此模型的扩展", () =>
        {
            models.Remove(key);
            draft.Dirty = true;
            refresh();
        }));
        return Ui.Card(panel);
    }
}
