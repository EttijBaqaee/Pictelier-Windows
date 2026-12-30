using System.Globalization;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace Pictelier;

internal sealed partial class SyncPage
{
    private bool sourcePaused, sourceWriting;
    private readonly TextBox uploadLimit = new() { Width = 112, Text = "5", MaxLength = 14 };
    private ContentControl uploadForm = null!;
    private string savedRate = "5";
    private JsonArray? grants;
    private string pendingId = "", issuedId = "";
    private long expiresAt;
    private bool Pending => pendingId.Length != 0 && expiresAt > Environment.TickCount64;
    private readonly TextBlock sourceStatus = Ui.Text("正在读取来源端设置…", 15, true), localId = Hint("");
    private readonly TextBlock sourcePaths = Hint("");
    private readonly TextBlock scopeHint = Hint("仅管理员作品"), windowHint = Hint("");
    private readonly TextBlock countdown = Ui.Text("", 15, true), pendingPlan = Hint(""), issuedCode = Ui.Text("", 20, true);
    private readonly ToggleSwitch includeUsers = new() { Header = "同时同步使用码用户作品", OnContent = "包含", OffContent = "不包含" };
    private readonly TimePicker openAt = ClockPicker(1), closeAt = ClockPicker(2);
    private readonly StackPanel grantRows = Ui.Stack();
    private ContentControl grantList = null!, pendingCard = null!, issueForm = null!;
    private Button issue = null!, copyCode = null!, sourcePause = null!, livePause = null!, portable = null!;

    private static TimePicker ClockPicker(int hour) => new()
    {
        ClockIdentifier = "24HourClock", Time = TimeSpan.FromHours(hour), MinuteIncrement = 1,
        MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Stretch
    };

    private void BuildSource()
    {
        sourcePause = Command("暂停被同步", TogglePauseAsync);
        livePause = Command("暂停被同步", TogglePauseAsync);
        sourcePause.Visibility = Visibility.Collapsed;
        portable = Ui.Button("前往便携设置", () => app.Navigate("portable"));
        portable.Visibility = Visibility.Collapsed;
        sourcePaths.IsTextSelectionEnabled = true;
        sourcePaths.Visibility = Visibility.Collapsed;
        source.Children.Add(Ui.Card(Ui.Stack(sourceStatus, localId, sourcePaths, sourcePause, portable)));
        var label = Localize.T("同步总上传限速");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(uploadLimit, label + " (MiB/s)");
        uploadForm = Gate(Ui.Card(Ui.Stack(Ui.Text("同步总上传限速", 15, true),
            new ViewerWrap(uploadLimit, Ui.Text("MiB/s"), Command("保存", SaveUploadAsync, true)),
            Hint("所有接收端共享。默认 5 MiB/s，0 不限速。保存后对当前传输生效，不限制网页下载。"))));
        uploadForm.Visibility = Visibility.Collapsed;
        source.Children.Add(uploadForm);

        includeUsers.Toggled += (_, _) => scopeHint.Text = includeUsers.IsOn
            ? "将发送对应使用码、提示词、参考图和生成结果。请只授权可信的接收端。" : "仅管理员作品";
        issue = Command("生成配对码", IssueAsync, true);
        issue.HorizontalAlignment = HorizontalAlignment.Stretch;
        openAt.TimeChanged += (_, _) => PaintWindow();
        closeAt.TimeChanged += (_, _) => PaintWindow();
        issueForm = Gate(Ui.Card(Ui.Stack(
            Ui.Text("签发一次性配对码", 15, true), includeUsers, scopeHint,
            Ui.Text("每日允许定时同步的时段  ·  北京时间（UTC+8）", 14, true),
            Columns(480, Ui.Field("开始时间", openAt), Ui.Field("结束时间", closeAt)), windowHint,
            Hint("时段可跨午夜，不含结束时刻。更改作品范围需重新配对，时段与自动同步权限可单独修改。"),
            Hint("配对后，接收端可随时手动同步授权范围内的作品，不受上述时段限制。请只向可信的接收端发码。"),
            Hint("配对码区分大小写，30 秒内仅可使用一次。重新生成会使旧码失效。"), issue)));
        issueForm.Visibility = Visibility.Collapsed;
        source.Children.Add(issueForm);
        PaintWindow();

        issuedCode.FontFamily = new FontFamily("Consolas");
        issuedCode.IsTextSelectionEnabled = false;
        issuedCode.CharacterSpacing = 80;
        issuedCode.TextAlignment = TextAlignment.Center;
        copyCode = Command("复制配对码", CopyCodeAsync);
        var invalidate = Command("立即作废", token => RevokeAsync(pendingId, null, token));
        pendingCard = Gate(Ui.Card(Ui.Stack(countdown, pendingPlan, issuedCode, Columns(300, copyCode, invalidate))));
        pendingCard.Visibility = Visibility.Collapsed;
        source.Children.Add(pendingCard);
        grantList = Gate(grantRows);
        source.Children.Add(grantList);
        PaintPause();
    }

