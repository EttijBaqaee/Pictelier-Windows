using Microsoft.UI.Xaml.Controls.Primitives;

namespace Pictelier;

internal sealed partial class Composer
{
    private static string Label(string key) => Localize.T(key switch
    {
        "" => "模型默认", "auto" => "自动", "low" => "低", "medium" => "中", "high" => "高", "xhigh" => "超高", "max" => "最高",
        "none" => Localize.English ? "Off" : "关闭", "minimal" => "最小", "standard" => "标准", "fast" => "快速", "ratio" => "按比例", "pixels" => "按像素",
        "custom" => "自定义", "png" or "jpeg" or "webp" or "svg" or "gif" => key.ToUpperInvariant(), _ => key
    });
    private static ComboBox Choice(string[] keys, string current)
    {
        var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 50, MaxDropDownHeight = 280 };
        foreach (string key in keys) box.Items.Add(new ComboBoxItem { Tag = key, Content = Label(key) });
        box.SelectedIndex = Math.Max(Array.IndexOf(keys, current), 0);
        box.IsEnabled = keys.Length > 1;
        return box;
    }
    private static string Value(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
    private static Grid Pair(string a, FrameworkElement left, string b, FrameworkElement right) => Columns((Ui.Field(a, left), 1), (Ui.Field(b, right), 1));

    private void OpenParameters()
    {
        var rules = Rules;
        var panel = Ui.Stack(Ui.Text(isVideo ? "视频参数" : "图像参数", 19, true), Ui.Text($"{rules.Model}  ·  最多 {rules.Limit} 张参考图", 12, false, true));
        panel.Spacing = 10;
        var flyout = new Flyout { Placement = FlyoutPlacementMode.Top };
        var read = isVideo ? VideoFields(panel, rules) : ImageFields(panel, rules);
        var warning = Ui.Text("", 13);
        warning.Visibility = Visibility.Collapsed;
        var scroll = new ScrollViewer
        {
            Content = panel, HorizontalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = Math.Clamp((XamlRoot?.Size.Height ?? 720) - 250, 160, 520), HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        panel.Margin = new Thickness(0, 0, 12, 4);
        var apply = Ui.Button("应用参数", () =>
        {
            try
            {
                var value = read();
                if (!isVideo) image = value;
                else if (rules.Muse) museVideo = value;
                else video = value;
                flyout.Hide(); RefreshOptions();
            }
            catch (Exception e) { warning.Text = e.Message; warning.Visibility = Visibility.Visible; }
        }, true);
        apply.HorizontalAlignment = HorizontalAlignment.Stretch;
        var body = Ui.Stack(scroll, warning, Columns((Ui.Button("取消", flyout.Hide), 0), (apply, 1)));
        body.Width = Math.Clamp(ActualWidth - 78, 240, 350);
        flyout.Content = body;
        flyout.ShowAt(parameters);
    }

    private Func<JsonObject> VideoFields(StackPanel panel, ComposeRules rules)
    {
        var p = rules.VideoParams(VideoDraft);
        var aspect = Choice(rules.Aspects, p.Str("aspect_ratio"));
        var resolution = Choice(rules.Resolutions, p.Str("resolution"));
        var duration = Choice(rules.Durations, p.Str("duration"));
        panel.Children.Add(Ui.Field("画幅比例", aspect, rules.LockedAspect ? "已添加参考图，视频比例将自动跟随参考图。" : null));
        panel.Children.Add(Pair("分辨率", resolution, "时长（秒）", duration));
        if (rules.Muse) panel.Children.Add(Ui.Text("Muse 支持 4–30 秒，分辨率固定为 720p。", 12, false, true));
        return () => new JsonObject { ["aspect_ratio"] = Value(aspect), ["resolution"] = Value(resolution), ["duration"] = int.Parse(Value(duration)) };
    }

    private Func<JsonObject> ImageFields(StackPanel panel, ComposeRules rules)
    {
        var p = rules.ImageParams(image);
        var readSize = SizeFields(panel, rules, p);
        var format = Choice(rules.Formats, p.Str("output_format"));
        var quality = Choice(rules.Qualities, p.Str("quality"));
        var count = Choice(Enumerable.Range(1, rules.CountLimit).Select(i => i.ToString()).ToArray(), p.Str("n"));
        var moderation = Choice(["auto", "low"], p.Str("moderation"));
        var compression = new TextBox { Text = p.Str("output_compression"), PlaceholderText = "默认 · 0–100", MaxLength = 3 };
        var compressed = Ui.Field("压缩率（%）", compression);
        panel.Children.Add(Pair("输出格式", format, "生成数量", count));
        if (!rules.Basic) panel.Children.Add(Pair("质量", quality, "内容审核", moderation));
        panel.Children.Add(compressed);
        var complexity = Choice(["", "low", "medium", "high"], p.Str("complexity"));
        var speed = Choice(["standard", "fast"], p.Obj("ark").Str("quality"));
        if (rules.Fast) panel.Children.Add(Ui.Field("Seedream 生成速度", speed));
        if (rules.Caps.Flag("complexity")) panel.Children.Add(Ui.Field("规划程度", complexity));
        var frames = new TextBox { Text = p.Str("frame_count"), PlaceholderText = $"2–{rules.MaxFrames}", MaxLength = 2 };
        var millis = new TextBox { Text = p.Str("frame_duration_ms"), PlaceholderText = "20–2000", MaxLength = 4 };
        var gif = Pair("GIF 帧数", frames, "每帧毫秒", millis);
        var model = new TextBox { Text = p.Obj("svg").Str("model"), PlaceholderText = "留空使用供应商默认", MaxLength = 256 };
        var effort = Choice(ComposeRules.Efforts, p.Obj("svg").Obj("reasoning").Str("effort"));
        var svg = Ui.Stack(Ui.Field("SVG 编写模型", model), Ui.Field("推理强度", effort));
        var hint = Ui.Text("SVG 和 GIF 仅支持文生图，SVG 每次生成 1 张。", 12, false, true);
        panel.Children.Add(gif); panel.Children.Add(svg); panel.Children.Add(hint);
        if (rules.Caps.Flag("markup")) panel.Children.Add(Ui.Text("点击参考图可添加独立标注层。标注与蒙版互斥。", 12, false, true));
        void ShowExtensions()
        {
            var fmt = Value(format);
            compressed.Visibility = Visible(!rules.Basic && (fmt is "jpeg" or "webp"));
            gif.Visibility = Visible(fmt == "gif");
            svg.Visibility = Visible(fmt == "svg" && rules.Caps.Flag("svgModelSelection"));
            hint.Visibility = Visible(fmt is "svg" or "gif");
            if (fmt == "svg") count.SelectedIndex = 0;
            count.IsEnabled = fmt != "svg";
            effort.IsEnabled = !string.IsNullOrWhiteSpace(model.Text);
        }
        model.TextChanged += (_, _) => ShowExtensions();
        format.SelectionChanged += (_, _) => ShowExtensions();
        ShowExtensions();
        static void Optional(JsonObject target, string key, TextBox box, string label, int min, int max)
        {
            if (string.IsNullOrWhiteSpace(box.Text)) return;
            if (!int.TryParse(box.Text, out int v) || v < min || v > max) throw new InvalidOperationException($"{label}须为 {min}–{max} 的整数。");
            target[key] = v;
        }
        return () =>
        {
            var draft = readSize();
            draft["output_format"] = Value(format); draft["n"] = int.Parse(Value(count));
            draft["quality"] = Value(quality); draft["moderation"] = Value(moderation);
            if (compressed.Visibility == Visibility.Visible) Optional(draft, "output_compression", compression, "压缩率", 0, 100);
            if (rules.Fast) draft["ark"] = new JsonObject { ["quality"] = Value(speed) };
            if (Value(complexity) != "") draft["complexity"] = Value(complexity);
            if (gif.Visibility == Visibility.Visible)
            {
                Optional(draft, "frame_count", frames, "帧数", 2, rules.MaxFrames);
                Optional(draft, "frame_duration_ms", millis, "每帧时长", 20, 2000);
            }
            if (svg.Visibility == Visibility.Visible && model.Text.Trim().Length != 0)
                draft["svg"] = new JsonObject { ["model"] = model.Text.Trim(), ["reasoning"] = new JsonObject { ["effort"] = Value(effort) } };
            return rules.ImageParams(draft);
        };
    }
}
