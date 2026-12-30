using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Pictelier;

internal sealed partial class SyncPage
{
    private JsonArray? slots;
    private int slot = 1;
    private bool filling, edited, pairing, byDays, slotWriting, starting, cancelling;
    private string planRevision = "";
    private long cooldownUntil;
    private const string CooldownError = "手动同步后请至少间隔 15 分钟再同步";
    private const string ChannelError = "主页验证已通过，但无法访问同步服务。已关闭此槽位的定时同步，请检查来源端同步路径和反向代理。";
    private const string ChannelRecovery = "配对已保留。修复后请手动同步，再按需开启定时同步。";
    private static string ChannelWarning => Localize.T(ChannelError) + " " + Localize.T(ChannelRecovery);
    private enum SlotEdit { Pair, Schedule, Clear }
    private JsonObject? Saved => slots?.OfType<JsonObject>().FirstOrDefault(item => item.Num("slot") == slot);
    private static bool Paired(JsonObject? entry) => entry.Flag("paired") && !entry.Flag("paused");
    // Editing a local timer does not change the source or invalidate its grant.
    private bool Reuse => !pairing && pairCode.Password.Length == 0 && Paired(Saved) && address.Text.Trim() == Saved.Str("address");
    private static bool SamePlan(JsonObject? entry, bool enabled, JsonObject? interval) =>
        entry.Flag("enabled") == enabled && (!enabled || JsonNode.DeepEquals(entry?["interval"], interval));
    private ToggleButton[] slotButtons = [], units = [];
    private readonly TextBox address = new()
    {
        MaxLength = 2048, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false,
        PlaceholderText = "https://example.com/web/"
    };
    private const string CheckHint = "无需配对码，不保存地址。";
    private readonly TextBlock connectionInfo = Hint(CheckHint);
    private CancellationTokenSource? connectionCheck;
    private readonly PasswordBox pairCode = new() { MaxLength = 16, PlaceholderText = "16 位，区分大小写" };
    private readonly ToggleSwitch schedule = new() { OnContent = "", OffContent = "", MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly TextBlock sourceWindow = Ui.Text("", 22, true), sourceZone = Hint(""), sourceRules = Hint(""),
        effectivePlan = Ui.Text("", 15, true), nextPlan = Hint(""), draftPlan = Ui.Text("", 14, true);
    private FrameworkElement sourceHoursCard = null!, planActions = null!;
    private Button refreshHours = null!, discardPlan = null!;
    private readonly TextBox hours = new() { MaxLength = 4 }, minutes = new() { MaxLength = 2 }, days = new() { MaxLength = 3 };
    private readonly StackPanel intervalFields = Ui.Stack(), reservationRows = Ui.Stack();
    private readonly TextBlock slotInfo = Hint(""), scope = Hint(""), history = Hint(""), slotWarning = Hint(""), intervalHint = Hint("");
    private readonly TextBlock planNotice = Hint(""), cooldownNotice = Hint("");
    private FrameworkElement hourly = null!, daily = null!, codeField = null!, slotForm = null!, pairedControls = null!;
    private ContentControl reservations = null!, savePlanHost = null!, startHost = null!;
    private Button pair = null!, start = null!, restore = null!, clear = null!;
    private readonly TextBlock receiverTitle = Ui.Text("正在读取接收槽位…", 15, true);

    private void BuildReceiver()
    {
        reservations = Gate(reservationRows);
        reservations.Visibility = Visibility.Collapsed;
        slotButtons = Choices(["槽位 1", "槽位 2", "槽位 3"], index =>
        {
            if (index + 1 != slot) SelectSlot(index + 1);
            else Mark(slotButtons, index);
        });
        units = Choices([CardStyle.L("按小时和分钟", "Hours and minutes"), CardStyle.L("按天数", "Days")], index =>
        {
            if (byDays != (index == 1)) { byDays = index == 1; Editing(); }
            Mark(units, index);
        });
        hourly = Columns(260, Ui.Field("间隔小时数", hours), Ui.Field("分钟（0–59）", minutes));
        daily = Ui.Field("间隔天数（1–365）", days);
        intervalFields.Children.Add(Columns(0, units));
        intervalFields.Children.Add(hourly);
        intervalFields.Children.Add(daily);
        intervalFields.Children.Add(intervalHint);
        codeField = Ui.Field("一次性配对码", pairCode,
            "在被同步端的「发码与授权」生成配对码，30 秒内完成配对。");
        pair = Command("配对", token =>
        {
            if (!Reuse) return SaveSlotAsync(SlotEdit.Pair, token);
            pairing = true;
            Editing();
            pairCode.Focus(FocusState.Programmatic);
            return Task.CompletedTask;
        });
        start = Command("手动同步", StartSlotAsync, true);
        var savePlan = Command("保存定时计划", token => SaveSlotAsync(SlotEdit.Schedule, token), true);
        savePlan.HorizontalAlignment = start.HorizontalAlignment = pair.HorizontalAlignment = HorizontalAlignment.Stretch;
        startHost = Gate(start);
        savePlanHost = Gate(savePlan);
        refreshHours = Command(CardStyle.L("刷新时段", "Refresh hours"), RefreshHoursAsync);
        discardPlan = Ui.Button(CardStyle.L("取消修改", "Discard changes"), () => SelectSlot(slot));
        planActions = Columns(300, discardPlan, savePlanHost);
        var timerLabel = CardStyle.L("本机定时同步", "Schedule on this receiver");
        AutomationProperties.SetName(schedule, timerLabel);
        sourceHoursCard = Ui.Card(Ui.Stack(
            Columns(380, Ui.Text(CardStyle.L("发送端允许的定时同步时段", "Scheduled hours set by sender"), 14, true), refreshHours),
            sourceWindow, sourceZone, sourceRules, effectivePlan, nextPlan));
        pairedControls = Ui.Stack(
            Ui.Card(Ui.Stack(Columns(0, Ui.Text(timerLabel, 15, true), schedule), draftPlan, intervalFields,
                planNotice, planActions, history)),
            Ui.Card(Ui.Stack(startHost, cooldownNotice, new Expander {
                Header = CardStyle.L("同步与等待规则", "Sync and waiting rules"), HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = Ui.Stack(Hint("手动同步不受定时时段限制，不会保存计划或取消定时预约。来源端忙时最多等待 30 分钟。"),
                    Hint("手动同步成功、增量保存成功或提交待确认后冷却 15 分钟。失败、中止或丢弃不新增冷却。"),
                    Hint("来源端有任务时先等待。满 30 分钟、到下一周期或时段结束时跳过本次，以最早者为准。"),
                    Hint("每日按 UTC 固定，夏令时切换后本地时刻会变化。"),
                    Hint("使用独立同步路径时，请将双方升级至 0.3.66.30 或更高版本。")) })));
        restore = Ui.Button("恢复已保存配置", () => SelectSlot(slot));
        clear = Command("清空槽位", token => SaveSlotAsync(SlotEdit.Clear, token));
        var homepage = Ui.Field("被同步端主页地址", address,
            "保留主页路径（APP_BASE_PATH），不要添加来源 API 前缀、/api 或 /syncserver。");
        var check = Command("检查连接", CheckConnectionAsync);
        address.TextChanging += (_, _) => ResetConnectionCheck();
        slotForm = Ui.Stack(Columns(0, slotButtons), sourceHoursCard, pairedControls, homepage,
            Hint("配对成功后自动获取同步路径。每次手动或定时同步前，服务端会先验证授权再获取路径。仅更改同步前缀无需重新配对。"),
            Columns(480, check, connectionInfo), slotInfo,
            codeField, slotWarning, Ui.Text("来源端授权范围", 14, true), scope,
            pair, Columns(320, restore, clear));
        slotForm.Visibility = Visibility.Collapsed;
        receiver.Children.Add(Ui.Card(Ui.Stack(receiverTitle, slotForm)));
        foreach (var field in new[] { address, hours, minutes, days })
        {
            // TextChanging is synchronous, including during SelectSlot. Leave
            // visual changes to TextChanged, after the text edit has finished.
            field.TextChanging += (_, _) => { if (!filling) edited = true; };
            field.TextChanged += (_, _) => { if (!filling && edited) PaintSlot(); };
        }
        schedule.Toggled += (_, _) => Editing();
        pairCode.PasswordChanged += (_, _) => Editing();
    }

    private void Editing()
    {
        if (filling) return;
        edited = true;
        PaintSlot();
    }

    private void SelectSlot(int id)
    {
        ResetConnectionCheck();
        filling = true;
        slot = id;
        var saved = Saved;
        pairing = false;
        Mark(slotButtons, slot - 1);
        pairCode.Password = "";
        address.Text = saved.Str("address");
        LoadPlan(saved);
        edited = filling = false;
        PaintSlot();
    }

    private void LoadPlan(JsonObject? saved)
    {
        planRevision = saved.Str("planRevision");
        var interval = saved.Obj("interval");
        int total = interval.Num("minutes", 60);
        schedule.IsOn = saved.Flag("enabled");
        byDays = interval.Str("unit") == "days";
        Mark(units, byDays ? 1 : 0);
        hours.Text = (total / 60).ToString(CultureInfo.InvariantCulture);
        minutes.Text = (total % 60).ToString(CultureInfo.InvariantCulture);
        days.Text = interval.Num("days", 1).ToString(CultureInfo.InvariantCulture);
    }

    private void SetSlots(JsonArray next, bool reset = false)
    {
        if (!reset && JsonNode.DeepEquals(slots, next)) return;
        bool first = slots == null;
        var previous = Saved;
        slots = next;
        var saved = Saved;
        slotForm.Visibility = Visibility.Visible;
        for (int i = 0; i < slotButtons.Length; i++)
        {
            var entry = next.OfType<JsonObject>().FirstOrDefault(x => x.Num("slot") == i + 1);
            bool timed = entry.Flag("enabled") && Paired(entry);
            bool failed = entry?["latest"].Str("status") == "failed";
            slotButtons[i].Content = Localize.T($"槽位 {i + 1}") + (timed ? " •" : "") + (failed ? " · " + Localize.T("失败") : "");
            if (failed) slotButtons[i].Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.IndianRed);
            else slotButtons[i].ClearValue(Control.ForegroundProperty);
            ToolTipService.SetToolTip(slotButtons[i], Localize.T(timed ? "定时同步已启用" : Paired(entry) ? "已配对" : "尚未配对"));
        }
        // Only a new automatic shutdown supersedes a draft. Do not erase an
        // address or code being entered, or reset fresh edits on every poll.
        bool shutdown = !saved.Flag("automatic", true) && previous.Flag("automatic", true) ||
            saved.Flag("channelUnavailable") && (!previous.Flag("channelUnavailable") || previous.Str("planRevision") != saved.Str("planRevision"));
        if (first || reset || (!edited && (planRevision != saved.Str("planRevision") || previous.Str("address") != saved.Str("address") ||
            previous.Flag("enabled") != saved.Flag("enabled") || !JsonNode.DeepEquals(previous?["interval"], saved?["interval"]))))
            SelectSlot(slot);
        else
        {
            if (shutdown)
            {
                filling = true;
                LoadPlan(saved);
                filling = false;
            }
            PaintSlot();
        }
        PaintReservations();
        slotFeed.Next = Environment.TickCount64 + SlotRefreshDelay();
        UpdateEnabled();
    }