    private void PaintWindow()
    {
        int minutes = (int)(closeAt.Time - openAt.Time).TotalMinutes;
        minutes = (minutes + 1440) % 1440;
        windowHint.Text = minutes switch
        {
            0 => "请设置不同的开始和结束时间。",
            > 720 => "允许同步时段不能超过 12 小时。",
            _ => $"{(closeAt.Time < openAt.Time ? "跨至次日，" : "")}共 {minutes / 60} 小时 {minutes % 60} 分钟。"
        };
        issue.IsEnabled = minutes is > 0 and <= 720;
    }

    private void PaintPause()
    {
        sourcePause.Content = livePause.Content = sourcePaused ? "恢复被同步" : "暂停被同步";
        if (sourcePause.Visibility == Visibility.Visible)
            sourceStatus.Text = Localize.T(sourcePaused ? "已暂停被同步" : "允许接收端发起新同步");
    }

    private void SetGrants(JsonObject data, long requestedAt)
    {
        bool enabled = data.Flag("sourceEnabled");
        issueForm.Visibility = sourcePause.Visibility = uploadForm.Visibility = Show(enabled);
        var rate = data["uploadMiB"]?.ToJsonString() ?? "5";
        if (uploadLimit.Text == savedRate && uploadLimit.FocusState == FocusState.Unfocused) uploadLimit.Text = rate;
        savedRate = rate;
        portable.Visibility = Show(!enabled);
        if (!enabled) sourceStatus.Text = app.WebEnabled ? Localize.T("本机尚未启用同步源") : Localize.T("仅桌面 · 网页已关闭");
        PaintPause();
        localId.Text = Localize.T("本机指纹  ") + Fingerprint(data) + "\n" + Localize.T(enabled
            ? "暂停只阻止新同步，不会中断传输或撤销授权。"
            : !app.WebEnabled ? "网页关闭时入站同步已停用。请先开启网页服务，再允许作为同步源。主动接收不受影响。"
            : "请在「便携设置 → 上传与同步」开启「允许作为同步源」。主动接收作品不受影响。");
        var homePath = data.Str("homePath");
        var syncServerPath = data.Str("syncServerPath");
        sourcePaths.Visibility = Show(homePath.Length > 0 && syncServerPath.Length > 0);
        sourcePaths.Text = Localize.T("接收端只填完整主页地址：协议、域名或 IP、端口（如需）和主页路径。") + "\n" +
            Localize.T("主页路径：") + homePath + "\n" + Localize.T("同步通道（验证授权后自动获取）：") + syncServerPath + "\n" +
            Localize.T("反向代理需支持主页的 HEAD 请求和 HTTP/1.1 Upgrade。直接打开同步通道会返回 404。");
        var pending = data["pending"] as JsonObject;
        // remainingMs can have a fractional part on monotonic-clock servers.
        double.TryParse(pending?["remainingMs"]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double ms);
        SetPending(pending, requestedAt + (long)Math.Clamp(ms, 0, 30000));
        var list = data.Arr("grants");
        if (JsonNode.DeepEquals(grants, list)) return;
        grants = list;
        grantRows.Children.Clear();
        grantRows.Children.Add(Ui.Text($"已授权的接收端  ·  {list.Count}", 15, true));
        if (list.Count == 0) grantRows.Children.Add(Ui.Card(Hint("暂无同步授权。")));
        foreach (var grant in list.OfType<JsonObject>())
        {
            // Scope is immutable. The source can update hours independently of receiver cadence.
            var details = Ui.Stack(Ui.Text(Localize.T($"槽位 {grant.Num("slot")}") + "  ·  " + Localize.T(Scope(grant)), 14, true),
                Hint(Plan(grant, windowOnly: true)), Hint(Localize.T("接收端指纹  ") + Fingerprint(grant)));
            if (grant.Str("receiverVersion") is { Length: > 0 } version) details.Children.Add(Hint(Localize.T("接收端版本：") + version));
            var last = Long(grant, "lastUsedAt");
            details.Children.Add(Hint(Localize.T("授权时间：") + Beijing(Long(grant, "issuedAt")) + "\n" +
                (last > 0 ? Localize.T("最近连接：") + Beijing(last) : Localize.T("尚未连接"))));
            if (enabled)
            {
                bool automatic = grant.Flag("automatic", true);
                details.Children.Add(Hint(automatic ? "允许自动同步" : "被同步端已禁止自动同步，仅允许手动同步"));
                details.Children.Add(Columns(430,
                    Command("修改同步时段", token => PolicyAsync(grant, false, token)),
                    Command(automatic ? "不允许自动同步" : "允许自动同步", token => PolicyAsync(grant, true, token))));
            }
            details.Children.Add(Command("撤销授权", token => RevokeAsync(grant.Str("id"), grant, token)));
            grantRows.Children.Add(Ui.Card(details));
        }
    }

