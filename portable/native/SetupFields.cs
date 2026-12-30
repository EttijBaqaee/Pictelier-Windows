using Microsoft.UI.Xaml.Automation;
using System.Security.Cryptography;

namespace Pictelier;

internal sealed partial class SetupForm
{
    private T Register<T>(string key, T field, string label) where T : Control
    {
        inputs.Add(key, field);
        if (section != null) groups.Add(key, section);
        AutomationProperties.SetName(field, label);
        AutomationProperties.SetAutomationId(field, key);
        if (key.All(c => c == '_' || char.IsAsciiLetterUpper(c)))
            ToolTipService.SetToolTip(field, key switch
            {
                "APP_PORT" => "APP_PORT → PORT", "APP_DATA_DIR" => "APP_DATA_DIR → DATA_DIR", _ => key
            });
        return field;
    }

    private T Initial<T>(string key) => original[key] is JsonValue value && value.TryGetValue<T>(out var result)
        && result != null ? result : throw new InvalidDataException();

    private TextBox Entry(string key, string label, string placeholder = "")
    {
        var field = Register(key, new TextBox
        {
            Text = SetupRules.Numbers.ContainsKey(key) ? Initial<int>(key).ToString(System.Globalization.CultureInfo.InvariantCulture) : Initial<string>(key),
            PlaceholderText = placeholder, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false
        }, label);
        field.TextChanged += (_, _) =>
        {
            if (!ready) return;
            if (key == "APP_DATA_DIR")
            {
                confirm.IsChecked = false;
                directoryNotice.Visibility = Show(DirectoryChanged);
            }
            if (key == "APP_PORT" || SetupRules.Paths.ContainsKey(key)) RefreshPreviews();
            Changed();
        };
        return field;
    }

    private string Value(string key) => ((TextBox)inputs[key]).Text;
    private bool DirectoryChanged => !first && Value("APP_DATA_DIR") != original.Str("APP_DATA_DIR");

    private FrameworkElement Number(string key)
    {
        var rule = SetupRules.Numbers[key];
        string label = rule.Unit == "" ? rule.Label : $"{rule.Label}（{rule.Unit}）";
        var field = Entry(key, label, rule.Hint);
        var scope = new Microsoft.UI.Xaml.Input.InputScope();
        scope.Names.Add(new Microsoft.UI.Xaml.Input.InputScopeName { NameValue = Microsoft.UI.Xaml.Input.InputScopeNameValue.Number });
        field.InputScope = scope;
        return Ui.Field(label, field, "整数范围：" + rule.Hint);
    }

    private Grid Switch(string key, string label, string hint)
    {
        var toggle = Register(key, new ToggleSwitch { OnContent = "开", OffContent = "关" }, label);
        toggle.IsOn = key == "ALLOW_SYNC_SOURCE" ? Initial<string>(key) switch
        {
            "yes" => true, "no" => false, _ => throw new InvalidDataException()
        } : Initial<bool>(key);
        toggle.Toggled += (_, _) => Changed();
        var text = Ui.Stack(Ui.Text(label, 14, true), Hint(hint));
        text.Spacing = 4;
        return Across(text, toggle);
    }

    private CheckBox Check(string key, CheckBox box, string text)
    {
        Register(key, box, text);
        box.Content = Ui.Text(text, 14, true);
        box.HorizontalAlignment = HorizontalAlignment.Stretch;
        box.Click += (_, _) => Changed();
        return box;
    }

