namespace Pictelier;

internal sealed partial class BackupPage
{
    private const string Storage = "/api/admin/storage";
    private static readonly string[] Actions = ["orphans", "backups", "history", "thumbnails"];
    private static readonly string[] ActionNames = ["清理无关联文件", "清理旧备份", "按日期清理作品", "修复缩略图和视频封面"];
    private sealed record Plan(string Token, string Action, string Scope, int Count, long Bytes, DateTimeOffset Expires);
    private Plan? plan;
    private readonly StackPanel statsPanel = Ui.Stack(), previewPanel = Ui.Stack(), logs = Ui.Stack();
    private readonly ComboBox actionBox = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox ownerBox = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly CalendarDatePicker before = new() { MaxDate = DateTimeOffset.Now, PlaceholderText = "选择截止日期" };
    private readonly NumberBox days = new() { Minimum = 1, Maximum = 3650, Value = 30, SmallChange = 1,
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
    private readonly Button executePlan = new() { Content = "确认范围并继续", IsEnabled = false };
    private readonly TextBlock planStatus = Hint("");

    private void SetOperations(JsonNode current)
    {
        ops = current;
        bool paused = ops.Flag("paused"), ready = ops.Flag("ready");
        string status = ready ? "队列已清空，可以维护" : ops.Flag("busy") ? "维护或打包中" : paused ? "等待已有任务完成" : "正常接单";
        queue.Text = $"{status}   ·   上传 {ops.Num("uploading")}   排队 {ops.Num("queued")}   执行 {ops.Num("running")}   下载 {ops.Num("downloading")}"
            + (paused ? "\n已暂停接单，重启后仍有效。维护结束请手动恢复。" : "");
        string label = paused ? "恢复接单" : "暂停接单";
        pause.Content = label;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(pause, label);
        if (plan != null && DateTimeOffset.UtcNow >= plan.Expires)
        {
            InvalidatePreview();
            previewPanel.Children.Add(Hint("预览已过期，请重新预览范围。"));
        }
        planStatus.Text = ready ? "队列已清空。请核对范围后继续。" : "请先在页首暂停接单，并等待已有任务全部完成。";
        Availability();
    }

    private async Task TogglePauseAsync(CancellationToken ct)
    {
        bool paused = !ops.Flag("paused");
        if (!await app.ConfirmAsync(paused ? "暂停接收新任务？" : "恢复接收新任务？",
            paused ? "所有终端将暂停提交。已排队的任务会继续执行，图库不受影响。暂停状态会保留至手动恢复。"
                   : "恢复后各终端都可以继续提交任务。维护前需要重新暂停并等待队列清空。", paused ? "暂停接单" : "恢复接单")) return;
        var result = await app.Api.PutAsync(Operations, new { paused }, ct);
        ct.ThrowIfCancellationRequested();
        SetOperations(result);
        await app.RefreshAuthAsync();
        if (tab == 3) await LoadLogsAsync(ct);
    }

    private static ScrollViewer Bounded(UIElement content, double height = 220) => new()
    {
        Content = content, MaxHeight = height, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        HorizontalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };

    private FrameworkElement BuildStorage()
    {
        foreach (var label in ActionNames) actionBox.Items.Add(label);
        actionBox.SelectedIndex = 0;
        var byDate = Ui.Stack(Ui.Field("作品所有者", ownerBox), Ui.Field("早于此日期（本地时间零点）", before));
        var byAge = Ui.Field("保留最近天数（1 至 3650）", days);
        var explanation = Hint("");
        void OptionsChanged()
        {
            InvalidatePreview();
            byDate.Visibility = Visible(actionBox.SelectedIndex == 2);
            byAge.Visibility = Visible(actionBox.SelectedIndex is 0 or 1);
            explanation.Text = actionBox.SelectedIndex switch
            {
                0 => "清理早于指定天数、已不关联任务的媒体文件。",
                1 => "保留最近一份完整备份，跳过导入目录和用户导出文件。",
                2 => "排除收藏、归档、部分成功、中断及含作品的失败任务。",
                _ => "根据原始作品修复缺失或损坏的预览，不重新生成原图和视频。"
            };
        }
        actionBox.SelectionChanged += (_, _) => OptionsChanged();
        ownerBox.SelectionChanged += (_, _) => InvalidatePreview();
        before.DateChanged += (_, _) => InvalidatePreview();
        days.ValueChanged += (_, _) => InvalidatePreview();
        executePlan.Click += (_, _) => _ = app.Run(() => ExecuteAsync(ConfirmPlanAsync));
        OptionsChanged();
        return Ui.Stack(Ui.Card(Ui.Stack(Ui.Text("存储空间", 20, true), statsPanel)),
            Ui.Card(Ui.Stack(Ui.Text("存储管理", 20, true), Ui.Field("操作", actionBox), explanation, byDate, byAge,
                Hint("可先预览再暂停接单。每批最多 200 项，预览有效期 5 分钟，执行前需核验管理员密码。"),
                Cmd("预览范围", PreviewAsync, true), previewPanel)));
    }

    private async Task LoadStorageAsync(CancellationToken ct)
    {
        var stats = await app.Api.GetAsync(Storage, ct);
        ct.ThrowIfCancellationRequested();
        long free = Count(stats, "free"), capacity = Count(stats, "capacity");
        statsPanel.Children.Clear();
        statsPanel.Children.Add(Ui.Text($"可用 {Size(free)} / {Size(capacity)}    ·    备份 {Size(Count(stats, "backups"))}", 14, true));
        statsPanel.Children.Add(new ProgressBar { Value = capacity == 0 ? 0 : Math.Clamp(100 - 100d * free / capacity, 0, 100) });
        var media = stats.Arr("media").OfType<JsonObject>().ToArray();
        (string kind, string label)[] kinds = [("input", "参考图"), ("video_input", "视频参考图"), ("mask", "遮罩和标注"),
            ("output", "生成图片"), ("video_output", "生成视频"), ("thumb", "缩略图")];
        foreach (var (kind, label) in kinds)
        {
            var item = media.FirstOrDefault(x => x.Str("kind") == kind);
            statsPanel.Children.Add(Hint($"{label}    {Count(item, "count"):N0} 项    ·    {Size(Count(item, "bytes"))}"));
        }
        var previous = (ownerBox.SelectedItem as ComboBoxItem)?.Tag as string;
        ownerBox.Items.Clear();
        ownerBox.Items.Add(new ComboBoxItem { Content = "管理员", Tag = "admin" });
        var owners = Ui.Stack();
        int selected = 0;
        foreach (var item in stats.Arr("owners").OfType<JsonObject>())
        {
            string id = item.Str("id");
            if (string.IsNullOrWhiteSpace(id)) continue;
            string label = $"{item.Str("name")} · {id[..Math.Min(8, id.Length)]}";
            if (id == previous) selected = ownerBox.Items.Count;
            ownerBox.Items.Add(new ComboBoxItem { Content = label, Tag = id });
            owners.Children.Add(Hint($"{label}    {item.Num("tasks"):N0} 个任务    ·    {Size(Count(item, "bytes"))}"));
        }
        ownerBox.SelectedIndex = selected;
        if (owners.Children.Count != 0)
            statsPanel.Children.Add(new Expander { Header = "按使用码查看用量（硬链接可能重复计入）", Content = Bounded(owners),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch });
    }

    private void InvalidatePreview()
    {
        plan = null;
        executePlan.IsEnabled = false;
        previewPanel.Children.Clear();
    }

    private async Task PreviewAsync(CancellationToken ct)
    {
        InvalidatePreview();
        int index = actionBox.SelectedIndex;
        if (index < 0) return;
        string action = Actions[index], scope = ActionNames[index];
        object body;
        if (action == "history")
        {
            if (ownerBox.SelectedItem is not ComboBoxItem item || item.Tag is not string owner || before.Date is not DateTimeOffset date
                || date.Date > DateTime.Today) throw new InvalidOperationException("请选择所有者和截止日期。");
            scope += $" · {item.Content} · 早于 {date:yyyy-MM-dd}";
            body = new { action, owner, before = date.Date.ToUniversalTime().ToString("O") };
        }
        else if (action == "thumbnails") body = new { action };
        else
        {
            double n = days.Value;
            if (!double.IsFinite(n) || n != Math.Truncate(n) || n < 1 || n > 3650) throw new InvalidOperationException("天数必须是 1 到 3650 之间的整数。");
            body = new { action, days = (int)n };
            scope += $" · {n:0} 天以前";
        }
        var result = await app.Api.PostAsync(Storage + "/preview", body, ct);
        ct.ThrowIfCancellationRequested();
        var names = result.Arr("names");
        if (names.Count == 0) { previewPanel.Children.Add(Hint("没有符合条件的项目。")); return; }
        if (result.Str("token") == "") throw new InvalidDataException("未获得有效预览，请重试。");
        long bytes = Count(result, "bytes");
        plan = new Plan(result.Str("token"), action, scope, names.Count, bytes, DateTimeOffset.UtcNow.AddMinutes(5));
        var list = Hint(string.Join("\n", names.Select(n => n?.ToString())));
        list.IsTextSelectionEnabled = true;
        previewPanel.Children.Add(Ui.Text($"{scope}\n本批 {names.Count} 项 · 预计释放 {Size(bytes)}", 14, true));
        previewPanel.Children.Add(Bounded(list));
        previewPanel.Children.Add(planStatus);
        previewPanel.Children.Add(executePlan);
    }

    private async Task ConfirmPlanAsync(CancellationToken ct)
    {
        var current = plan;
        if (current == null || !ops.Flag("ready")) throw new InvalidOperationException("请重新预览，暂停接单并等待队列清空。");
        bool repair = current.Action == "thumbnails";
        string detailText = repair ? $"修复预览中的 {current.Count} 个项目，不会重新生成原图或视频。"
            : $"将永久删除预览中的 {current.Count} 项，预计释放 {Size(current.Bytes)}。此操作无法撤销。";
        if (!await VerifyAsync(repair ? "修复预览" : "确认清理存储", current.Scope + "\n\n" + detailText, repair ? "修复" : "确认清理", ct)) return;
        if (current != plan || !ops.Flag("ready") || DateTimeOffset.UtcNow >= current.Expires)
            throw new InvalidOperationException("预览或队列状态已变化，请重新检查。");
        InvalidatePreview();
        var result = await app.Api.PostAsync(Storage + "/confirm", new { token = current.Token }, ct);
        ct.ThrowIfCancellationRequested();
        Result($"已处理 {result.Num("completed")} 项，跳过 {result.Num("skipped")} 项，释放 {Size(Count(result, "released"))}。维护结束后请恢复接单。");
        candidates.Children.Clear();
        app.RefreshGallery();
        await RefreshAsync(ct);
    }

    private FrameworkElement BuildLogs() => Ui.Card(Ui.Stack(Ui.Text("数据管理日志", 20, true), Hint("最近 20 条服务器操作记录，按本地时间显示。"), logs));

    private async Task LoadLogsAsync(CancellationToken ct)
    {
        var result = await app.Api.GetAsync(Data + "management-logs", ct);
        ct.ThrowIfCancellationRequested();
        logs.Children.Clear();
        foreach (var item in result.Arr("items").OfType<JsonObject>())
        {
            string state = item.Str("status") switch { "completed" => "已完成", "cancelled" => "已停止", "failed" => "失败", _ => "记录" };
            string title = item.Str("title");
            for (int i = 0; i < Actions.Length; i++) title = title.Replace(Actions[i], ActionNames[i]);
            var notes = Hint(item.Str("detail"));
            notes.IsTextSelectionEnabled = true;
            logs.Children.Add(Ui.Card(Ui.Stack(Ui.Text(title, 14, true), Hint($"{state}   ·   {LocalTime(item.Str("createdAt"))}"), notes)));
        }
        if (logs.Children.Count == 0) logs.Children.Add(Hint("暂无管理操作记录。"));
    }
}
