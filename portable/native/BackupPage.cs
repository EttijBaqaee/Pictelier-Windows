namespace Pictelier;

internal sealed partial class BackupPage : UserControl
{
    private const string Data = "/api/admin/data/", Operations = "/api/admin/operations";
    private readonly Studio app;
    private readonly ScrollViewer page;
    private readonly ContentControl tools = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock summary = Ui.Text("正在读取媒体统计…", 14, true), jobTitle = Ui.Text("正在连接…", 15, true);
    private readonly TextBlock detail = Hint(""), queue = Hint(""), outcome = Ui.Text("", 14, true);
    private readonly ProgressBar progress = new();
    private readonly Button pause, stop, refresh;
    private readonly StackPanel transfer = Ui.Stack();
    private CancellationTokenSource? lifetime;
    private JsonNode job = new JsonObject(), ops = new JsonObject();
    private bool working, connected, reload = true, changed, restoring;
    private int revision, tab;

    public BackupPage(Studio app)
    {
        if (!app.IsAdmin) throw new InvalidOperationException("备份与维护仅限管理员使用。");
        this.app = app;
        detail.IsTextSelectionEnabled = true;
        pause = Cmd("暂停接单", TogglePauseAsync);
        refresh = Cmd("刷新", RefreshAsync);
        stop = Ui.Async("停止任务", app, StopAsync);
        stop.Visibility = transfer.Visibility = outcome.Visibility = progress.Visibility = detail.Visibility = Visibility.Collapsed;
        var status = Ui.Stack(summary, jobTitle, progress, detail, transfer, outcome, queue, Buttons(refresh, pause, stop));
        FrameworkElement[] sections = [BuildBackup(), BuildStorage(), BuildCleanup(), BuildLogs()];
        var tabs = new SelectorBar();
        foreach (var text in new[] { "备份恢复", "维护存储", "清理重置", "操作日志" })
            tabs.Items.Add(new SelectorBarItem { Text = text, Tag = tabs.Items.Count });
        tabs.SelectedItem = tabs.Items[0];
        var panel = new ContentControl { Content = sections[0], HorizontalContentAlignment = HorizontalAlignment.Stretch };
        tabs.SelectionChanged += (_, _) =>
        {
            if (tabs.SelectedItem?.Tag is not int n || n == tab) return;
            sourceSecret.Password = "";
            tab = n;
            panel.Content = sections[n];
            _ = app.Run(() => ExecuteAsync(LoadSectionAsync));
        };
        tools.Content = Ui.Stack(tabs, panel);
        Availability();
        page = Ui.Page("备份与维护", "管理本机服务器上的作品、备份和存储。危险操作需重新核验管理员密码。",
            Ui.Stack(Ui.Card(status), tools), 920);
        Content = page;
        Loaded += (_, _) =>
        {
            if (lifetime != null) return;
            lifetime = new();
            var ct = lifetime.Token;
            _ = app.Observe(() => WatchAsync(ct));
        };
        Unloaded += (_, _) =>
        {
            lifetime?.Cancel();
            lifetime?.Dispose();
            lifetime = null;
            sourceSecret.Password = "";
        };
    }