    private Task PolicyAsync(JsonObject grant, bool toggle, CancellationToken token) => WriteSourceAsync(async () =>
    {
        bool automatic = grant.Flag("automatic", true);
        var window = grant.Obj("schedule").Obj("window");
        var start = window.Str("start");
        var end = window.Str("end");
        if (toggle)
        {
            if (!await app.ConfirmAsync(automatic ? "不允许自动同步" : "允许自动同步",
                "关闭会取消自动预约，保留手动同步和当前传输。恢复允许后，接收端需自行重新开启计划。")) return;
            automatic = !automatic;
        }
        else
        {
            var from = ClockPicker(0); var to = ClockPicker(0);
            from.Time = TimeSpan.ParseExact(start, @"hh\:mm", CultureInfo.InvariantCulture);
            to.Time = TimeSpan.ParseExact(end, @"hh\:mm", CultureInfo.InvariantCulture);
            var dialog = new ContentDialog { Title = Localize.T("修改同步时段"), PrimaryButtonText = Localize.T("保存"), CloseButtonText = Localize.T("取消"),
                Content = Ui.Stack(Hint("UTC+8 · 仅限定时同步，1 分钟至 12 小时，可跨午夜。"), Ui.Field("开始时间", from), Ui.Field("结束时间", to)) };
            void Validate() => dialog.IsPrimaryButtonEnabled = ((int)(to.Time - from.Time).TotalMinutes + 1440) % 1440 is > 0 and <= 720;
            from.TimeChanged += (_, _) => Validate(); to.TimeChanged += (_, _) => Validate(); Validate();
            if (await app.ShowDialogAsync(dialog) != ContentDialogResult.Primary) return;
            start = from.Time.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
            end = to.Time.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
        }
        token.ThrowIfCancellationRequested();
        await app.Api.PostAsync(SyncApi + "policy", new { id = grant.Str("id"), revision = grant.Num("revision"),
            schedule = new { window = new { start, end } }, automatic }, token);
        if (!token.IsCancellationRequested) app.Notify("已更新同步策略");
    }, token);

    private void SetPending(JsonObject? pending, long deadline)
    {
        pendingId = pending.Str("id");
        if (pendingId != issuedId) ClearIssuedCode();
        expiresAt = pending == null ? 0 : deadline;
        if (pending != null)
        {
            pendingPlan.Text = Localize.T("本码授权：") + Localize.T(Scope(pending)) + "\n" + Plan(pending, windowOnly: true) +
                (issuedId == pendingId ? "" : Localize.T("\n配对码仅在签发时显示，如需新码请重新生成。"));
            grantFeed.Next = Math.Min(grantFeed.Next, Environment.TickCount64 + 1500);
        }
        TickPending();
    }

    private void TickPending()
    {
        if (!Pending)
        {
            if (pendingId.Length == 0 && pendingCard.Visibility == Visibility.Collapsed) return;
            if (pendingId.Length != 0)
            {
                pendingId = "";
                grantFeed.Next = 0;
            }
            ClearIssuedCode();
            pendingCard.Visibility = Visibility.Collapsed;
            issue.Content = "生成配对码";
            return;
        }
        int seconds = Math.Max(1, (int)((expiresAt - Environment.TickCount64 + 999) / 1000));
        var remaining = $"一次性配对码  ·  剩余 {seconds} 秒";
        if (countdown.Text != remaining) countdown.Text = remaining;
        pendingCard.Visibility = Visibility.Visible;
        issue.Content = "重新生成配对码";
        issuedCode.Visibility = copyCode.Visibility = Show(issuedId == pendingId && issuedCode.Text.Length != 0);
    }

