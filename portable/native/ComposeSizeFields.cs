namespace Pictelier;

internal sealed partial class Composer
{
    private static Func<JsonObject> SizeFields(StackPanel panel, ComposeRules rules, JsonObject p)
    {
        string size = p.Str("size", "auto"), tierName = p.Str("size_tier");
        var dims = ComposeSize.Dimensions(size) ?? (W: 1024, H: 1024);
        var kind = Choice(["auto", "ratio", "pixels"], size == "auto" ? "auto" : "pixels");
        var tier = Choice(ComposeRules.Tiers, tierName);
        var autoTier = Choice(["", .. ComposeRules.Tiers], tierName);
        var autoField = Ui.Field("Gemini 分辨率", autoTier);
        var ratio = Choice([.. ComposeRules.Ratios, "custom"], "1:1");
        var custom = new TextBox { PlaceholderText = "自定义比例，如 2.35:1", MaxLength = 24 };
        var w = new TextBox { Text = dims.W.ToString(), MaxLength = 5 };
        var h = new TextBox { Text = dims.H.ToString(), MaxLength = 5 };
        var pixels = Pair("宽（像素）", w, "高（像素）", h);
        var percent = new Slider { Minimum = 1, Maximum = 100, StepFrequency = 1, Value = 100 };
        var scale = Ui.Text("100%", 13, true);
        var presets = Ui.Stack(Pair("分辨率档位", tier, "画幅比例", ratio), custom, Columns((percent, 1), (scale, 0)));
        var preview = Ui.Text("", 13, false, true);
        panel.Children.Add(Ui.Field("图像尺寸", kind)); panel.Children.Add(autoField); panel.Children.Add(presets);
        panel.Children.Add(pixels); panel.Children.Add(preview);
        JsonObject Read()
        {
            string value = Value(kind) switch
            {
                "pixels" => rules.Size(w.Text + "x" + h.Text),
                "ratio" => rules.Preset(Value(tier), Value(ratio) == "custom" ? custom.Text : Value(ratio), (int)percent.Value),
                _ => "auto"
            };
            string keepTier = Value(kind) switch { "ratio" when percent.Value == 100 => Value(tier), "auto" => Value(autoTier), _ when value == size => tierName, _ => "" };
            var data = new JsonObject { ["size"] = value };
            if (rules.Gemini && keepTier.Length > 0) data["size_tier"] = keepTier;
            return data;
        }
        void Update()
        {
            autoField.Visibility = Visible(rules.Gemini && Value(kind) == "auto");
            pixels.Visibility = Visible(Value(kind) == "pixels");
            presets.Visibility = Visible(Value(kind) == "ratio");
            custom.Visibility = Visible(Value(ratio) == "custom");
            scale.Text = $"{percent.Value:0}%";
            try
            {
                var value = Read();
                preview.Text = "输出 · " + rules.Label(value.Str("size"), value.Str("size_tier")) + (rules.Basic || value.Str("size") == "auto" ? "" : "  ·  按 16 像素对齐");
            }
            catch (InvalidOperationException e) { preview.Text = e.Message; }
        }
        foreach (var box in new[] { kind, tier, ratio, autoTier }) box.SelectionChanged += (_, _) => Update();
        foreach (var box in new[] { w, h, custom }) box.TextChanged += (_, _) => Update();
        percent.ValueChanged += (_, _) => Update();
        Update();
        return Read;
    }
}