    private void PaintSlot()
    {
        var saved = Saved;
        bool reuse = Reuse;
        var error = Interval(out var interval);
        bool changed = error != null || !SamePlan(saved, schedule.IsOn, interval);
        bool stale = reuse && (planRevision.Length == 0 || planRevision != saved.Str("planRevision"));
        edited = pairing || pairCode.Password.Length != 0 || address.Text.Trim() != saved.Str("address") || changed || stale;
        receiverTitle.Text = Localize.T($"槽位 {slot}") + "  ·  " + Localize.T(Paired(saved) ? "已配对" : "尚未配对");
        var lines = new List<string>();
        if (saved != null && saved.Str("fingerprint").Length > 0)
            lines.Add(Localize.T(reuse ? "来源指纹  " : "原来源指纹  ") + Fingerprint(saved));
        if (saved.Str("sourceVersion") is { Length: > 0 } version) lines.Add(Localize.T("来源端版本：") + version);
        schedule.IsEnabled = !reuse || saved.Flag("automatic", true);
        if (saved?["latest"] is JsonObject latest)
        {
            lines.Add(LocalStamp(Long(latest, "at"), true) + " · " + Trigger(latest) + " · " + Localize.T(latest.Str("message")));
            lines.Add("Pictelier-Sync/2 · " + latest.Str("id"));
        }
        slotInfo.Text = string.Join("\n", lines);
        slotInfo.Visibility = Show(lines.Count > 0);
        codeField.Visibility = Show(!reuse);
        bool channelDown = Paired(saved) && saved.Flag("channelUnavailable");
        slotWarning.Visibility = Show(channelDown || (saved != null && !reuse));
        slotWarning.Text = channelDown ? ChannelWarning : Localize.T(saved.Flag("paused") ? "授权已失效或指纹不匹配，已暂停同步。核对来源后请重新配对。"
            : Paired(saved) ? "重新配对成功前，原来源及其定时计划仍然生效。"
            : "此槽位尚未配对，定时同步已暂停。");
        scope.Text = reuse && saved != null ? Localize.T(Scope(saved)) + (saved.Flag("includeUsers")
            ? Localize.T("。保留作品原归属。只导入有作品的使用码，默认停用且未授权节点。") : "")
            : Localize.T("由来源端签发的配对码决定，可能包含使用码及用户作品。");
        sourceHoursCard.Visibility = pairedControls.Visibility = Show(reuse);
        sourceWindow.Text = reuse && saved != null ? WindowText(saved) : "";
        sourceZone.Text = Zone;
        sourceRules.Text = !schedule.IsEnabled ? CardStyle.L("发送端已关闭自动同步，以上时段暂不生效。", "The sender allows manual sync only. These hours are inactive.")
            : CardStyle.L("仅限制定时同步的开始时间，不含结束时刻。手动同步不受此限制。", "Only scheduled starts are restricted. End time excluded. Manual sync is unaffected.");
        bool timed = reuse && schedule.IsEnabled && saved.Flag("enabled");
        effectivePlan.Text = CardStyle.L("本机当前生效：", "Active on this receiver: ") + Cadence(timed ? saved?["interval"] : null);
        nextPlan.Visibility = Show(timed && Long(saved, "nextAt") > 0);
        nextPlan.Text = Localize.T("下次计划：") + LocalStamp(Long(saved, "nextAt"));
        draftPlan.Visibility = Show(changed && reuse);
        draftPlan.Text = CardStyle.L("待保存：", "Unsaved: ") + (error != null ? CardStyle.L("请检查间隔", "Check the interval") :
            schedule.IsOn ? Cadence(interval) : CardStyle.L("关闭定时同步", "Turn off scheduled sync"));
        planActions.Visibility = Show(reuse && (changed || stale));
        discardPlan.Content = stale ? Localize.T("恢复已保存配置") : CardStyle.L("取消修改", "Discard changes");
        intervalFields.Visibility = Show(schedule.IsEnabled && schedule.IsOn);
        daily.Visibility = Show(byDays);
        hourly.Visibility = Show(!byDays);
        intervalHint.Text = Localize.T(error ?? "最短间隔 15 分钟。");
        bool waiting = saved?["reservation"].Flag("manual") == true;
        PaintManualStart();
        planNotice.Text = Localize.T(stale ? "已保存的计划有变化。请先恢复已保存配置，再重新编辑。"
            : changed && !waiting && saved?["reservation"] != null ? "保存新计划将取消原定时预约。" : "");
        planNotice.Visibility = Show(planNotice.Text.Length > 0);
        savePlanHost.IsEnabled = reuse && schedule.IsEnabled && !stale && changed && error == null;
        lines.Clear();
        if (Long(saved, "lastAt") > 0)
        {
            string result = saved.Str("result") switch
            {
                "running" => "执行中", "completed" => "已完成", "partial" => "已增量保存并停止",
                "unconfirmed" => "待核对", "discarded" => "已丢弃本次下载", "skipped" => "等待已截止，已跳过本次同步",
                _ => "未完成"
            };
            lines.Add(Localize.T("上次定时或预约同步：") + LocalStamp(Long(saved, "lastAt")) + "  ·  " + Localize.T(result));
        }
        history.Text = string.Join("\n", lines);
        history.Visibility = Show(lines.Count > 0);
        var label = Localize.T(reuse ? "重新配对" : "配对");
        pair.Content = label;
        AutomationProperties.SetName(pair, label);
        restore.Visibility = Show(saved != null && !reuse);
        clear.Visibility = Show(saved != null);
    }

