using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Pictelier;

internal sealed partial class SyncPage : UserControl
{
    private const string SyncApi = "/api/admin/instance-sync/";
    private readonly Studio app;
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private CancellationTokenSource? lifetime;
    private ScrollViewer page = null!;
    private ToggleButton[] tabs = [];
    private int tab;
    private readonly StackPanel receiver = Ui.Stack(), source = Ui.Stack(), inbox = Ui.Stack();
    private ContentControl receiverHost = null!, inboxHost = null!;
    private readonly TextBlock lastUpdate = Hint("正在读取同步状态…"), readError = Hint("");
    private JsonObject maintenance = new();
    private bool Active => maintenance.Flag("active");
    private bool Sending => Active && maintenance.Str("operation") == "instance_sync_send";
    private bool Receiving => Active && maintenance.Str("operation") == "instance_sync_receive";

    // A slow list request must not block the progress/stop controls. Invalidate
    // outstanding reads when a local mutation supersedes them.
    private sealed class Feed(string title)
    {
        public readonly string Title = title;
        public bool Reading;
        public long Next;
        public int Revision;
        public string? Error;
        public void Refresh() { Revision++; Next = 0; }
    }

    private readonly Feed statusFeed = new("同步状态"), slotFeed = new("接收槽位"),
        grantFeed = new("来源授权"), mailFeed = new("站内信");

    public SyncPage(Studio app)
    {
        this.app = app;
        if (!app.IsAdmin)
        {
            Content = Ui.Page("跨实例同步", "需要管理员权限。", Ui.Card(Ui.Stack(
                Ui.Text("请先以管理员身份登录，再管理配对和同步。"),
                Ui.Button("前往登录", () => app.Navigate("login"), true))));
            return;
        }
        maintenance = app.Auth.Obj("maintenance");
        sourcePaused = app.Auth.Flag("syncSourcePaused");
        tabs = Choices(["接收作品", "发码与授权", "站内信"], SelectTab);
        SetUnread(app.Auth.Num("unreadSyncMessages"));
        var refresh = Ui.Button("刷新", RefreshAll, glyph: "\uE72C");
        lastUpdate.VerticalAlignment = VerticalAlignment.Center;
        readError.Visibility = Visibility.Collapsed;
        BuildReceiver();
        BuildSource();
        BuildActivity();
        BuildInbox();
        receiverHost = Gate(receiver);
        inboxHost = Gate(inbox);
        page = Ui.Page("跨实例同步", "Pictelier-Sync/2   ·   在可信的绘坊实例之间合并作品，不覆盖本机已有作品。",
            Ui.Stack(Ui.Row(refresh, lastUpdate), readError, activity, reservations, Columns(0, tabs), receiverHost, source, inboxHost), 860);
        Content = page;
        SelectTab(0);
        PaintActivity();
        clock.Tick += (_, _) => Tick();
        Loaded += (_, _) =>
        {
            if (lifetime != null) return;
            lifetime = new CancellationTokenSource();
            clock.Start();
            RefreshAll();
        };
        Unloaded += (_, _) =>
        {
            clock.Stop();
            var old = lifetime;
            lifetime = null;
            old?.Cancel();
            old?.Dispose();
            ResetConnectionCheck();
            ClearIssuedCode();
            pairCode.Password = "";
        };
    }

    private void SelectTab(int index)
    {
        if (tab != index)
        {
            ResetConnectionCheck();
            ClearIssuedCode();
            pairCode.Password = "";
        }
        tab = index;
        Mark(tabs, tab);
        receiverHost.Visibility = Show(tab == 0);
        source.Visibility = Show(tab == 1);
        inboxHost.Visibility = Show(tab == 2);
        ShowReadErrors();
        if (tab == 1) { grantFeed.Refresh(); statusFeed.Refresh(); }
        if (tab == 2) mailFeed.Refresh();
        Tick();
    }

    private void RefreshAll()
    {
        statusFeed.Refresh();
        grantFeed.Refresh();
        slotFeed.Refresh();
        mailFeed.Refresh();
        Tick();
    }