    private void ClearIssuedCode()
    {
        issuedId = "";
        issuedCode.Text = "";
        issuedCode.Visibility = copyCode.Visibility = Visibility.Collapsed;
    }

    private Task CopyCodeAsync(CancellationToken token)
    {
        if (!Pending || pendingId != issuedId || issuedCode.Text.Length == 0) return Task.CompletedTask;
        var package = new DataPackage();
        package.SetText(issuedCode.Text);
        var options = new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false };
        bool copied = Clipboard.SetContentWithOptions(package, options);
        app.Notify(copied ? "配对码已复制，请只交给可信的接收端。" : "无法复制配对码，请手动输入。", !copied);
        return Task.CompletedTask;
    }

    private async Task WriteSourceAsync(Func<Task> action, CancellationToken token)
    {
        if (sourceWriting) return;
        sourceWriting = true;
        grantFeed.Refresh();
        UpdateEnabled();
        try { await action(); }
        finally
        {
            sourceWriting = false;
            if (!token.IsCancellationRequested)
            {
                UpdateEnabled();
                grantFeed.Refresh();
                statusFeed.Refresh();
                Tick();
            }
        }
    }

    private Task SaveUploadAsync(CancellationToken token) => WriteSourceAsync(async () =>
    {
        if (!double.TryParse(uploadLimit.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value) || (value != 0 && (value < .001 || value > 1024)))
        {
            app.Notify(Localize.T("请输入 0.001 至 1024 MiB/s，或填 0 不限速"), true);
            return;
        }
        var result = await app.Api.PostAsync(SyncApi + "upload-limit", new { uploadMiB = value }, token);
        token.ThrowIfCancellationRequested();
        savedRate = uploadLimit.Text = result["uploadMiB"]!.ToJsonString();
        app.Notify(Localize.T("已更新同步总上传限速"));
    }, token);

    private Task TogglePauseAsync(CancellationToken token) => WriteSourceAsync(async () =>
    {
        var result = await app.Api.PostAsync(SyncApi + "source-pause", new { paused = !sourcePaused }, token);
        token.ThrowIfCancellationRequested();
        sourcePaused = result.Flag("paused");
        PaintPause();
        app.Notify(sourcePaused ? "已暂停被同步，现有传输不受影响。" : "已恢复被同步。");
        await app.RefreshAuthAsync();
    }, token);

    private Task IssueAsync(CancellationToken token) => WriteSourceAsync(async () =>
    {
        var schedule = new JsonObject { ["window"] = new JsonObject
        {
            ["start"] = openAt.Time.ToString(@"hh\:mm", CultureInfo.InvariantCulture),
            ["end"] = closeAt.Time.ToString(@"hh\:mm", CultureInfo.InvariantCulture)
        } };
        bool users = includeUsers.IsOn;
        long at = Environment.TickCount64;
        var result = (await app.Api.PostAsync(SyncApi + "issue", new { schedule, includeUsers = users }, token)).AsObject();
        token.ThrowIfCancellationRequested();
        if (tab != 1) return;
        issuedId = result.Str("id");
        issuedCode.Text = result.Str("code");
        result.Remove("code");
        var pending = new JsonObject { ["id"] = issuedId, ["schedule"] = schedule, ["includeUsers"] = users };
        SetPending(pending, at + Math.Clamp(result.Num("validForMs"), 0, 30000));
        pendingCard.StartBringIntoView();
    }, token);

    private Task RevokeAsync(string id, JsonObject? grant, CancellationToken token) => WriteSourceAsync(async () =>
    {
        if (string.IsNullOrEmpty(id)) return;
        if (grant != null && !await app.ConfirmAsync("撤销同步授权",
            $"撤销接收端 {Fingerprint(grant)} 的槽位 {grant.Num("slot")}？手动和定时同步都将停止，进行中的发送也可能中断。已入库的作品不受影响。", "确认撤销")) return;
        token.ThrowIfCancellationRequested();
        await app.Api.PostAsync(SyncApi + "revoke", new { id }, token);
        token.ThrowIfCancellationRequested();
        if (id == pendingId) SetPending(null, 0);
        app.Notify(grant == null ? "配对码已作废。" : "已撤销同步授权。");
    }, token);
}
