using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Pictelier;

// Only non-secret settings are returned by the child process.
internal sealed partial class SetupForm(Studio app, JsonObject state, CancellationToken lifetime)
{
    private readonly bool first = state.Flag("first");
    private readonly JsonObject original = state.Obj("config");
    private readonly Dictionary<string, Control> inputs = [];
    private readonly Dictionary<string, Expander> groups = [];
    private readonly Dictionary<string, TextBlock> previews = [];
    private Expander? section;
    private bool choosingAccount, saving, ready;
    private readonly ScrollViewer viewport = new()
    {
        HorizontalScrollMode = ScrollMode.Disabled,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private readonly StackPanel account = Ui.Stack(), service = Ui.Stack();
    private readonly TextBlock title = Ui.Text("", 26, true), intro = Hint(""), status = Ui.Text("", 13, true);
    private readonly TextBlock feedback = Ui.Text("", 13), secretStatus = Hint(""), local = Hint("");
    private readonly ProgressBar progress = new() { Maximum = 2, Height = 5 };
    private readonly CheckBox confirm = new(), rotate = new();
    private readonly PasswordBox password = new(), repeat = new(), secret = new(), current = new();
    private readonly InfoBar exposed = Warning("其他设备可能访问此服务。请仅在可信网络使用，并通过 Windows 防火墙限制访问范围。");
    private readonly Grid root = new() { MaxWidth = 840, Margin = new Thickness(18, 0, 18, 16), RowSpacing = 10 };
    private FrameworkElement directoryNotice = null!, authentication = null!;
    private Button next = null!, previous = null!, reopen = null!;
    private Control? invalid;

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    private static TextBlock Hint(string text) => Ui.Text(text, 13, false, true);
    private static InfoBar Warning(string text) => new() { Message = text, IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Warning };
    private static Border Tint(UIElement content, int padding = 10) => new()
    {
        Background = new SolidColorBrush(Color.FromArgb(24, 60, 134, 245)), CornerRadius = new CornerRadius(10),
        Padding = new Thickness(padding), Child = content
    };

    private static Grid Across(FrameworkElement left, FrameworkElement right, bool pair = false)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        var star = new GridLength(1, GridUnitType.Star);
        grid.ColumnDefinitions.Add(new() { Width = star });
        grid.ColumnDefinitions.Add(new() { Width = pair ? star : GridLength.Auto });
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        if (pair)
        {
            grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            bool stacked = false;
            grid.SizeChanged += (_, e) =>
            {
                bool narrow = e.NewSize.Width < 470;
                if (stacked == narrow) return;
                stacked = narrow;
                Grid.SetColumnSpan(left, narrow ? 2 : 1);
                Grid.SetColumn(right, narrow ? 0 : 1);
                Grid.SetRow(right, narrow ? 1 : 0);
                Grid.SetColumnSpan(right, narrow ? 2 : 1);
                grid.RowSpacing = narrow ? 10 : 0;
            };
        }
        return grid;
    }

    private static Grid Pair(FrameworkElement left, FrameworkElement right) => Across(left, right, true);
    private static Grid Heading(string icon, string label) => AcrossIcon(
        Tint(new FontIcon { Glyph = icon, FontSize = 16 }, 8), Ui.Text(label, 16, true));

