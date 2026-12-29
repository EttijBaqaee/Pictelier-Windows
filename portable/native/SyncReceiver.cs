using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Pictelier;

internal sealed partial class SyncPage
{
    private JsonArray? slots;
    private int slot = 1;
    private bool filling, edited, byDays, slotWriting, starting, cancelling;
    private JsonObject? Saved => slots?.OfType<JsonObject>().FirstOrDefault(item => item.Num("slot") == slot);
    private bool Reuse => !edited && Saved.Flag("paired");
    private ToggleButton[] slotButtons = [], units = [];
    private readonly TextBox address = new()
    {
        MaxLength = 2048, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false,
        PlaceholderText = "https://example.com/pictelier"
    };
    private readonly PasswordBox pairCode = new() { MaxLength = 16, PlaceholderText = "16 位，区分大小写" };
    private readonly ToggleSwitch schedule = new() { Header = "定时同步", OnContent = "已启用", OffContent = "仅手动" };
    private readonly TextBox hours = new() { MaxLength = 4 }, minutes = new() { MaxLength = 2 }, days = new() { MaxLength = 3 };
    private readonly StackPanel intervalFields = Ui.Stack(), reservationRows = Ui.Stack();
    private readonly TextBlock slotInfo = Hint(""), scope = Hint(""), history = Hint(""), slotWarning = Hint(""), intervalHint = Hint("");
    private FrameworkElement hourly = null!, daily = null!, codeField = null!, slotForm = null!;
    private ContentControl reservations = null!;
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
        units = Choices(["每 N 小时", "每 N 天"], index =>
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
            "请在来源实例的「发码与授权」生成配对码，在 30 秒内完成配对。内网可填 http://IP:端口。");
        pair = Command("配对并保存", token =>
        {
            if (!Reuse) return SaveSlotAsync(false, false, token);
            Editing();
            pairCode.Focus(FocusState.Programmatic);
            return Task.CompletedTask;
        });
        start = Command("配对并同步", token => SaveSlotAsync(false, true, token), true);
        restore = Ui.Button("恢复已保存配置", () => SelectSlot(slot));
        clear = Command("清空槽位", token => SaveSlotAsync(true, false, token));
        slotForm = Ui.Stack(Columns(0, slotButtons), Ui.Field("来源实例地址", address), slotInfo,
            codeField, slotWarning, Ui.Text("来源端授权范围", 14, true), scope,
            schedule, intervalFields, Hint("来源端有任务时先等待。满 30 分钟、到下一周期或时段结束时跳过本次，以最早者为准。"),
            history, Columns(320, pair, start), Columns(320, restore, clear));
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
        pairCode.PasswordChanged += (_, _) => { if (!filling && pairCode.Password.Length > 0) edited = true; };
    }

    private void Editing()
    {
        if (filling) return;
        edited = true;
        PaintSlot();
    }

    private void SelectSlot(int id)
    {
        filling = true;
        slot = id;
        var saved = Saved;
        var interval = saved.Obj("interval");
        int total = interval.Num("minutes", 60);
        Mark(slotButtons, slot - 1);
        pairCode.Password = "";
        address.Text = saved.Str("address");
        schedule.IsOn = saved.Flag("enabled");
        byDays = interval.Str("unit") == "days";
        Mark(units, byDays ? 1 : 0);
        hours.Text = (total / 60).ToString(CultureInfo.InvariantCulture);
        minutes.Text = (total % 60).ToString(CultureInfo.InvariantCulture);
        days.Text = interval.Num("days", 1).ToString(CultureInfo.InvariantCulture);
        edited = filling = false;
        PaintSlot();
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
            bool timed = entry.Flag("enabled") && entry.Flag("paired");
            slotButtons[i].Content = $"槽位 {i + 1}" + (timed ? " •" : "");
            ToolTipService.SetToolTip(slotButtons[i], timed ? "定时同步已启用" : entry.Flag("paired") ? "已配对" : "尚未配对");
        }
        // Keep unsaved edits intact when polling updates a timestamp or a reservation.
        if (first || reset || (!edited && (previous.Str("address") != saved.Str("address") ||
            previous.Flag("enabled") != saved.Flag("enabled") || !JsonNode.DeepEquals(previous?["interval"], saved?["interval"]))))
            SelectSlot(slot);
        else PaintSlot();
        PaintReservations();
        slotFeed.Next = Environment.TickCount64 + SlotRefreshDelay();
        UpdateEnabled();
    }

    private void PaintSlot()
    {
        var saved = Saved;
        bool reuse = Reuse;
        receiverTitle.Text = saved.Flag("paired") ? $"槽位 {slot}  ·  已配对" : $"槽位 {slot}  ·  尚未配对";
        var lines = new List<string>();
        if (saved != null && saved.Str("fingerprint").Length > 0)
            lines.Add((reuse ? "来源指纹  " : "原来源指纹  ") + Fingerprint(saved));
        if (saved.Str("sourceVersion") is { Length: > 0 } version) lines.Add("来源端版本：" + version);
        slotInfo.Text = string.Join("\n", lines);
        slotInfo.Visibility = Show(lines.Count > 0);
        codeField.Visibility = Show(!reuse);
        slotWarning.Visibility = Show(saved != null && !reuse);
        slotWarning.Text = saved.Flag("paused") ? "授权已失效或指纹不匹配，已暂停同步。核对来源后请重新配对。"
            : saved.Flag("paired") ? "修改地址或定时计划需要重新配对。配对成功前，原配置仍然生效。"
            : "此槽位尚未配对，定时同步已暂停。";
        scope.Text = reuse && saved != null ? Scope(saved) + (saved.Flag("includeUsers")
            ? "。保留作品原归属。只导入有作品的使用码，默认停用且未授权节点。" : "。")
            : "由来源端签发的配对码决定，可能包含使用码及用户作品。";
        intervalFields.Visibility = Show(schedule.IsOn);
        daily.Visibility = Show(byDays);
        hourly.Visibility = Show(!byDays);
        intervalHint.Text = Interval(out _) ?? "最短间隔 15 分钟。仅在来源端允许的时段开始同步，修改计划需要重新配对。";
        lines.Clear();
        if (reuse && saved?["schedule"] != null) lines.Add(Plan(saved));
        if (reuse && Long(saved, "nextAt") > 0) lines.Add("下次计划：" + Beijing(Long(saved, "nextAt")));
        if (Long(saved, "lastAt") > 0)
        {
            string result = saved.Str("result") switch
            {
                "running" => "执行中", "completed" => "已完成", "partial" => "已增量保存并停止",
                "unconfirmed" => "待核对", "discarded" => "已丢弃本次下载", "skipped" => "等待已截止，已跳过本次同步",
                _ => "未完成"
            };
            lines.Add($"上次定时或预约同步：{Beijing(Long(saved, "lastAt"))}  ·  {result}");
        }
        history.Text = string.Join("\n", lines);
        history.Visibility = Show(lines.Count > 0);
        pair.Content = reuse ? "重新配对" : "配对并保存";
        bool reserved = reuse && saved?["reservation"] != null;
        start.Content = reserved ? "已预约" : reuse ? "立即同步" : "配对并同步";
        start.IsEnabled = !reserved;
        restore.Visibility = Show(saved != null && !reuse);
        clear.Visibility = Show(saved != null);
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

    private JsonObject Config(bool reuse)
    {
        string value = address.Text.Trim();
        if (value.Length == 0 || Regex.IsMatch(value, @"[\s\\?#@]") || !Uri.TryCreate(value.Contains("://") ? value : "https://" + value,
            UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") || uri.UserInfo.Length > 0 ||
            !Regex.IsMatch(uri.AbsolutePath, @"\A/[A-Za-z0-9_./~-]*\z"))
            throw new InvalidOperationException("请输入不含凭据和查询参数的有效实例地址。");
        if (Interval(out var interval) is string error) throw new InvalidOperationException(error);
        if (!reuse && !Regex.IsMatch(pairCode.Password.Trim(), @"\A(?!.*[0oO1iIlLq9g47])[a-zA-Z0-9]{16}\z"))
            throw new InvalidOperationException("请填写来源端生成的 16 位配对码，注意区分大小写。");
        var config = new JsonObject { ["slot"] = slot, ["address"] = value, ["enabled"] = schedule.IsOn };
        if (interval != null) config["interval"] = interval;
        return config;
    }

    private async Task SaveSlotAsync(bool remove, bool sync, CancellationToken token)
    {
        if (slotWriting || Active) return;
        bool reuse = Reuse;
        var previous = Saved;
        if (sync && reuse && previous?["reservation"] != null)
        {
            app.Notify("此槽位已有预约。如需重新发起，请先撤销预约单。");
            return;
        }
        var config = remove ? new JsonObject { ["slot"] = slot, ["clear"] = true } : Config(reuse);
        if (remove && !await app.ConfirmAsync($"清空槽位 {slot}",
            "移除本机地址、授权、预约和定时计划，不删除作品。如需撤销对端授权，请在来源实例操作。", "确认清空")) return;
        if (sync && !await app.ConfirmAsync(reuse ? "从其他实例合并" : "配对并同步",
            (reuse ? "" : "配对成功后会保存此槽位和定时设置。\n") + $"从 {config.Str("address")} 同步：{scope.Text}\n" +
            "传输期间双方将暂停接单和派发，不覆盖本机作品。若不在允许时段，将预约到下次开放，执行前可以撤销。", "开始同步")) return;
        token.ThrowIfCancellationRequested();
        if (Active || slotWriting || !JsonNode.DeepEquals(previous, Saved))
        {
            app.Notify("同步状态或槽位配置已变化，请核对后重试。", true);
            return;
        }
        slotWriting = true;
        slotFeed.Refresh();
        UpdateEnabled();
        try
        {
            if (remove || !reuse)
            {
                // Keep the short-lived code out of the reusable /start DTO.
                var request = config.DeepClone().AsObject();
                if (!remove) request["code"] = pairCode.Password.Trim();
                pairCode.Password = "";
                JsonNode response;
                try { response = await app.Api.PostAsync(SyncApi + "slots", request, token); }
                finally { request.Remove("code"); }
                token.ThrowIfCancellationRequested();
                SetSlots(response.AsArray(), true);
                if (!sync) app.Notify(remove ? "槽位已清空。" : "已配对并保存槽位。");
            }
            if (!sync) return;
            starting = true;
            statusFeed.Refresh();
            PaintActivity();
            page.ChangeView(null, 0, null, true);
            Tick();
            var result = await app.Api.PostAsync(SyncApi + "start", config, token);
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
        ? "来源端有任务，最晚等到 " + Beijing(Long(order, "busyUntil")) : "已预约同步：" + Beijing(Long(order, "at"));

    private void PaintReservations()
    {
        reservationRows.Children.Clear();
        foreach (var item in slots!.OfType<JsonObject>())
        {
            if (item["reservation"] is not JsonObject order) continue;
            string id = order.Str("id");
            reservationRows.Children.Add(Ui.Card(Ui.Stack(Ui.Text($"同步预约单  ·  槽位 {item.Num("slot")}", 15, true),
                Ui.Text(ReservationTime(order)), Hint(Long(order, "busyUntil") > 0
                    ? "空闲后自动重试，超时或撤销仅跳过本次。" : "到时自动同步。撤销只取消本单，不关闭定时同步。"),
                Command("撤销预约单", token => CancelReservationAsync(id, token)))));
        }
        reservations.Visibility = Show(reservationRows.Children.Count > 0);
    }

    private async Task CancelReservationAsync(string id, CancellationToken token)
    {
        if (cancelling) return;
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