    private static TextBlock Hint(string text) => Ui.Text(text, 13, muted: true);
    private static Visibility Visible(bool yes) => yes ? Visibility.Visible : Visibility.Collapsed;
    private static void Show(TextBlock block, string text) { block.Text = text; block.Visibility = Visible(text.Length > 0); }
    private static StackPanel Buttons(params UIElement[] items)
    {
        var row = Ui.Row(items);
        row.SizeChanged += (_, e) => row.Orientation = e.NewSize.Width < (items.Length > 2 ? 390 : 290)
            ? Orientation.Vertical : Orientation.Horizontal;
        return row;
    }
    private static string LocalTime(string text) => DateTimeOffset.TryParse(text, out var dt)
        ? dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "—";
    private static long Count(JsonNode? node, string key) => long.TryParse(node.Str(key), out var n) ? Math.Max(n, 0) : 0;
    private static string Size(long n)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB"];
        double v = n;
        int k = 0;
        while (v >= 1024 && k < 6) { v /= 1024; k++; }
        return $"{v:0.##} {units[k]}";
    }

    private Button Cmd(string label, Func<CancellationToken, Task> action, bool accent = false)
        => Ui.Button(label, () => _ = app.Run(() => ExecuteAsync(action)), accent);

    private async Task ExecuteAsync(Func<CancellationToken, Task> action)
    {
        if (working || lifetime == null) return;
        var ct = lifetime.Token;
        working = true;
        revision++;
        Availability();
        try { await action(ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            working = false;
            revision++;
            if (!ct.IsCancellationRequested) Availability();
        }
    }

    private void Availability()
    {
        bool idle = connected && !working && !job.Flag("active") && !ops.Flag("busy");
        tools.IsEnabled = idle;
        refresh.IsEnabled = !working;
        pause.IsEnabled = idle;
        executePlan.IsEnabled = idle && ops.Flag("ready") && plan != null;
    }

    private void Result(string text)
    {
        Show(outcome, text);
        page.ChangeView(null, 0, null, true);
    }

    private async Task<bool> VerifyAsync(string title, string message, string accept, CancellationToken ct)
    {
        if (!app.IsAdmin) throw new InvalidOperationException("请重新以管理员身份登录。");
        var pwd = new PasswordBox { Header = "管理员密码", PlaceholderText = "仅核验本次操作" };
        var dialog = new ContentDialog
        {
            XamlRoot = app.Root.XamlRoot, RequestedTheme = ActualTheme, Title = title,
            Content = Ui.Stack(Bounded(Ui.Text(message), 250), pwd), CloseButtonText = "取消", PrimaryButtonText = accept,
            DefaultButton = ContentDialogButton.Close, IsPrimaryButtonEnabled = false
        };
        pwd.PasswordChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(pwd.Password);
        try
        {
            if (await app.ShowDialogAsync(dialog) != ContentDialogResult.Primary) return false;
            ct.ThrowIfCancellationRequested();
            var check = await app.VerifyPasswordAsync(pwd.Password, ct);
            if (!check.Flag("ok")) throw new InvalidOperationException("管理员密码核验失败，未执行操作。");
            return true;
        }
        finally { pwd.Password = ""; }
    }

    private async Task LoadContentAsync(CancellationToken ct)
    {
        var stats = await app.Api.GetAsync(Data + "media-stats", ct);
        ct.ThrowIfCancellationRequested();
        summary.Text = $"图片 {Count(stats, "imageCount"):N0} 张   ·   视频 {Count(stats, "videoCount"):N0} 个   ·   {Size(Count(stats, "totalBytes"))}";
        await LoadSectionAsync(ct);
    }

    private Task LoadSectionAsync(CancellationToken ct) => tab switch
    {
        1 => LoadStorageAsync(ct), 2 => LoadCleanupAsync(ct), 3 => LoadLogsAsync(ct), _ => Task.CompletedTask
    };

    private async Task RefreshAsync(CancellationToken ct)
    {
        await PollAsync(ct);
        await LoadContentAsync(ct);
    }

    private async Task WatchAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await PollAsync(ct);
                    if (reload && !working)
                    {
                        reload = false;
                        await app.Run(() => ExecuteAsync(async token =>
                        {
                            if (changed)
                            {
                                // Studio owns the identity transition after an overwrite. Do not consume it here.
                                token.ThrowIfCancellationRequested();
                                app.RefreshGallery();
                                await app.RefreshPrefsAsync();
                                changed = false;
                            }
                            await LoadContentAsync(token);
                        }));
                    }
                }
                catch (ApiError e) when (e.Status == 401 && !ct.IsCancellationRequested)
                {
                    connected = false;
                    Availability();
                    // The Studio auth pulse drops the old gallery, drafts and cache before returning to login.
                    sourceSecret.Password = "";
                    Content = Ui.Page("登录已失效", "请重新登录后核对服务器状态。", Ui.Stack());
                    return;
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    connected = false;
                    Availability();
                    jobTitle.Text = "刷新失败，稍后自动重试：" + e.Message;
                }
                await Task.Delay(connected && (job.Flag("active") || restoring) ? 1000 : 4000, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private async Task PollAsync(CancellationToken ct)
    {
        // A late GET must not undo the state returned by a newer command.
        int mark = revision;
        using var poll = CancellationTokenSource.CreateLinkedTokenSource(ct);
        poll.CancelAfter(TimeSpan.FromSeconds(20));
        var state = await app.Api.GetAsync(Data + "export/status", poll.Token);
        ct.ThrowIfCancellationRequested();
        if (mark != revision) return;
        SetJob(state);
        var current = await app.Api.GetAsync(Operations, poll.Token);
        ct.ThrowIfCancellationRequested();
        if (mark != revision) return;
        SetOperations(current);
        connected = true;
        Availability();
    }

    private void SetJob(JsonNode state)
    {
        string phase = state.Str("phase"), op = state.Str("operation");
        bool active = state.Flag("active");
        if (job is JsonObject { Count: > 0 } && !active && (job.Flag("active") || job.Str("finishedAt") != state.Str("finishedAt")))
        {
            reload = true;
            if (op is "backup_import" or "backup_merge" or "instance_sync_receive" || op.StartsWith("remote_reset_"))
            {
                changed = true;
                InvalidatePreview();
            }
        }
        job = state;
        string label = op switch
        {
            "backup_export" => "服务器备份", "backup_scan" => "读取备份目录", "backup_merge" => "合并作品",
            "backup_import" => "覆盖恢复",
            "remote_reset_usage_code" => "清理使用码任务", "remote_reset_admin" => "清理管理员任务",
            "remote_reset_tasks" => "清空全部任务", "remote_reset_all" => "重置服务器",
            "instance_sync_send" => CardStyle.L("发送作品", "Send works"), "instance_sync_receive" => CardStyle.L("接收作品", "Receive works"), _ => "服务器维护"
        };
        string phaseText = phase switch
        {
            "preparing" => "准备中", "running" => "进行中", "completed" => "已完成",
            "cancelled" => "已停止", "failed" => "失败", _ => "等待中"
        };
        int percent = Math.Clamp(state.Num("progressPercent"), 0, 100);
        var progressText = op is "instance_sync_send" or "instance_sync_receive" ? SyncPage.ProgressText(state) : $"{percent}%";
        jobTitle.Text = phase is "idle" or "" ? "暂无维护任务"
            : $"{label} · {(state.Flag("stopping") ? "正在停止" : phaseText)}" + (active ? "   " + progressText : "");
        progress.Visibility = Visible(active);
        progress.Value = percent;
        string info = state.Str("error");
        if (info == "") info = state.Str("message");
        if (active && phase == "preparing")
            info += $"\n执行中 {state.Num("waitingRunningTasks")} · 排队 {state.Num("waitingPendingTasks")}";
        else if (Count(state, "totalFiles") > 0)
            info += $"\n已处理 {Count(state, "processedFiles"):N0} / {Count(state, "totalFiles"):N0} 项    {Size(Count(state, "processedBytes"))} / {Size(Count(state, "totalBytes"))}";
        info += "\n" + state.Str("filePath");
        Show(detail, info.Trim());
        stop.Visibility = Visible(active && state.Flag("canStop") && !state.Flag("stopping")
            && op is ("backup_export" or "backup_import" or "backup_merge") && state.Str("jobId") != "");
        Availability();
    }

    private async Task StopAsync()
    {
        if (lifetime == null) return;
        var ct = lifetime.Token;
        string jobId = job.Str("jobId");
        if (!job.Flag("canStop") || jobId.Length == 0 || !await app.ConfirmAsync("停止当前任务？",
            "服务器将中断本次备份或导入并清理临时文件。进入最终切换阶段后将无法停止。", "停止任务")) return;
        if (ct.IsCancellationRequested || job.Str("jobId") != jobId) return;
        await app.Api.PostAsync(Data + "stop", new { jobId }, ct);
        stop.Visibility = Visibility.Collapsed;
        app.Notify("已请求停止，请等待服务器清理。");
        await PollAsync(ct);
    }
}
