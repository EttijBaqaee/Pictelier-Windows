namespace Pictelier;

internal sealed partial class ProviderPage
{
    private static Grid Pair(FrameworkElement left, FrameworkElement right, double threshold = 565)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var second = new ColumnDefinition { Width = new GridLength(0) };
        grid.ColumnDefinitions.Add(second);
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowSpacing = 10;
        Grid.SetRow(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        var wide = false;
        grid.SizeChanged += (_, e) =>
        {
            if (wide == (e.NewSize.Width >= threshold)) return;
            wide = !wide;
            second.Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            Grid.SetColumn(right, wide ? 1 : 0);
            Grid.SetRow(right, wide ? 0 : 1);
            grid.ColumnSpacing = wide ? 12 : 0;
            grid.RowSpacing = wide ? 0 : 10;
        };
        return grid;
    }

    private static ComboBox Picker(string[] labels, int selected, Action<int> choose)
    {
        var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 0, PlaceholderText = "请选择" };
        foreach (var label in labels) box.Items.Add(label);
        box.SelectedIndex = selected;
        box.SelectionChanged += (_, _) =>
        {
            int index = box.SelectedIndex;
            if (index >= 0 && index < labels.Length) choose(index);
        };
        return box;
    }

    private static TextBox Input(ProviderDraft draft, JsonObject data, string key, string placeholder = "", Action? changed = null)
    {
        var box = new TextBox { Text = data.Str(key), PlaceholderText = placeholder, MinWidth = 0, IsSpellCheckEnabled = false };
        box.TextChanging += (_, _) =>
        {
            if (box.Text == data.Str(key)) return;
            if (key == "baseUrl")
            {
                if (!ReferenceEquals(data, draft.Node)) return;
                draft.ChangeAddress(box.Text);
            }
            else data[key] = box.Text;
            draft.Dirty = true;
            changed?.Invoke();
        };
        return box;
    }

    private static NumberBox Number(ProviderDraft draft, JsonObject data, string key, int min, int max, int fallback)
    {
        var control = new NumberBox
        {
            Minimum = min, Maximum = max, Value = Math.Clamp(data.Num(key, fallback), min, max), SmallChange = 1,
            HorizontalAlignment = HorizontalAlignment.Stretch, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
        };
        control.ValueChanged += (_, e) =>
        {
            int value = double.IsFinite(e.NewValue) ? (int)Math.Clamp(e.NewValue, min, max) : data.Num(key, fallback);
            if (e.NewValue != value) control.Value = value;
            if (value == data.Num(key, fallback)) return;
            data[key] = value;
            draft.Dirty = true;
        };
        return control;
    }

    private static CheckBox Flag(ProviderDraft draft, JsonObject data, string key, string label, Action<bool>? changed = null, bool fallback = false)
    {
        var box = new CheckBox { Content = Ui.Text(label), IsChecked = data.Flag(key, fallback), MinWidth = 0 };
        box.Click += (_, _) =>
        {
            var enabled = box.IsChecked == true;
            data[key] = enabled;
            draft.Dirty = true;
            changed?.Invoke(enabled);
        };
        return box;
    }

    private void EditProfile(JsonObject? source, bool copy = false)
    {
        if (!app.IsAdmin || busy) return;
        var draft = new ProviderDraft(source, copy, profiles.Count == 0);
        var common = draft.Common;
        var defaultChoice = Flag(draft, common, "isDefault", "设为默认节点");
        defaultChoice.IsEnabled = !draft.LockedDefault;
        var identity = Ui.Stack(Pair(Ui.Field("配置名称", Input(draft, common, "name")),
            Ui.Field("API 备注名", Input(draft, common, "remarkName", "仅管理员可见"))), defaultChoice);
        if (copy) identity.Children.Add(Hint("副本不包含原密钥和图像扩展能力。使用公网参考图时需要重新检测。"));

        var balanceText = Hint("");
        var key = password = new PasswordBox
        {
            PasswordRevealMode = PasswordRevealMode.Hidden,
            PlaceholderText = draft.HasKey ? "已配置，留空不变" : draft.Id.Length == 0 ? "请输入 API 密钥" : "原密钥不可用，请重新输入"
        };
        key.PasswordChanged += (_, _) => { draft.Dirty = true; balanceText.Text = ""; };
        var balance = Pair(Command("查询余额", ct => Balance(draft, balanceText, ct)), balanceText, 490);
        var protocols = Ui.Stack();
        var address = Ui.Stack();
        var settings = Ui.Stack();
        var save = Command("保存配置", ct => Save(draft, ct), true, "\uE74E");
        var reminder = Hint("");
        void ValidateAccess()
        {
            bool check = draft.Mode?.PublicLinks == true && draft.Node.Flag("publicReferenceEnabled")
                && draft.Node.Str("publicReferenceVerification").Length == 0;
            bool canSave = draft.Mode != null && !check;
            save.IsEnabled = canSave;
            reminder.Text = check ? "请先在参考图设置中完成公网访问检测。" : "请先选择服务商类型。";
            reminder.Visibility = canSave ? Visibility.Collapsed : Visibility.Visible;
        }
        var back = Command("返回列表", async ct =>
        {
            if (draft.Dirty && !await app.ConfirmAsync("放弃修改", "当前节点还有未保存的修改，确定返回列表吗？", "放弃修改")) return;
            if (!ct.IsCancellationRequested) ShowList();
        }, false, "\uE72B");

        void RenderMode()
        {
            var mode = draft.Mode;
            balanceText.Text = "";
            balance.Visibility = mode?.Multi == true ? Visibility.Visible : Visibility.Collapsed;
            ValidateAccess();
            settings.Children.Clear();
            address.Children.Clear();
            if (mode == null) return;
            var data = draft.Node;
            var extensions = Ui.Stack();
            void RefreshExtensions()
            {
                if (!ReferenceEquals(draft.Node, data)) return;
                extensions.Children.Clear();
                bool visible = mode.Id == "images" && !data.Flag("codexCli") && !data.Flag("grokApiCompat");
                extensions.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                if (visible) extensions.Children.Add(ExtensionCard(draft, RefreshExtensions));
            }
            var url = Input(draft, data, "baseUrl", mode.Url.Length == 0 ? "https://…" : mode.Url, () => balanceText.Text = "");
            url.TextChanged += (_, _) => RefreshExtensions();
            address.Children.Add(Ui.Field("API 地址", url, mode.Id switch
            {
                "gemini" or "ark_images" or "wavespeed" or "kie" => "保留路径前缀，无需填写具体任务地址。",
                "images" when mode.Service == ProviderMode.OpenAI => "变更站点后，需为新站点单独配置图像扩展能力。",
                _ => null
            }));
            settings.Children.Add(mode.Multi ? MultiModels(draft) : SingleModels(draft, RefreshExtensions));
            if (mode.Video) settings.Children.Add(VideoCard(draft));
            var controls = Ui.Stack();
            void RefreshOptions()
            {
                if (!ReferenceEquals(draft.Node, data)) return;
                controls.Children.Clear();
                ValidateAccess();
                controls.Children.Add(References(draft, RefreshOptions, ValidateAccess));
                var options = ProtocolOptions(draft, RefreshOptions);
                if (options.Children.Count > 0) controls.Children.Add(Ui.Card(options));
                RefreshExtensions();
            }
            RefreshOptions();
            settings.Children.Add(controls);
            settings.Children.Add(extensions);
        }

        void RenderPicker()
        {
            var modes = ProviderMode.All.Where(m => m.Service == draft.Mode?.Service).ToArray();
            var menu = Picker(modes.Select(m => m.Label).ToArray(), Array.FindIndex(modes, m => m == draft.Mode), i =>
            {
                if (draft.Mode == modes[i]) return;
                draft.Select(modes[i]);
                RenderMode();
            });
            menu.IsEnabled = modes.Length > 0;
            protocols.Children.Clear();
            protocols.Children.Add(Ui.Field("API 接口", menu));
            RenderMode();
        }
        string[] services = ProviderMode.All.Select(m => m.Service).Distinct().ToArray();
        var service = Picker(services, Array.IndexOf(services, draft.Mode?.Service ?? ""), i =>
        {
            if (draft.Mode?.Service == services[i]) return;
            draft.Select(ProviderMode.All.First(m => m.Service == services[i]));
            RenderPicker();
        });
        RenderPicker();
        var connection = Ui.Stack(Ui.Text("连接", 16, true), Pair(Ui.Field("服务商类型", service), protocols), address,
            Pair(Ui.Field("API 密钥", key), Ui.Field("请求超时（秒）", Number(draft, common, "timeoutSeconds", 1, 1800, 300))), balance);
        Control proxy;
        var originalProxy = common.Str("proxyUrl");
        if (originalProxy.Contains('@'))
        {
            var secured = new PasswordBox { MaxLength = 500, PasswordRevealMode = PasswordRevealMode.Hidden, PlaceholderText = "已设置带认证的代理，留空保留原地址" };
            secured.PasswordChanged += (_, _) =>
            {
                common["proxyUrl"] = secured.Password.Length > 0 ? secured.Password : originalProxy;
                balanceText.Text = "";
                draft.Dirty = true;
            };
            proxy = secured;
        }
        else
        {
            var plain = Input(draft, common, "proxyUrl", "http://127.0.0.1:7890", () => balanceText.Text = "");
            plain.MaxLength = 500;
            proxy = plain;
        }
        proxy.IsEnabled = common.Flag("proxyEnabled");
        var proxyToggle = Flag(draft, common, "proxyEnabled", "启用上游代理", value => { proxy.IsEnabled = value; balanceText.Text = ""; });
        var network = Ui.Stack(proxyToggle, Ui.Field("代理地址", proxy, "仅用于此节点。支持 HTTP、HTTPS、SOCKS4 和 SOCKS5。关闭后保留地址。"));
        var body = Ui.Stack(back, Ui.Card(identity), Ui.Card(connection), settings, Ui.Card(network), reminder, save);
        surface.Content = Ui.Page(copy ? "复制节点" : source == null ? "新增节点" : "编辑节点",
            "密钥由绘坊服务端保存，已有密钥不会在这里显示。", body, 820);
    }

    private FrameworkElement SingleModels(ProviderDraft draft, Action refreshExtensions)
    {
        var data = draft.Node;
        var mode = draft.Mode!;
        var input = Input(draft, data, "model", mode.Model.Length > 0 ? mode.Model : "供应商提供的完整模型 ID");
        var saved = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 0, PlaceholderText = "选择已保存模型" };
        bool syncing = false;
        var remove = Ui.Button("移除所选", () =>
        {
            if (saved.SelectedItem is not string id) return;
            var list = draft.Models();
            list.Remove(id);
            data["modelOptions"] = ProviderDraft.Strings(list);
            if (input.Text.Trim() == id) input.Text = list.FirstOrDefault() ?? "";
            draft.Dirty = true;
            UpdateItems();
        });
        remove.IsEnabled = false;
        var add = Ui.Button("加入列表", () =>
        {
            var list = draft.Models();
            var id = input.Text.Trim();
            if (id.Length == 0) { app.Notify("请填写要保存的模型 ID。", true); return; }
            if (!list.Contains(id))
            {
                if (list.Count >= 32) { app.Notify("每个节点最多保存 32 个模型。", true); return; }
                list.Add(id);
                data["modelOptions"] = ProviderDraft.Strings(list);
                draft.Dirty = true;
            }
            UpdateItems();
        });
        void SyncChoice()
        {
            syncing = true;
            saved.SelectedIndex = draft.Models().IndexOf(input.Text.Trim());
            syncing = false;
        }
        void UpdateItems()
        {
            syncing = true;
            saved.Items.Clear();
            foreach (var id in draft.Models()) saved.Items.Add(id);
            SyncChoice();
        }
        saved.SelectionChanged += (_, _) =>
        {
            if (!syncing && saved.SelectedItem is string id) input.Text = id;
            remove.IsEnabled = saved.SelectedIndex >= 0;
        };
        input.TextChanged += (_, _) => { if (ReferenceEquals(data, draft.Node)) { SyncChoice(); refreshExtensions(); } };
        UpdateItems();
        var panel = Ui.Stack(Ui.Text("模型", 16, true), Ui.Field("模型 ID", input, "保存节点时，当前模型会自动加入列表并成为首选。"),
            Pair(saved, Ui.Row(add, remove), 510));
        if (mode.Id == "muse_images") panel.Children.Add(Hint("文生图或参考图编辑，每次 1–10 张，可输出 PNG、JPEG 或 WebP。"));
        return Ui.Card(panel);
    }

    private static FrameworkElement MultiModels(ProviderDraft draft)
    {
        var mode = draft.Mode!;
        var data = draft.Node;
        var panel = Ui.Stack(Ui.Text("按参考图数量选择模型", 16, true), Hint("关闭某类任务会保留其模型 ID。多图编辑受下方参考图上限约束。"));
        void Add(string kind, string label, string fallback)
        {
            var box = Input(draft, data, kind + "Model", fallback);
            var check = Flag(draft, data, kind + "Enabled", label, active => box.IsEnabled = active, true);
            box.IsEnabled = check.IsChecked == true;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, label + "模型 ID");
            panel.Children.Add(Pair(check, box));
        }
        var baseModel = data.Arr("modelOptions").FirstOrDefault()?.ToString() ?? mode.Model;
        Add("veniceGenerate", "文生图 · 无参考图", baseModel);
        Add("veniceEdit", "单图编辑 · 1 张", baseModel);
        Add("veniceMultiEdit", "多图编辑 · 2 张及以上", data.Str("veniceEditModel", baseModel));
        if (mode.Id == "wavespeed") panel.Children.Add(Hint("编辑请求会先将参考图上传到 WaveSpeed。"));
        if (mode.Id == "kie") panel.Children.Add(Hint("官方节点将参考图上传到 kieai.redpandaai.co；自定义节点会携带密钥访问同源 /api/file-stream-upload。请先确认节点可信且支持此入口。"));
        return Ui.Card(panel);
    }
}