    private Grid SecretBox(string key, PasswordBox box, string label, string placeholder)
    {
        Register(key, box, label);
        box.MaxLength=2048;
        box.PlaceholderText = placeholder;
        box.PasswordRevealMode = PasswordRevealMode.Hidden;
        box.PasswordChanged += (_, _) =>
        {
            if (box == secret) secretStatus.Visibility = Visibility.Collapsed;
            Changed();
        };
        var show = new Button { MinHeight = 32, Padding = new Thickness(10, 4, 10, 4) };
        void Reveal(bool visible)
        {
            box.PasswordRevealMode = visible ? PasswordRevealMode.Visible : PasswordRevealMode.Hidden;
            string action = (visible ? "隐藏" : "显示") + label;
            AutomationProperties.SetName(show, action);
            ToolTipService.SetToolTip(show, action);
            show.Content = new FontIcon { Glyph = visible ? "\uED1A" : "\uE890", FontSize = 16 };
        }
        Reveal(false);
        show.Click += (_, _) => Reveal(box.PasswordRevealMode != PasswordRevealMode.Visible);
        box.Unloaded += (_, _) => Reveal(false);
        return Across(box, show);
    }

    private static string NewSecret() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    private FrameworkElement Security()
    {
        string label = first ? "管理员密码" : "新管理员密码";
        var login = Ui.Stack(Heading("\uE72E", "管理员登录"),
            Hint("登录绘坊和保存设置时使用。请输入 8–1024 个字符，不能包含空白。"),
            Pair(Ui.Field(label, SecretBox("ADMIN_PASSWORD", password, label, first ? "至少 8 个字符" : "留空不修改")),
                Ui.Field("确认密码", SecretBox("repeatPassword", repeat, "确认密码", "再次输入密码"))));
        if (first) secret.Password = NewSecret();
        var key = Ui.Stack(Heading("\uE8D7", "应用密钥"),
            Hint(first ? "已为你生成 32 字节随机密钥。首次使用可直接备份；如果要接入已有数据库，请改填原密钥。"
                : "留空沿用原密钥。接入其他数据库时，请填写与它匹配的密钥。"),
            SecretBox("APP_SECRET", secret, "应用密钥", first ? "使用随机密钥或填写原密钥" : "留空不修改"),
            Hint("密钥需为 8–1024 个字符，不能包含空白。"));
        if (first)
        {
            secretStatus.Visibility = Visibility.Collapsed;
            key.Children.Add(Ui.Row(Ui.Button("复制密钥", CopySecret, false, "\uE8C8"),
                Ui.Async("重新生成", app, GenerateAsync, false, "\uE72C")));
            key.Children.Add(secretStatus);
        }
        key.Children.Add(Warning("请单独备份密钥。config 目录含有密钥，请勿分享。已有数据库不能直接更换密钥，升级、迁移或恢复时都要使用原密钥。"));
        if (first) return Ui.Stack(Ui.Card(login), Ui.Card(SourceOptions(key)), Ui.Card(RecoveryOptions()));
        key.Children.Add(Ui.Button(R("凭据恢复中心", "Credential recovery"), () => app.Navigate("recovery"), false, "\uE72E"));
        return Ui.Stack(login, key);
    }

    private void CopySecret()
    {
        if (secret.Password.Length == 0) { Invalid("APP_SECRET", "请先生成或填写密钥。"); return; }
        app.Copy(secret.Password,true);
        secretStatus.Text = "请将密钥单独保存在安全的位置。若剪贴板不可用，可显示密钥后手动备份。";
        secretStatus.Visibility = Visibility.Visible;
    }

    private async Task GenerateAsync()
    {
        if (secret.Password.Length > 0 && !await app.ConfirmAsync("重新生成应用密钥？",
            "这会覆盖当前填写的密钥。已有数据库必须沿用原密钥。", "重新生成")) return;
        if (lifetime.IsCancellationRequested || saving) return;
        secret.Password = NewSecret();
        secretStatus.Text = "已生成新密钥，请重新备份。";
        secretStatus.Visibility = Visibility.Visible;
    }

