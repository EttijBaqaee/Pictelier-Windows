namespace Pictelier;

internal sealed partial class ProviderPage : UserControl
{
    private const string Profiles = "/api/admin/provider-profiles";
    private readonly Studio app;
    private readonly ContentControl surface = new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch
    };
    private readonly ProgressBar progress = new() { VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
    private readonly List<JsonObject> profiles = new();
    private CancellationTokenSource? lifetime;
    private bool busy;
    private PasswordBox? password;

    public ProviderPage(Studio app)
    {
        this.app = app;
        Content = new Grid { Children = { surface, progress } };
        Loaded += (_, _) =>
        {
            if (lifetime != null) return;
            lifetime = new CancellationTokenSource();
            busy = false;
            surface.Content = Ui.Page("API 配置", "正在读取节点…", Ui.Async("重新加载", app, () => Execute(LoadList)));
            _ = app.Run(() => Execute(LoadList));
        };
        Unloaded += (_, _) =>
        {
            lifetime?.Cancel();
            lifetime?.Dispose();
            lifetime = null;
            ForgetKey();
            profiles.Clear();
            surface.Content = null;
        };
    }

    private void ForgetKey()
    {
        if (password != null) password.Password = "";
        password = null;
    }

    private async Task Execute(Func<CancellationToken, Task> action)
    {
        if (busy || lifetime == null) return;
        var token = lifetime.Token;
        busy = true;
        surface.IsEnabled = false;
        progress.Visibility = Visibility.Visible;
        progress.IsIndeterminate = true;
        try { await action(token); }
        catch (Exception) when (token.IsCancellationRequested) { }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                busy = false;
                progress.IsIndeterminate = false;
                progress.Visibility = Visibility.Collapsed;
                surface.IsEnabled = true;
            }
        }
    }

    private Button Command(string text, Func<CancellationToken, Task> action, bool accent = false, string? glyph = null) =>
        Ui.Async(text, app, () => Execute(action), accent, glyph);

    private static string ProfilePath(string id) => Profiles + "/" + Uri.EscapeDataString(id);

    private static JsonObject Sanitize(JsonObject profile)
    {
        profile.Remove("apiKey");
        profile.Remove("apiKeyMasked");
        return profile;
    }

    private async Task<List<JsonObject>> FetchProfiles(CancellationToken ct)
    {
        var admin = app.IsAdmin;
        var response = await app.Api.GetAsync(admin ? Profiles : "/api/provider-options", ct);
        ct.ThrowIfCancellationRequested();
        var items = admin ? response as JsonArray : response.Arr("items");
        if (items == null) throw new InvalidDataException("无法读取 API 配置列表。");
        return items.OfType<JsonObject>().Select(Sanitize).ToList();
    }

    private async Task LoadList(CancellationToken ct)
    {
        List<JsonObject> items;
        try { items = await FetchProfiles(ct); }
        catch (Exception) when (!ct.IsCancellationRequested && profiles.Count == 0)
        {
            surface.Content = Ui.Page("API 配置", "暂时无法读取节点，请检查本机服务和登录状态。", Command("重试", LoadList, true));
            throw;
        }
        profiles.Clear();
        profiles.AddRange(items);
        ShowList();
    }

    private static TextBlock Hint(string text) => Ui.Text(text, 13, false, true);
    private static string DisplayName(JsonObject item) => item.Str("remarkName").Length > 0
        ? item.Str("remarkName") + " · " + item.Str("name") : item.Str("name");

    private static Grid NodeTitle(JsonObject item, bool video)
    {
        int rgb = item.Str("tagColor") switch
        {
            "rose" => 0xf43f5e, "orange" => 0xf97316, "amber" => 0xf59e0b, "lime" => 0x84cc16,
            "emerald" => 0x10b981, "cyan" => 0x06b6d4, "sky" => 0x0ea5e9, "violet" => 0x8b5cf6,
            "fuchsia" => 0xd946ef, _ => 0x3b82f6
        };
        var badge = new Border
        {
            CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 4, 9, 4), VerticalAlignment = VerticalAlignment.Center,
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(44, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)),
            Child = Ui.Text((item.Flag("isDefault") ? "默认 · " : "") + (video ? "视频" : "图片"), 13, true)
        };
        var title = Ui.Text(DisplayName(item), 16, true);
        var header = new Grid { ColumnSpacing = 10 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(title, 1);
        header.Children.Add(badge);
        header.Children.Add(title);
        return header;
    }

    private void ShowList()
    {
        ForgetKey();
        var admin = app.IsAdmin;
        var create = Ui.Button("新增节点", () => EditProfile(null), true, "\uE710");
        var actions = Ui.Row(admin ? create : Ui.Button("前往创作", () => app.Navigate("home"), true),
            Command("刷新", LoadList, false, "\uE72C"));
        var cards = Ui.Stack();
        var body = Ui.Stack(actions);
        if (profiles.Count > 4)
        {
            var search = new TextBox { PlaceholderText = "按名称、服务商或模型筛选" };
            search.TextChanged += (_, _) => Render(search.Text.Trim());
            body.Children.Add(search);
        }
        body.Children.Add(cards);
        void Render(string query)
        {
            cards.Children.Clear();
            foreach (var item in profiles.OrderByDescending(p => p.Flag("isDefault")))
            {
                var mode = ProviderMode.From(item);
                var label = mode == null ? item.Str("apiMode") : mode.Service + " · " + mode.Label.Split('·')[0].Trim();
                var name = DisplayName(item);
                if (query.Length > 0 && !(name + " " + label + " " + item.Str("model") + " " + string.Join(" ", item.Arr("modelOptions").Select(m => m?.ToString())))
                    .Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                var isDefault = item.Flag("isDefault");
                var info = Ui.Stack(NodeTitle(item, mode?.Video == true), Hint(label), Ui.Text(item.Str("model")));
                info.Spacing = 5;
                if (admin)
                {
                    var status = item.Flag("apiKeyConfigured") ? "已配置密钥" : "请重新填写密钥";
                    info.Children.Add(Hint($"{status}  ·  超时 {item.Num("timeoutSeconds")} 秒" + (item.Flag("proxyEnabled") ? "  ·  已启用代理" : "")));
                    var edit = Ui.Button("编辑", () => EditProfile(item), false, "\uE70F");
                    var copy = Ui.Button("复制", () => EditProfile(item, true));
                    edit.IsEnabled = copy.IsEnabled = mode != null;
                    var manage = Ui.Row();
                    if (!isDefault) manage.Children.Add(Command("设为默认", ct => SetDefault(item, ct)));
                    var remove = Command("删除", ct => DeleteProfile(item, ct));
                    remove.IsEnabled = profiles.Count > 1;
                    if (!remove.IsEnabled) ToolTipService.SetToolTip(remove, "至少需要保留一个 API 配置");
                    manage.Children.Add(remove);
                    cards.Children.Add(Ui.Card(Ui.Stack(info, Pair(Ui.Row(edit, copy), manage, 410))));
                }
                else cards.Children.Add(Ui.Card(info));
            }
            if (cards.Children.Count == 0)
                cards.Children.Add(Ui.Card(Ui.Text(query.Length > 0 ? "未找到匹配的节点。" : admin
                    ? "还没有 API 配置。新增第一个节点后，它会自动成为默认节点。" : "当前没有可用节点，请联系管理员开通权限。")));
        }
        Render("");
        surface.Content = Ui.Page("API 配置", admin
            ? $"共 {profiles.Count} 个节点。默认节点用于首次创作；每次提交也可以单独选择。"
            : "这里只列出已授权的节点。请在创作页中选择本次使用的接口。", body, 820);
    }

    private async Task<JsonObject> Current(string id, string stamp, CancellationToken ct)
    {
        var item = (await FetchProfiles(ct)).FirstOrDefault(p => p.Str("id") == id);
        if (item == null || (stamp.Length > 0 && item.Str("updatedAt") != stamp))
            throw new InvalidOperationException("该节点已被其他窗口修改或删除。请返回列表刷新后重试。");
        return item;
    }

    private async Task SetDefault(JsonObject item, CancellationToken ct)
    {
        // PUT expects the entire record. Use the ID route so a deleted node isn't recreated.
        var id = item.Str("id");
        var current = await Current(id, item.Str("updatedAt"), ct);
        current["isDefault"] = true;
        var saved = await app.Api.PutAsync(ProfilePath(id), current, ct);
        await Committed(saved.AsObject(), "已设为默认节点。", ct);
    }

    private async Task DeleteProfile(JsonObject item, CancellationToken ct)
    {
        if (profiles.Count <= 1) { app.Notify("至少需要保留一个 API 配置。", true); return; }
        var message = $"确定删除「{DisplayName(item)}」吗？已提交的历史任务不会被删除。";
        if (item.Flag("isDefault")) message += "系统会将最近更新的其他节点设为默认。";
        if (!await app.ConfirmAsync("删除 API 配置", message, "删除")) return;
        ct.ThrowIfCancellationRequested();
        var id = item.Str("id");
        await Current(id, item.Str("updatedAt"), ct);
        await app.Api.DeleteAsync(ProfilePath(id), ct);
        ct.ThrowIfCancellationRequested();
        profiles.RemoveAll(p => p.Str("id") == id);
        await Committed(null, "节点已删除。", ct);
    }

    private async Task Committed(JsonObject? saved, string text, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ForgetKey();
        // Successful creation must not be repeatable when the refresh fails.
        if (saved != null)
        {
            profiles.RemoveAll(p => p.Str("id") == saved.Str("id"));
            if (saved.Flag("isDefault")) foreach (var p in profiles) p["isDefault"] = false;
            profiles.Add(Sanitize(saved));
        }
        ShowList();
        try
        {
            await LoadList(ct);
            await app.RefreshPrefsAsync();
            if (!ct.IsCancellationRequested) app.Notify(text);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            app.Notify(text + "刷新未完成，请稍后手动刷新。", true);
        }
    }

    private async Task<JsonObject?> Submit(ProviderDraft draft, bool balance, CancellationToken ct)
    {
        var body = balance ? draft.Connection() : draft.Payload();
        var key = password?.Password.Trim() ?? "";
        bool create = draft.Id.Length == 0;
        if (key.Length == 0 && (create || (balance && !draft.HasKey))) throw new InvalidOperationException("请先填写 API 密钥。");
        if (key.Length == 0 && draft.HasKey && body.Str("baseUrl") != draft.OriginalUrl)
        {
            var target = new Uri(body.Str("baseUrl")).GetLeftPart(UriPartial.Authority);
            if (!await app.ConfirmAsync("确认沿用原密钥", $"API 地址已经更改。继续后，服务器将使用原密钥访问 {target}。请确认这是可信的节点。", "确认使用")) return null;
            ct.ThrowIfCancellationRequested();
        }
        if (!balance && !create)
        {
            var latest = await Current(draft.Id, draft.UpdatedAt, ct);
            if (draft.LockedDefault != latest.Flag("isDefault")) throw new InvalidOperationException("默认节点已变更，请刷新后重试。");
        }
        if (key.Length > 0) body["apiKey"] = key;
        try
        {
            JsonNode response;
            if (balance) response = await app.Api.PostAsync(ProfilePath(create ? "__draft__" : draft.Id) + "/balance", body, ct);
            else if (create) response = await app.Api.PostAsync(Profiles, body, ct);
            else response = await app.Api.PutAsync(ProfilePath(draft.Id), body, ct);
            ct.ThrowIfCancellationRequested();
            return Sanitize(response.AsObject());
        }
        catch (ApiError e) when (balance && e.Status == 502)
        {
            // An upstream auth failure may include fragments of a credential.
            throw new InvalidOperationException("余额查询失败。请检查 API 地址、密钥、代理及账户权限。");
        }
        catch (ApiError e) when (key.Length > 0 && e.Message.Contains(key, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("服务商拒绝了请求，请检查密钥及接口设置。");
        }
        finally { body.Remove("apiKey"); }
    }

    private async Task Save(ProviderDraft draft, CancellationToken ct)
    {
        var saved = await Submit(draft, false, ct);
        if (saved != null) await Committed(saved, draft.Id.Length == 0 ? "节点已创建。" : "节点已保存。", ct);
    }

    private async Task Balance(ProviderDraft draft, TextBlock output, CancellationToken ct)
    {
        output.Text = "正在查询余额…";
        try
        {
            var result = await Submit(draft, true, ct);
            if (result == null) { output.Text = ""; return; }
            if (!result.Flag("supported")) { output.Text = result.Str("message", "此接口不支持查询余额。"); return; }
            var display = result.Str("display");
            if (display.Length == 0) display = result.Str("balance") + " " + result.Str("unit");
            output.Text = "当前余额：" + display + (result["canConsume"] != null && !result.Flag("canConsume") ? "  ·  当前不可消费" : "");
        }
        catch { output.Text = "未能获取余额。"; throw; }
    }

    private async Task CheckReference(ProviderDraft draft, TextBox input, TextBlock status, CancellationToken ct)
    {
        var source = draft.Node;
        var address = input.Text.Trim();
        source["publicReferenceVerification"] = "";
        status.Text = "正在检测公网访问…";
        try
        {
            if (address.Length == 0) throw new InvalidOperationException("请填写公网访问地址。");
            var result = await app.Api.PostAsync("/api/admin/public-reference/check", new { publicReferenceBaseUrl = address }, ct);
            ct.ThrowIfCancellationRequested();
            if (draft.Node != source || !source.Flag("publicReferenceEnabled") || input.Text.Trim() != address) return;
            var token = result.Str("publicReferenceVerification");
            if (token.Length == 0) throw new InvalidDataException("服务器未返回检测凭据，请重新检测。");
            input.Text = result.Str("publicReferenceBaseUrl", address);
            source["publicReferenceBaseUrl"] = input.Text;
            source["publicReferenceVerification"] = token;
            draft.Dirty = true;
            status.Text = "检测通过，可以保存。请确认上游服务也能访问该地址。";
        }
        catch { status.Text = "检测未通过，请检查地址和反向代理后重试。"; throw; }
    }
}