    private static Grid AcrossIcon(FrameworkElement icon, FrameworkElement text)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(icon);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        return grid;
    }

    private Expander Category(string icon, string label, Func<FrameworkElement> content)
    {
        var expander = new Expander { Header = Heading(icon, label), HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(expander, label);
        section = expander;
        expander.Content = content();
        section = null;
        return expander;
    }

    internal FrameworkElement Build()
    {
        if (state.Flag("locked")) return LockedSetup();
        var body = Ui.Stack(Across(title, Tint(status, 8)), intro, progress);
        body.Margin = new Thickness(2, 18, 12, 8);
        var fault = state.Str("error");
        if (fault.Length > 0)
        {
            var problem = Warning(PortablePage.SafeMessage(fault));
            problem.Title = "上次运行遇到问题";
            problem.IsClosable = true;
            body.Children.Add(problem);
        }
        if (first)
        {
            account.Children.Add(Security());
            body.Children.Add(account);
        }
        else
        {
            progress.Visibility = Visibility.Collapsed;
            body.Children.Add(Category("\uE72E", "账户与安全 · 修改管理员密码或密钥", Security));
        }
        service.Children.Add(Storage());
        service.Children.Add(Network());
        service.Children.Add(Ui.Text("进阶设置", 20, true));
        service.Children.Add(Hint("以下选项可保留默认值，以后也可以从绘坊或托盘调整。"));
        service.Children.Add(Category("\uE898", "上传与同步", Upload));
        service.Children.Add(Category("\uE8B7", "访问路径", Paths));
        service.Children.Add(Category("\uE774", "代理与跨域", Proxy));
        service.Children.Add(Category("\uE9E9", "启动与资源", Runtime));
        service.Children.Add(Category("\uE9D9", "健康检查与日志", Health));
        body.Children.Add(service);
        viewport.Content = body;
        root.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.Children.Add(viewport);
        var footer = Footer();
        Grid.SetRow(footer, 1);
        root.Children.Add(footer);
        RefreshPreviews();
        Step(first);
        ready = true;
        return root;
    }

    private Border Footer()
    {
        previous = Ui.Button("上一步", () => Step(true), false, "\uE72B");
        next = Ui.Button("继续", () => _ = app.Run(SubmitAsync), true);
        next.MinHeight = 40;
        next.Padding = new Thickness(18, 6, 18, 6);
        reopen = Ui.Button("重新打开设置", () => app.Send("settings"));
        reopen.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(feedback, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var messages = new ScrollViewer { MaxHeight = 74, Content = feedback, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        authentication = SecretBox("currentPassword", current, "当前管理员密码", "当前管理员密码");
        authentication.Visibility = Show(!first);
        var actions = first ? Across(messages, Ui.Row(previous, next)) : Across(authentication, next);
        var stack = first ? Ui.Stack(actions, reopen) : Ui.Stack(messages, actions, reopen);
        stack.Spacing = 8;
        var footer = Ui.Card(stack);
        footer.Padding = new Thickness(14, 10, 14, 10);
        return footer;
    }

    private void Step(bool security)
    {
        recoveryDisplay.PasswordRevealMode = PasswordRevealMode.Hidden;
        sourceCredential.PasswordRevealMode = security ? PasswordRevealMode.Peek : PasswordRevealMode.Hidden;
        choosingAccount = first && security;
        account.Visibility = Show(choosingAccount);
        service.Visibility = Show(!choosingAccount);
        previous.Visibility = Show(first && !choosingAccount);
        progress.Value = choosingAccount ? 1 : 2;
        if (first)
        {
            title.Text = choosingAccount ? "欢迎使用绘坊" : "确认服务与存储";
            status.Text = choosingAccount ? "第 1 步 / 共 2 步" : "第 2 步 / 共 2 步";
            intro.Text = choosingAccount ? R("设置本次使用的管理员密码，选择新建或恢复，然后单独保存新恢复码。", "Set your admin password, choose a new or existing workspace and save the new recovery code separately.")
                : Restoring ? R("请选择已停机备份的原数据目录副本。请核对网页开关和监听地址，避免意外对外开放。", "Choose a complete offline copy of your data directory. Check Web access and the listening address before starting.")
                : R("默认监听所有 IPv4 网卡的 8787 端口。双栈也会开放 IPv6，请核对防火墙。限本机使用请选择「仅本机」。", "Default: port 8787 on all IPv4 interfaces. Dual stack also exposes IPv6; review your firewall. Choose Local only for this PC.");
        }
        else
        {
            title.Text = "便携版设置";
            status.Text = state.Flag("running") ? "服务运行中" : state.Str("error").Length > 0 ? "启动异常" : "已停止";
            intro.Text = "管理这台电脑上的绘坊服务。原密码和密钥不会显示，留空即可沿用。";
        }
        Label(choosingAccount ? "下一步" : first ? "保存并启动" : "保存并应用");
        Message(choosingAccount ? R("请将恢复码保存在程序和数据目录以外。", "Keep the recovery code outside the app and data directories.") :
            first ? "其余选项可沿用默认设置。" : "输入当前管理员密码后保存。服务将自动重启。 ");
        viewport.ChangeView(null, 0, null, true);
    }

    private void Label(string value)
    {
        next.Content = Localize.T(value);
        AutomationProperties.SetName(next, Localize.T(value));
    }

    private void Message(string value, bool error = false)
    {
        feedback.Text = error ? "⚠  " + value : value;
        feedback.Opacity = error ? 1 : .78;
    }

    private void Changed()
    {
        if (!ready || saving || lifetime.IsCancellationRequested) return;
        ClearError();
        Message(first ? (choosingAccount ? "完成后，下一步确认服务与存储。" : "保存后将启动绘坊。")
            : "有未保存的更改。保存后服务将自动重启。");
    }

    private void ClearError()
    {
        if (invalid == null) return;
        invalid.ClearValue(Control.BorderBrushProperty);
        AutomationProperties.SetHelpText(invalid, "");
        invalid = null;
    }

    private bool Invalid(string? key, string text)
    {
        ClearError();
        if (key != null && inputs.TryGetValue(key, out var field))
        {
            bool security = key is "ADMIN_PASSWORD" or "repeatPassword" or "APP_SECRET" or "recoverySaved" or "sourceCredential" or "recoveryFile";
            if (first && security != choosingAccount) Step(security);
            if (groups.TryGetValue(key, out var group)) group.IsExpanded = true;
            invalid = field;
            field.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 215, 79, 70));
            AutomationProperties.SetHelpText(field, text);
            root.DispatcherQueue.TryEnqueue(() =>
            {
                if (lifetime.IsCancellationRequested || field != invalid) return;
                field.Focus(FocusState.Programmatic);
                field.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = .5 });
            });
        }
        Message(text, true);
        return false;
    }
}