    private static long CooldownUntil(JsonObject? entry)
    {
        long until = Long(entry, "cooldownUntil");
        return until > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() ? until : 0;
    }

    private void PaintManualStart()
    {
        var saved = Saved;
        cooldownUntil = CooldownUntil(saved);
        startHost.IsEnabled = Reuse && saved?["reservation"].Flag("manual") != true && cooldownUntil == 0;
        cooldownNotice.Visibility = Show(cooldownUntil > 0);
        cooldownNotice.Text = cooldownUntil == 0 ? "" : Localize.T("下次可手动同步：") + LocalStamp(cooldownUntil, seconds: true);
    }

    private string? Interval(out JsonObject? interval)
    {
        static bool Parse(TextBox field, out int value) => int.TryParse(field.Text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        interval = null;
        if (!schedule.IsOn) return null;
        if (byDays)
        {
            if (!Parse(days, out int d) || d is < 1 or > 365) return "请输入 1 至 365 之间的整数天数。";
            interval = new JsonObject { ["unit"] = "days", ["days"] = d };
        }
        else
        {
            if (!Parse(hours, out int h) || !Parse(minutes, out int m) || m > 59 || h > 8760 || h * 60 + m is < 15 or > 525600)
                return "间隔须为 15 分钟至 8760 小时，分钟请填 0–59。";
            interval = new JsonObject { ["unit"] = "hours", ["minutes"] = h * 60 + m };
        }
        return null;
    }

    // Use a strict allowlist for /start: never send edits, codes, revisions or source rules.
    private static JsonObject SavedConfig(JsonObject saved)
    {
        var config = new JsonObject { ["slot"] = saved.Num("slot"), ["address"] = saved.Str("address"), ["enabled"] = saved.Flag("enabled") };
        if (saved.Flag("enabled") && saved["interval"] is JsonObject interval) config["interval"] = interval.DeepClone();
        return config;
    }

    private string SourceAddress()
    {
        string value = address.Text.Trim();
        if (value.Length == 0 || Regex.IsMatch(value, @"[\s\\?#@]") || !Uri.TryCreate(value.Contains("://") ? value : "https://" + value,
            UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") || uri.UserInfo.Length > 0 ||
            !Regex.IsMatch(uri.AbsolutePath, @"\A/[A-Za-z0-9_./~-]*\z"))
            throw new InvalidOperationException("请输入不含凭据和查询参数的有效主页地址。");
        return value;
    }

    private void ResetConnectionCheck()
    {
        connectionCheck?.Cancel();
        connectionInfo.Text = Localize.T(CheckHint);
    }

    private async Task CheckConnectionAsync(CancellationToken token)
    {
        using var check = CancellationTokenSource.CreateLinkedTokenSource(token);
        connectionCheck = check;
        connectionInfo.Text = Localize.T("正在检查连接…");
        try
        {
            var status = await app.Api.PostAsync(SyncApi + "check", new { address = SourceAddress() }, check.Token);
            if (check.IsCancellationRequested) return;
            if (status["sourceEnabled"] is not JsonValue flag || !flag.TryGetValue<bool>(out var enabled))
                throw new InvalidOperationException("本机服务返回的数据格式不正确。");
            connectionInfo.Text = Localize.T(enabled ? "已连接，被同步端已开启同步。" : "已连接，被同步端已关闭同步。");
        }
        catch (Exception ex)
        {
            if (!check.IsCancellationRequested)
                connectionInfo.Text = Localize.T("连接失败：") + Localize.T(ex is OperationCanceledException ? "读取超时" : ex.Message);
        }
        finally { connectionCheck = null; }
    }

    private JsonObject PairConfig(JsonObject? saved)
    {
        string value = SourceAddress();
        if (!Regex.IsMatch(pairCode.Password.Trim(), @"\A(?!.*[0oO1iIlLq9g47])[a-zA-Z0-9]{16}\z"))
            throw new InvalidOperationException("请填写来源端生成的 16 位配对码，注意区分大小写。");
        return saved != null && Paired(saved) && value == saved.Str("address") ? SavedConfig(saved)
            : new JsonObject { ["slot"] = slot, ["address"] = value, ["enabled"] = false };
    }

    private async Task RefreshHoursAsync(CancellationToken token)
    {
        if (slotWriting || Active || cancelling || !Reuse || Saved is not JsonObject current) return;
        slotWriting = true;
        slotFeed.Refresh();
        UpdateEnabled();
        try
        {
            var data = await app.Api.PostAsync(SyncApi + "refresh-policy", SavedConfig(current), token);
            token.ThrowIfCancellationRequested();
            SetSlots(data.AsArray()); // Keep the draft's original revision, even if the sender changed its policy.
            app.Notify(CardStyle.L("已刷新发送端时段", "Sender hours refreshed"));
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            app.Notify(CardStyle.L("刷新失败，仍显示上次获取的时段。", "Refresh failed. Still showing the last known hours. ") + Localize.T(ex.Message), true);
        }
        finally
        {
            slotWriting = false;
            if (!token.IsCancellationRequested) { slotFeed.Refresh(); UpdateEnabled(); }
        }
    }

    private async Task SaveSlotAsync(SlotEdit edit, CancellationToken token)
    {
        if (slotWriting || Active || cancelling || slots == null) return;
        var previous = Saved;
        JsonObject request;
        if (edit == SlotEdit.Clear)
        {
            if (previous == null || !await app.ConfirmAsync(Localize.English ? $"Clear slot {slot}" : $"清空槽位 {slot}",
                "移除本机地址、授权、预约和定时计划，不删除作品。如需撤销对端授权，请在来源实例操作。", "确认清空")) return;
            request = new JsonObject { ["slot"] = slot, ["clear"] = true };
        }
        else if (edit == SlotEdit.Schedule)
        {
            if (!Reuse || previous == null) throw new InvalidOperationException("请先完成配对");
            if (planRevision.Length == 0 || planRevision != previous.Str("planRevision"))
                throw new InvalidOperationException("槽位或计划已变更，请刷新后重试");
            if (Interval(out var interval) is string error) throw new InvalidOperationException(error);
            if (SamePlan(previous, schedule.IsOn, interval)) return;
            request = new JsonObject { ["slot"] = slot, ["address"] = previous.Str("address"),
                ["enabled"] = schedule.IsOn, ["planRevision"] = planRevision };
            if (interval != null) request["interval"] = interval;
        }
        else
        {
            if (Reuse) return;
            request = PairConfig(previous);
        }
        token.ThrowIfCancellationRequested();
        if (Active || slotWriting || cancelling || !JsonNode.DeepEquals(previous, Saved))
        {
            app.Notify("同步状态或槽位配置已变化，请核对后重试。", true);
            return;
        }
        slotWriting = true;
        slotFeed.Refresh();
        UpdateEnabled();
        try
        {
            if (edit == SlotEdit.Pair)
            {
                request["code"] = pairCode.Password.Trim();
                pairing = true;
                pairCode.Password = "";
            }
            var response = await app.Api.PostAsync(SyncApi + "slots", request, token);
            token.ThrowIfCancellationRequested();
            SetSlots(response.AsArray(), true);
            if (edit == SlotEdit.Pair && Saved.Flag("channelUnavailable"))
            {
                app.Notify("配对已保存，但无法访问同步服务。定时同步已关闭。", true);
                return;
            }
            app.Notify(edit switch
            {
                SlotEdit.Clear => "槽位已清空。",
                SlotEdit.Schedule => "定时计划已保存。",
                _ => "已配对并保存槽位。"
            });
        }
        finally
        {
            request.Remove("code");
            slotWriting = false;
            if (!token.IsCancellationRequested) { UpdateEnabled(); RefreshAll(); }
        }
    }

    private async Task StartSlotAsync(CancellationToken token)
    {
        if (slotWriting || Active || cancelling) return;
        var previous = Saved;
        if (!Reuse || previous == null) throw new InvalidOperationException("请先完成配对");
        if (CooldownUntil(previous) > 0) throw new InvalidOperationException(CooldownError);
        if (previous["reservation"].Flag("manual")) return;
        var config = SavedConfig(previous);
        var sourceLine = Localize.English ? $"Sync from {config.Str("address")}: {scope.Text}"
            : $"从 {config.Str("address")} 同步：{scope.Text}";
        if (!await app.ConfirmAsync("手动同步", sourceLine + "\n" + Localize.T(
            "传输期间双方将暂停接单和派发，不覆盖本机作品。手动同步不会保存定时计划，也不受定时时段限制。"), "开始同步")) return;
        token.ThrowIfCancellationRequested();
        var current = Saved;
        if (CooldownUntil(current) > 0) throw new InvalidOperationException(CooldownError);
        if (Active || slotWriting || cancelling || !Reuse || current == null || current["reservation"].Flag("manual") ||
            current.Str("planRevision") != previous.Str("planRevision") || current.Flag("includeUsers") != previous.Flag("includeUsers") ||
            current.Str("fingerprint") != previous.Str("fingerprint") || !JsonNode.DeepEquals(config, SavedConfig(current)))
        {
            app.Notify("同步状态或槽位配置已变化，请核对后重试。", true);
            return;
        }
        slotWriting = starting = true;
        slotFeed.Refresh();
        statusFeed.Refresh();
        try
        {
            PaintActivity();
            Tick();
            // The page token cancels observation, never an accepted server job.
            var result = await app.Api.PostAsync(SyncApi + "start", config);
            token.ThrowIfCancellationRequested();
            if (result["reservation"] is JsonObject reservation)
            {
                app.Notify(ReservationTime(reservation));
                return;
            }
            bool confirmed = result.Flag("confirmed");
            if (result.Flag("discarded"))
                app.Notify(confirmed ? "已丢弃本次下载。" : "本次下载已丢弃，未收到发送端取消回执。");
            else
            {
                RefreshMerged(result.Str("syncId"));
                app.Notify(!confirmed ? "本机已合并，来源确认未收到，请核对双方记录。" : result.Flag("partial")
                    ? $"已增量保存 {result.Num("importedTasks")} 件作品，其余留待下次同步。"
                    : $"合并完成：新增 {result.Num("importedTasks")} 条任务、{result.Num("importedImages")} 个媒体，跳过 {result.Num("skippedTasks")} 条任务。");
            }
        }
        catch (ApiError ex) when (ex.Message == ChannelError)
        {
            if (token.IsCancellationRequested) return;
            filling = true;
            schedule.IsOn = false;
            filling = false;
            app.Notify(ChannelError, true);
        }
        catch (ApiError ex) when (ex.Status == 409 && ex.Message.Contains("跨实例同步已停止"))
        {
            if (!token.IsCancellationRequested) app.Notify("跨实例同步已停止。");
        }
        finally
        {
            starting = slotWriting = false;
            if (!token.IsCancellationRequested)
            {
                PaintActivity();
                RefreshAll();
                await app.Run(app.RefreshAuthAsync);
            }
        }
    }

    private int SlotRefreshDelay()
    {
        if (slots == null) return 15000;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        long delay = 15000;
        foreach (var item in slots.OfType<JsonObject>())
        {
            long next = item["reservation"] is JsonObject order ? Long(order, "at") : Long(item, "nextAt");
            if (next > 0) delay = Math.Min(delay, next - now + 1000);
        }
        return (int)Math.Max(5000, delay);
    }

    private static string ReservationTime(JsonObject order) => Long(order, "busyUntil") > 0
        ? Localize.T("来源端有任务，最晚等到 ") + LocalStamp(Long(order, "busyUntil")) : Localize.T("已预约同步：") + LocalStamp(Long(order, "at"));

    private void PaintReservations()
    {
        reservationRows.Children.Clear();
        foreach (var item in slots!.OfType<JsonObject>())
        {
            if (item["reservation"] is not JsonObject order) continue;
            string id = order.Str("id");
            string kind = Localize.T(order.Flag("manual") ? "手动同步等待中" : "定时同步预约单");
            reservationRows.Children.Add(Ui.Card(Ui.Stack(Ui.Text(kind + "  ·  " + Localize.T($"槽位 {item.Num("slot")}"), 15, true),
                Ui.Text(ReservationTime(order)), Hint(order.Flag("manual") ? "来源端空闲后自动重试，最多等待 30 分钟。撤销不影响定时预约。"
                    : Long(order, "busyUntil") > 0 ? "空闲后自动重试，超时或撤销仅跳过本次。" : "到时自动同步。撤销只取消本单，不关闭定时同步。"),
                Command("撤销预约单", token => CancelReservationAsync(id, token)))));
        }
        reservations.Visibility = Show(reservationRows.Children.Count > 0);
    }

    private async Task CancelReservationAsync(string id, CancellationToken token)
    {
        if (cancelling || (slotWriting && !starting)) return;
        cancelling = true;
        slotFeed.Refresh();
        UpdateEnabled();
        try
        {
            await app.Api.PostAsync(SyncApi + "cancel-reservation", new { id }, token);
            token.ThrowIfCancellationRequested();
            app.Notify("预约已撤销，不影响定时计划。");
        }
        finally
        {
            cancelling = false;
            if (!token.IsCancellationRequested) { UpdateEnabled(); slotFeed.Refresh(); Tick(); }
        }
    }
}