    private FrameworkElement Storage()
    {
        var directory = Entry("APP_DATA_DIR", "数据目录", @"例如 .\data 或 D:\PictelierData");
        var choose = Ui.Async("选择文件夹", app, async () =>
        {
            string? path = await app.PickFolderAsync();
            if (!lifetime.IsCancellationRequested && !saving && !string.IsNullOrEmpty(path)) directory.Text = path;
        }, false, "\uE8B7");
        directoryNotice = Ui.Stack(Warning($"原目录：{original.Str("APP_DATA_DIR")}\n切到空目录会创建新数据库。要保留原数据，请先单独备份和迁移。"),
            Check("confirmDataChange", confirm, "我已了解：仅切换目录，不自动搬移数据。"));
        directoryNotice.Visibility = Visibility.Collapsed;
        return Ui.Card(Ui.Stack(Heading("\uE8B7", "作品与数据"),
            Ui.Field("实例名称", Entry("INSTANCE_NAME", "实例名称", "例如：我的绘坊")),
            Ui.Field("数据目录", Across(directory, choose),
                @"默认的 .\data 与启动器同级。可填本机相对或绝对路径，避免链接和联接点。升级请沿用原目录和原密钥。"), directoryNotice));
    }

    private FrameworkElement Network()
    {
        var host = Register("HOST", new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch }, "监听地址");
        host.Items.Add(Localize.T("仅本机 · 127.0.0.1"));
        host.Items.Add(Localize.T("IPv4 所有网卡 · 0.0.0.0"));
        host.Items.Add(Localize.T("IPv4 / IPv6 双栈 · ::"));
        host.SelectedIndex = Initial<string>("HOST") switch { "127.0.0.1" => 0, "0.0.0.0" => 1, "::" => 2, _ => throw new InvalidDataException() };
        host.SelectionChanged += (_, _) => { if (ready) { RefreshPreviews(); Changed(); } };
        var web=Switch("WEB_ENABLED", "开启网页服务", "关闭后释放网页端口，WinUI 仍可独立使用。网页、入站同步和公网参考图将不可用，原端口与路径设置保留。");
        ((ToggleSwitch)inputs["WEB_ENABLED"]).Toggled+=(_,_)=>{if(ready)RefreshPreviews();};
        return Ui.Card(Ui.Stack(Heading("\uE774", "服务与访问"),web,
            Pair(Ui.Field("监听地址", host), Number("APP_PORT")), local, exposed));
    }

    private const string ResetWarning = "本副本的旧配对授权、槽位、预约、站内信和登录会话将被清除。作品与应用设置会保留。";

    private FrameworkElement Upload() => Ui.Stack(
        Ui.Text("上传限制", 15, true), Pair(Number("UPLOAD_MAX_FILE_MB"), Number("UPLOAD_MAX_TOTAL_MB")),
        Hint("每个文件和本次全部文件的总大小都要满足相应限制。"),
        Switch("ALLOW_SYNC_SOURCE", "允许作为同步源", "开启后可生成同步码，供其他实例从这里同步。关闭不影响主动接收数据。"),
        Ui.Text("实例身份", 15, true),
        Hint("修改管理员密码不会改变指纹。换机后绘坊会自动更新指纹，保留作品，需重新配对，无须手动重置。"),
        Hint("同步指纹由 Windows 本机保护的实例随机值和 scrypt(APP_SECRET, 独立随机盐) 的结果经 HKDF 共同派生。"),
        Check("rotateIdentity", rotate, "作为新实例，重新生成同步指纹"),
        Hint("仅适用于同一台电脑上整套复制后独立运行的副本。只在本次保存时执行。"), Warning(ResetWarning));

    private FrameworkElement Route(string key, string placeholder = "默认从根目录访问")
    {
        var preview = Hint("");
        previews.Add(key, preview);
        string label = SetupRules.Paths[key].Label;
        var stack = Ui.Stack(Ui.Field(label, Entry(key, label, placeholder)), preview);
        stack.Spacing = 4;
        return stack;
    }

    private void RefreshPreviews()
    {
        string home = Value("APP_BASE_PATH");
        foreach (var (key, preview) in previews) preview.Text = SetupRules.Preview(key, Value(key), home);
        bool web=((ToggleSwitch)inputs["WEB_ENABLED"]).IsOn;
        inputs["HOST"].IsEnabled=inputs["APP_PORT"].IsEnabled=web;
        exposed.IsOpen = web && ((ComboBox)inputs["HOST"]).SelectedIndex > 0;
        local.Text = !web ? "仅桌面 · 网页已关闭" : SetupRules.Numbers["APP_PORT"].Accepts(Value("APP_PORT"), out var port)
            ? $"本机网页地址  http://127.0.0.1:{port}{previews["APP_BASE_PATH"].Text}" : "请填写有效端口。";
    }

    private FrameworkElement Paths() => Ui.Stack(
        Hint("仅在部署子路径或反向代理时需要设置。可填 web 或 /web/，不能有空白。下方显示实际路径。"),
        Ui.Text("页面与静态资源", 15, true),
        Pair(Route("APP_BASE_PATH"), Route("ASSETS_BASE_PATH", "默认沿用主页前缀")),
        Hint("如需将静态资源固定在根目录下，请将静态资源前缀设为 /。"),
        Ui.Text("后端服务", 15, true), Hint("下列前缀彼此独立，留空都从根目录访问，不继承主页前缀。"),
        Pair(Route("API_BASE_PATH"), Route("MEDIA_BASE_PATH")), Pair(Route("REFERENCE_BASE_PATH"), Route("HEALTH_BASE_PATH")),
        Hint("使用公网参考图时，反向代理须保留完整路径和签名参数。修改后请重新检测节点。"),
        Pair(Route("SYNCSERVER_BASE_PATH"), Hint("只填写前缀，绘坊会自动追加 /syncserver。接收端只需填写同步源的主页地址。")));

    private FrameworkElement Proxy() => Ui.Stack(
        Hint("只在本机使用绘坊时，通常无需修改。"),
        Ui.Field("受信任的代理", Entry("TRUSTED_PROXIES", "受信任的代理", "留空不信任转发 IP"),
            "只填写实际反向代理的 IP 或受限 CIDR 网段，多个地址用英文逗号分隔。"),
        Ui.Field("允许跨域的来源", Entry("CORS_ORIGIN", "允许跨域的来源", "协议、主机和端口"),
            "填写单个 HTTP(S) 来源，不含路径。* 表示允许所有来源。"));

    private FrameworkElement Runtime() => Ui.Stack(
        Switch("AUTO_OPEN", "启动时显示主窗口", "关闭后，启动时可从系统托盘打开绘坊。"),
        Switch("RESTART_ON_FAILURE", "异常退出后自动重试", "服务异常退出时，每分钟最多重试 3 次。"),
        Ui.Text("资源上限", 15, true), Hint("填 0 表示不限制。上限过低可能导致启动或处理图片失败。"),
        Pair(Number("MEM_LIMIT_MB"), Number("PIDS_LIMIT")),
        Hint("服务固定使用生产环境（NODE_ENV = production）与内置静态资源（WEB_DIST_DIR）。"),
        Hint("Windows 10 1809 及以上或 Windows 11 x64；Windows Server 2019 / 2022 / 2025 x64 桌面体验版。"));

    private FrameworkElement Health() => Ui.Stack(
        Ui.Text("健康检查", 15, true), Pair(Number("HEALTH_INTERVAL_SEC"), Number("HEALTH_TIMEOUT_SEC")),
        Pair(Number("HEALTH_RETRIES"), Number("HEALTH_START_PERIOD_SEC")),
        Hint("启动宽限期给服务留出准备时间。连续检查失败达到阈值时会提示异常，不会强制停止服务。"),
        Ui.Text("日志轮转", 15, true), Pair(Number("LOG_MAX_MB"), Number("LOG_MAX_FILES")));
}