    private void Tick()
    {
        if (lifetime == null) return;
        TickPending();
        if (cooldownUntil > 0 && cooldownUntil <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
        {
            PaintManualStart();
            slotFeed.Refresh();
        }
        // Auth supplies the source pause flag. The maintenance endpoint alone
        // is sufficient for rapid receiver progress polls.
        if (Receiving || (starting && !Sending))
            Poll(statusFeed, "/api/admin/data/export/status", 1000, data => SetActivity(data.AsObject()));
        else
            Poll(statusFeed, "/api/auth/status", Active ? 1200 : 4500, data =>
            {
                if (!data.Flag("authenticated") || data.Str("role") != "admin")
                {
                    ClearIssuedCode();
                    pairCode.Password = "";
                    app.Notify("管理员会话已失效，请重新登录。", true);
                    app.Navigate("login");
                    return;
                }
                sourcePaused = data.Flag("syncSourcePaused");
                SetActivity(data.Obj("maintenance"));
                PaintPause();
            });
        if ((!slotWriting || starting) && !cancelling)
            Poll(slotFeed, SyncApi + "slots", SlotRefreshDelay(), data => SetSlots(data.AsArray()));
        if (tab == 1 && !sourceWriting)
        {
            long at = Environment.TickCount64;
            Poll(grantFeed, SyncApi + "grants", Pending ? 1500 : 15000, data => SetGrants(data.AsObject(), at));
        }
        if (!markingRead) Poll(mailFeed, SyncApi + "inbox", 15000, data => SetInbox(data.AsArray()));
    }

    private void Poll(Feed feed, string route, int delay, Action<JsonNode> apply)
    {
        if (lifetime == null || feed.Reading || feed.Next > Environment.TickCount64) return;
        var token = lifetime.Token;
        var revision = feed.Revision;
        feed.Reading = true;
        feed.Next = Environment.TickCount64 + delay;
        _ = app.Observe(async () =>
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            try
            {
                var value = await app.Api.GetAsync(route, timeout.Token);
                if (token.IsCancellationRequested || feed.Revision != revision) return;
                apply(value);
                feed.Error = null;
                if (feed == statusFeed) lastUpdate.Text = $"状态更新于 {DateTime.Now:HH:mm:ss}";
            }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested || feed.Revision != revision) return;
                feed.Error = ex is OperationCanceledException ? "读取超时" : ex.Message;
                feed.Next = Environment.TickCount64 + 5000;
            }
            finally
            {
                feed.Reading = false;
                if (!token.IsCancellationRequested) ShowReadErrors();
            }
        });
    }

    private void ShowReadErrors()
    {
        var errors = new[] { statusFeed, slotFeed, grantFeed, mailFeed }
            .Where(f => f.Error != null && (f != grantFeed || tab == 1))
            .Select(f => $"{f.Title}：{f.Error}");
        readError.Text = string.Join("\n", errors);
        readError.Visibility = Show(readError.Text.Length != 0);
    }

    private void UpdateEnabled()
    {
        receiverHost.IsEnabled = slots != null && !Active && !slotWriting && !cancelling;
        issueForm.IsEnabled = !Active && !sourceWriting && !slotWriting;
        var canManage = (!Active || Sending) && !sourceWriting;
        uploadForm.IsEnabled = grantList.IsEnabled = pendingCard.IsEnabled = sourcePause.IsEnabled = livePause.IsEnabled = canManage;
        reservations.IsEnabled = !cancelling && (!slotWriting || starting);
        inboxHost.IsEnabled = !markingRead && !Active;
        stopActions.IsEnabled = !stopping;
    }

    private Button Command(string text, Func<CancellationToken, Task> run, bool accent = false, string? glyph = null)
        => Ui.Async(text, app, async () =>
        {
            if (lifetime == null) return;
            var token = lifetime.Token;
            try { await run(token); }
            catch (Exception) when (token.IsCancellationRequested) { }
        }, accent, glyph);

    private static TextBlock Hint(string text) => Ui.Text(text, 13, muted: true);
    private static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    private static ContentControl Gate(UIElement content) => new()
    {
        Content = content, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        HorizontalAlignment = HorizontalAlignment.Stretch, IsTabStop = false
    };

    private static ToggleButton[] Choices(string[] labels, Action<int> select) =>
        labels.Select((label, index) =>
        {
            var button = new ToggleButton
            {
                Content = label, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Stretch,
                MinWidth = 0, MinHeight = 38, Padding = new Thickness(5, 6, 5, 6), CornerRadius = new CornerRadius(8)
            };
            button.Click += (_, _) => select(index);
            return button;
        }).ToArray();

    private static void Mark(ToggleButton[] choices, int index)
    {
        for (int i = 0; i < choices.Length; i++) choices[i].IsChecked = i == index;
    }

    private static Grid Columns(double stackBelow, params FrameworkElement[] items)
    {
        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        foreach (var item in items)
        {
            if (item is Button) item.HorizontalAlignment = HorizontalAlignment.Stretch;
            grid.Children.Add(item);
        }
        bool vertical = false;
        void Layout(bool stack)
        {
            vertical = stack;
            grid.ColumnDefinitions.Clear();
            grid.RowDefinitions.Clear();
            for (int i = 0; i < items.Length; i++)
            {
                if (stack) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                else grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(items[i], stack ? 0 : i);
                Grid.SetRow(items[i], stack ? i : 0);
            }
        }
        Layout(false);
        if (stackBelow > 0) grid.SizeChanged += (_, args) =>
        {
            var stack = args.NewSize.Width < stackBelow;
            if (vertical != stack) Layout(stack);
        };
        return grid;
    }

    private static long Long(JsonNode? obj, string name) => obj?[name] is JsonValue value &&
        long.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;

    private static string Beijing(long ms, bool seconds = false) => ms is > 0 and < 253402272000000
        ? DateTimeOffset.FromUnixTimeMilliseconds(ms).ToOffset(TimeSpan.FromHours(8))
            .ToString(seconds ? "yyyy-MM-dd HH:mm:ss" : "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC+8" : "—";

    private static string Fingerprint(JsonNode item)
    {
        string value = item.Str("fingerprint");
        // Older servers may return a full digest. Never render it unmasked.
        return Regex.IsMatch(value, @"\A[a-f0-9]{8}(?:…|[a-f0-9]{48})[a-f0-9]{8}\z")
            ? value[..8] + "…" + value[^8..] : "…";
    }

    private static string Scope(JsonNode item) => item.Flag("includeUsers")
        ? "管理员作品和使用码用户作品" : "仅管理员作品";

    private static string Plan(JsonNode entry, bool windowOnly = false)
    {
        var window = entry.Obj("schedule").Obj("window");
        string start = window.Str("start"), end = window.Str("end");
        if (start.Length == 0 || end.Length == 0) return Localize.T("同步时间或允许时段无效");
        if (string.CompareOrdinal(start, end) > 0) end = Localize.English ? end + " (next day)" : "次日 " + end;
        string range = Localize.English ? $"Scheduled sync window: {start} to {end}  ·  UTC+8" : $"定时同步时段：{start} 至 {end}  ·  UTC+8";
        if (windowOnly) return range;
        var interval = entry.Obj("interval");
        int minutes = interval.Num("minutes");
        string cadence = interval.Str("unit") switch
        {
            "days" => Localize.English ? $"Every {interval.Num("days")} d" : $"每 {interval.Num("days")} 天",
            "hours" when minutes < 60 => Localize.English ? $"Every {minutes} min" : $"每 {minutes} 分钟",
            "hours" when minutes % 60 == 0 => Localize.English ? $"Every {minutes / 60} h" : $"每 {minutes / 60} 小时",
            "hours" => Localize.English ? $"Every {minutes / 60} h {minutes % 60} min" : $"每 {minutes / 60} 小时 {minutes % 60} 分钟",
            _ => Localize.T("仅手动同步")
        };
        return $"{cadence}  ·  {range}";
    }
}
