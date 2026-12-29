using System.Globalization;

namespace Pictelier;

internal sealed partial class DistributionPage : UserControl
{
    private const string SettingsRoute = "/api/admin/distribution";
    private const string CodesRoute = "/api/admin/usage-codes";
    private readonly Studio _app;
    private readonly StackPanel _body = Ui.Stack();
    private readonly StackPanel _settings = Ui.Stack();
    private readonly StackPanel _codesPanel = Ui.Stack();
    private readonly TextBlock _status = Ui.Text("正在读取分发设置…", 13, muted: true);
    private CancellationTokenSource? _lifetime;
    private List<JsonObject> _profiles = [];
    private List<JsonObject> _codes = [];
    private bool _busy;

    public DistributionPage(Studio app)
    {
        _app = app;
        if (!app.IsAdmin)
        {
            Content = Ui.Page("分发管理", "仅管理员可使用此功能。", Ui.Stack());
            return;
        }

        _body.Children.Add(Ui.Row(Ui.Button("使用流水", () => app.Navigate("events")),
            Ui.Button("公告管理", () => app.Navigate("reminderAdmin")),
            ActionButton("刷新", LoadAsync)));
        _body.Children.Add(_status);
        _body.Children.Add(_settings);
        _body.Children.Add(_codesPanel);
        Content = Ui.Page("分发管理", "管理使用码、节点权限与生成额度。", _body);
        Loaded += async (_, _) =>
        {
            if (_lifetime != null) return;
            _lifetime = new CancellationTokenSource();
            await app.Run(() => ExecuteAsync(LoadAsync));
        };
        Unloaded += (_, _) =>
        {
            _lifetime?.Cancel();
            _lifetime?.Dispose();
            _lifetime = null;
            _busy = false;
        };
    }

    private Button ActionButton(string title, Func<CancellationToken, Task> action, bool accent = false) =>
        Ui.Async(title, _app, () => ExecuteAsync(action), accent);

    private async Task ExecuteAsync(Func<CancellationToken, Task> action)
    {
        if (_busy || _lifetime == null || !_app.IsAdmin) return;
        var ct = _lifetime.Token;
        _busy = true;
        _body.IsHitTestVisible = false;
        try { await action(ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                _body.IsHitTestVisible = true;
                _busy = false;
            }
        }
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        _status.Text = "正在读取分发设置、节点和使用码…";
        try
        {
            var data = await Task.WhenAll(_app.Api.GetAsync(SettingsRoute, ct),
                _app.Api.GetAsync("/api/admin/provider-profiles", ct), _app.Api.GetAsync(CodesRoute, ct));
            ct.ThrowIfCancellationRequested();
            _profiles = data[1].AsArray().OfType<JsonObject>().ToList();
            _codes = data[2].Arr("items").OfType<JsonObject>().ToList();
            ShowSettings(data[0].AsObject());
            ShowCodes();
        }
        catch when (!ct.IsCancellationRequested)
        {
            _status.Text = "未能更新分发数据，请检查连接后刷新。";
            throw;
        }
    }

    private static bool IsVideo(JsonObject profile) => profile.Str("apiMode") is "videos" or "muse_videos";

    private static string ProfileLabel(JsonObject profile)
    {
        var name = profile.Str("remarkName").Trim();
        if (name.Length == 0) name = profile.Str("name", profile.Str("id"));
        return $"{(IsVideo(profile) ? "视频" : "图片")} · {name}";
    }

    private static TextBox NumericInput(JsonNode? value, string placeholder = "") => new()
    {
        Text = value?.ToString() ?? "", PlaceholderText = placeholder,
        InputScope = new Microsoft.UI.Xaml.Input.InputScope
        {
            Names = { new Microsoft.UI.Xaml.Input.InputScopeName { NameValue = Microsoft.UI.Xaml.Input.InputScopeNameValue.Number } }
        }
    };

    private static int Number(TextBox box, string label, int min = 0, int max = int.MaxValue)
    {
        if (int.TryParse(box.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n)
            && n >= min && n <= max) return n;
        box.Focus(FocusState.Programmatic);
        throw new ArgumentException($"{label}须为 {min}–{max} 的整数。");
    }

    private static Grid Pair(FrameworkElement left, FrameworkElement right)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(left);
        grid.Children.Add(right);
        void ArrangePair(bool narrow)
        {
            grid.RowSpacing = narrow ? 10 : 0;
            Grid.SetColumnSpan(left, narrow ? 2 : 1);
            Grid.SetColumnSpan(right, narrow ? 2 : 1);
            Grid.SetColumn(right, narrow ? 0 : 1);
            Grid.SetRow(right, narrow ? 1 : 0);
        }
        ArrangePair(false);
        grid.SizeChanged += (_, e) => ArrangePair(e.NewSize.Width < 500);
        return grid;
    }

    private void ShowSettings(JsonObject current)
    {
        _status.Text = $"分发{(current.Flag("enabled") ? "已开启" : "已关闭")}  ·  同时执行 {current.Num("maxConcurrentTasks")} 个任务  ·  {_profiles.Count} 个节点";
        var enabled = new ToggleSwitch
        {
            Header = "使用码分发", OnContent = "已开启", OffContent = "已关闭", IsOn = current.Flag("enabled")
        };
        var tasks = NumericInput(current["maxConcurrentTasks"] ?? JsonValue.Create(2));
        var perTask = NumericInput(current["maxRequestsPerTask"] ?? JsonValue.Create(2));
        var perProvider = NumericInput(current["maxRequestsPerProvider"] ?? JsonValue.Create(4));
        var form = Ui.Stack(Pair(enabled, Ui.Field("同时执行任务数（1–50）", tasks)),
            Pair(Ui.Field("单任务并发请求（1–16）", perTask), Ui.Field("单节点默认并发（1–50）", perProvider)));
        var overrides = new Dictionary<string, TextBox>();
        var limits = current.Obj("providerRequestLimits");
        if (_profiles.Count > 0)
        {
            form.Children.Add(Ui.Text("节点并发上限 · 留空使用默认值，单独设置为 1–50。", 13, muted: true));
            foreach (var profile in _profiles)
            {
                string id = profile.Str("id");
                var input = NumericInput(limits[id], "跟随默认值");
                overrides.Add(id, input);
                form.Children.Add(Pair(Ui.Text(ProfileLabel(profile)), input));
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(input, ProfileLabel(profile) + "并发上限");
            }
        }
        form.Children.Add(ActionButton("保存分发设置", async ct =>
        {
            var nextLimits = limits.DeepClone().AsObject();
            foreach (var (id, input) in overrides)
            {
                if (string.IsNullOrWhiteSpace(input.Text)) nextLimits.Remove(id);
                else nextLimits[id] = Number(input, "节点并发上限", 1, 50);
            }
            var result = await _app.Api.PutAsync(SettingsRoute, new
            {
                enabled = enabled.IsOn,
                maxConcurrentTasks = Number(tasks, "同时执行任务数", 1, 50),
                maxRequestsPerTask = Number(perTask, "单任务并发请求", 1, 16),
                maxRequestsPerProvider = Number(perProvider, "单节点默认并发", 1, 50),
                providerRequestLimits = nextLimits
            }, ct);
            ct.ThrowIfCancellationRequested();
            ShowSettings(result.AsObject());
            _app.Notify("分发设置已保存。");
        }, true));
        _settings.Children.Clear();
        _settings.Children.Add(new Expander
        {
            Header = "分发设置与并发限制", Content = form,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        });
    }
}
