namespace Pictelier;

internal sealed partial class SyncPage
{
    private Border activity = null!;
    private ContentControl stopActions = null!;
    private readonly TextBlock activityTitle = Ui.Text("", 15, true), activityMessage = Ui.Text(""), activityDetails = Hint("");
    private readonly TextBlock syncNumber = Hint(""), emergencyHint = Hint("仅在同步卡住时使用强行中止。");
    private readonly ProgressBar progress = new() { Minimum = 0, Maximum = 100 };
    private FrameworkElement receiveActions = null!, sendActions = null!;
    private Button saveProgress = null!;
    private bool stopping;
    private string mergedId = "", stopRequestedFor = "";

    private void BuildActivity()
    {
        syncNumber.IsTextSelectionEnabled = true;
        saveProgress = Command("增量保存并停止", token => StopAsync("save", token), true);
        var discard = Command("丢弃本次下载", token => StopAsync("discard", token));
        var abort = Command("强行中止并清除本次下载", token => StopAsync("force", token));
        abort.HorizontalAlignment = HorizontalAlignment.Stretch;
        receiveActions = Ui.Stack(Columns(340, discard, saveProgress), abort, emergencyHint);
        sendActions = Columns(370,
            Command("强行中止发送", token => StopAsync("force", token)),
            Command("撤销授权并中断发送", token => StopAsync("revoke", token)));
        stopActions = Gate(Ui.Stack(receiveActions, sendActions));
        activity = Ui.Card(Ui.Stack(activityTitle, activityMessage, progress, activityDetails, syncNumber, stopActions, livePause));
    }

    private void RefreshMerged(string syncId)
    {
        if (mergedId == syncId && syncId.Length != 0) return;
        mergedId = syncId;
        app.RefreshGallery();
    }

    private void SetActivity(JsonObject status)
    {
        bool wasReceiving = Receiving, wasActive = Active;
        string priorId = maintenance.Str("syncId");
        maintenance = status;
        PaintActivity();
        // A scheduled delta can start and finish between two idle polls.
        bool completed = !Active && status.Str("operation") == "instance_sync_receive" &&
            status.Str("phase") == "completed" && (wasReceiving || priorId != status.Str("syncId"));
        if (wasActive != Active || completed)
        {
            statusFeed.Next = Environment.TickCount64 + 1000;
            slotFeed.Refresh();
            grantFeed.Refresh();
            mailFeed.Refresh();
            if (!Active && !starting) _ = app.Run(app.RefreshAuthAsync);
        }
        if (completed) RefreshMerged(status.Str("syncId"));
    }

    private bool CanStop => (Receiving || Sending) && maintenance.Flag("canStop") &&
        !maintenance.Flag("saving") && !maintenance.Flag("stopping") && maintenance.Str("jobId").Length != 0 &&
        maintenance.Str("syncId").Length != 0 && stopRequestedFor != maintenance.Str("syncId");

    private static string Trigger(JsonObject info) => Localize.T(info.Str("trigger") switch {
        "manual" => "手动同步", "manual-wait" => "手动等待", "reserved" => "自动预约", _ => "定时同步" });

    private static string SlotLabel(int index, bool remote) => (remote ? CardStyle.L("对方接收槽位 ", "Remote receiving slot ")
        : CardStyle.L("本机接收槽位 ", "Local receiving slot ")) + index;

    internal static string ProgressText(JsonNode state)
    {
        var info = state.Obj("sync");
        int percent = Math.Clamp(state.Num("progressPercent"), 0, 100);
        if (percent == 0 && (info.Num("files") > 0 || Long(info, "bytes") > 0)) return "<1%";
        return info["plan"] == null && percent == 0 ? "…" : $"{percent}%";
    }

    private void PaintActivity()
    {
        UpdateEnabled();
        bool sync = Receiving || Sending;
        bool last = !Active && !starting && maintenance.Str("operation") is "instance_sync_send" or "instance_sync_receive";
        activity.Visibility = Show(Active || starting || last);
        livePause.Visibility = Show(Sending);
        progress.Visibility = Show(Active || starting);
        progress.IsIndeterminate = !Active && starting;
        stopActions.Visibility = Show(CanStop);
        receiveActions.Visibility = Show(Receiving);
        sendActions.Visibility = Show(Sending);
        syncNumber.Visibility = Show((sync || last) && maintenance.Str("syncId").Length > 0);
        var info = maintenance.Obj("sync");
        bool outbound = maintenance.Str("operation") == "instance_sync_send";
        var peer = MaskPeer(info.Str("peer"));
        var label = info.Num("slot") > 0 ? SlotLabel(info.Num("slot"), outbound) + " · " + Trigger(info) + " · " +
            (outbound ? CardStyle.L("接收端指纹 ", "Receiver fingerprint ") : CardStyle.L("发送端指纹 ", "Sender fingerprint ")) + peer + "\n" : "";
        syncNumber.Text = label + "Pictelier-Sync/2  ·  " + maintenance.Str("syncId");
        activityDetails.Visibility = Show(Active || (last && info.Num("slot") > 0));
        if (!Active)
        {
            activityTitle.Text = starting ? "正在联系来源实例…" : "最近一次同步";
            activityMessage.Text = starting ? Localize.T("正在核对授权和来源端任务。") : maintenance.Str("message");
            activityDetails.Text = $"{Localize.T(info.Str("stage"))}  ·  {info.Num("files")} / {maintenance.Num("totalFiles")}  ·  " +
                $"{SizeText(Long(info, "bytes"))} / {SizeText(Long(maintenance, "totalBytes"))}  ·  {Localize.T("重试")} {info.Num("retries")}";
            return;
        }
        int percent = Math.Clamp(maintenance.Num("progressPercent"), 0, 100);
        bool tiny = sync && percent == 0 && (info.Num("files") > 0 || Long(info, "bytes") > 0);
        long total = Long(info.Obj("plan"), "neededBytes");
        progress.IsIndeterminate = sync && info["plan"] == null;
        progress.Value = tiny && total > 0 ? Math.Min(.999, 100.0 * Long(info, "bytes") / total) : percent;
        var direction = Receiving ? CardStyle.L("正在从发送端接收作品", "Receiving works from sender") :
            Sending ? CardStyle.L("正在向接收端发送作品", "Sending works to receiver") : Localize.T("正在维护");
        activityTitle.Text = direction + (sync && peer.Length > 8 ? " …" + peer[^8..] : "") + (sync && info.Num("slot") > 0 ? "  ·  " + Trigger(info) : "") +
            (progress.IsIndeterminate ? "" : "  ·  " + (sync ? ProgressText(maintenance) : $"{percent}%"));
        activityMessage.Text = maintenance.Str("message", "等待维护操作完成…");
        var lines = new List<string>();
        if (sync) {
            lines.Add(Localize.T(Scope(maintenance)) + " · " + Localize.T("后台同步中，切换页面不会停止。原有手动暂停状态将保留。"));
            lines.Add($"{Localize.T(info.Str("stage"))}  ·  {Localize.T("重试")} {info.Num("retries")}");
        }
        else lines.Add("维护期间暂时无法修改配对和启动同步。已预约的同步仍可撤销。");
        if (sync && info["plan"] is JsonObject plan)
        {
            lines.Add($"{Localize.T("需传输")}  {info.Num("files")}/{plan.Num("neededFiles")}  ·  {SizeText(Long(info,"bytes"))} / {SizeText(Long(plan,"neededBytes"))}");
            lines.Add($"{Localize.T("清单")} {plan.Num("allFiles")} · {Localize.T("复用")} {plan.Num("reusedFiles")} · {Localize.T("跳过")} {plan.Num("skippedFiles")}");
        }
        else if (!sync || maintenance.Str("phase") == "preparing") lines.Add(maintenance.Str("phase") == "preparing"
            ? $"正在执行 {maintenance.Num("waitingRunningTasks")} 个任务，排队 {maintenance.Num("waitingPendingTasks")} 个。"
            : $"已处理 {maintenance.Num("processedFiles")}/{maintenance.Num("totalFiles")} 个文件  ·  " +
              $"{SizeText(Long(maintenance, "processedBytes"))} / {SizeText(Long(maintenance, "totalBytes"))}");
        int ready = maintenance.Num("readyTasks");
        if (Receiving) lines.Add($"已校验 {ready} 件完整作品" + (ready == 0 ? "，有完整作品后才能增量保存。" : "。"));
        if (Sending) lines.Add(sourcePaused ? "新同步已暂停，当前传输不受影响。" : "暂停被同步只影响后续请求，不中断当前传输。");
        if (maintenance.Str("error") is { Length: > 0 } error) lines.Add(error);
        activityDetails.Text = string.Join("\n", lines);
        saveProgress.IsEnabled = ready > 0;
    }

    private static string SizeText(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return $"{value:0.##} {units[unit]}";
    }

    private async Task StopAsync(string mode, CancellationToken token)
    {
        if (!CanStop || stopping) return;
        string jobId = maintenance.Str("jobId"), syncId = maintenance.Str("syncId");
        if (mode == "save" && maintenance.Num("readyTasks") < 1) return;
        var (title, prompt, accept) = mode switch
        {
            "save" => ("增量保存并停止", "合并已经校验的完整作品。尚未收齐的作品留待下次同步。", "确认保存"),
            "discard" => ("丢弃本次下载", "停止同步并丢弃本次下载的全部内容，包括已校验但尚未入库的作品。以前保存的作品不受影响。", "确认丢弃"),
            "revoke" => ("撤销授权并中断发送", "撤销这台接收端的当前授权并中断发送？已入库的作品不受影响，下次需要重新配对。", "确认撤销"),
            _ when Receiving => ("强行中止并清除本次下载", "立即中断同步？已校验但尚未入库的作品也会清除。以前保存的作品不受影响。", "中止并清除"),
            _ => ("强行中止发送", "立即中断发送？接收端不会保存本批作品，来源文件不会被删除。", "中止发送")
        };
        if (!await app.ConfirmAsync(title, prompt, accept)) return;
        token.ThrowIfCancellationRequested();
        // The transfer may have committed (or a new one started) while asking.
        if (!CanStop || maintenance.Str("jobId") != jobId || maintenance.Str("syncId") != syncId)
        {
            app.Notify("同步已结束或进入提交阶段，未发送停止请求。");
            return;
        }
        stopping = true;
        UpdateEnabled();
        try
        {
            if (mode == "revoke") await app.Api.PostAsync(SyncApi + "revoke", new { jobId, syncId }, token);
            else await app.Api.PostAsync(SyncApi + "stop", new { jobId, syncId, mode }, token);
            token.ThrowIfCancellationRequested();
            stopRequestedFor = syncId;
            app.Notify(mode == "revoke" ? "已撤销授权，正在中断发送。" : "已提交停止请求，正在等待服务器确认。");
        }
        finally
        {
            stopping = false;
            if (!token.IsCancellationRequested)
            {
                PaintActivity();
                statusFeed.Refresh();
                grantFeed.Refresh();
                Tick();
            }
        }
    }
}
