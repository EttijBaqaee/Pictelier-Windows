namespace Pictelier;

internal sealed partial class DistributionPage
{
    private const int PageSize = 12;
    private string _query = "";
    private int _tierFilter;
    private int _stateFilter;
    private int _page;

    private static ComboBox Choice(int selected, params string[] options)
    {
        var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var option in options) box.Items.Add(option);
        box.SelectedIndex = selected;
        return box;
    }

    private static string CodeRoute(JsonObject code) => CodesRoute + "/" + Uri.EscapeDataString(code.Str("id"));
    private static string Tier(JsonObject code) => code.Str("userTier") == "free" ? "免费" : "付费";

    private void ScrollToStart() => (Content as ScrollViewer)?.ChangeView(null, 0, null, true);

    private void ShowCodes()
    {
        _codesPanel.Children.Clear();
        var search = new TextBox { Text = _query, PlaceholderText = "名称或使用码" };
        var tier = Choice(_tierFilter, "全部套餐", "免费", "付费");
        var state = Choice(_stateFilter, "全部状态", "已启用", "已停用");
        var results = Ui.Stack();
        var total = Ui.Text("", 13, muted: true);
        var create = Ui.Button("新建使用码", () => EditCode(null), true, "\uE710");
        _codesPanel.Children.Add(Ui.Card(Ui.Stack(Ui.Row(create, Ui.Text($"已启用 {_codes.Count(x => x.Flag("isEnabled"))} / {_codes.Count}", 14, true)),
            Pair(Ui.Field("查找使用码", search), Pair(Ui.Field("套餐", tier), Ui.Field("状态", state))), total)));
        _codesPanel.Children.Add(results);

        void Render()
        {
            string query = _query.Trim();
            var matches = _codes.Where(code =>
                (_tierFilter == 0 || code.Str("userTier") == (_tierFilter == 1 ? "free" : "paid")) &&
                (_stateFilter == 0 || code.Flag("isEnabled") == (_stateFilter == 1)) &&
                (query.Length == 0 || code.Str("name").Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    code.Str("code").Contains(query, StringComparison.OrdinalIgnoreCase))).ToList();
            int pages = Math.Max(1, (matches.Count + PageSize - 1) / PageSize);
            _page = Math.Clamp(_page, 0, pages - 1);
            total.Text = $"共 {matches.Count} 个使用码  ·  第 {_page + 1} / {pages} 页";
            results.Children.Clear();
            if (matches.Count == 0)
                results.Children.Add(Ui.Text(_codes.Count == 0 ? "暂无使用码，请先新建。" : "没有匹配的使用码，请更换筛选条件。", muted: true));
            foreach (var code in matches.Skip(_page * PageSize).Take(PageSize))
                results.Children.Add(CodeCard(code));
            if (pages <= 1) return;
            var prev = Ui.Button("上一页", () => { _page--; Render(); ScrollToStart(); });
            var next = Ui.Button("下一页", () => { _page++; Render(); ScrollToStart(); });
            prev.IsEnabled = _page > 0;
            next.IsEnabled = _page < pages - 1;
            results.Children.Add(Ui.Row(prev, Ui.Text($"{_page + 1} / {pages}"), next));
        }

        search.TextChanged += (_, _) => { _query = search.Text; _page = 0; Render(); };
        tier.SelectionChanged += (_, _) => { _tierFilter = tier.SelectedIndex; _page = 0; Render(); };
        state.SelectionChanged += (_, _) => { _stateFilter = state.SelectedIndex; _page = 0; Render(); };
        Render();
    }

    private Border CodeCard(JsonObject code)
    {
        string name = code.Str("name");
        bool enabled = code.Flag("isEnabled");
        string plain = code.Str("code");
        var allowed = code["allowedProviderProfileIds"] as JsonArray;
        string scope = allowed == null ? "全部节点" : allowed.Count == 0 ? "无节点权限" : $"已授权 {allowed.Count} 个节点";
        string lastUsed = DateTimeOffset.TryParse(code.Str("lastUsedAt"), out var last)
            ? last.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "尚未使用";
        var copy = Ui.Button("复制使用码", () => _app.Copy(plain,true));
        copy.IsEnabled = plain.Length > 0;
        var secret = Ui.Text(plain.Length == 0 ? "原码不可恢复" : "•••• •••• ••••", 14);
        secret.IsTextSelectionEnabled = true;
        var reveal = new ToggleSwitch { OnContent = "已显示", OffContent = "显示原码", IsEnabled = plain.Length > 0 };
        reveal.Toggled += (_, _) => secret.Text = reveal.IsOn ? plain : "•••• •••• ••••";
        var toggle = ActionButton(enabled ? "停用" : "启用", async ct =>
        {
            if (enabled && !await _app.ConfirmAsync("停用使用码", $"停用「{name}」后，持有者将无法再使用此码。", "停用")) return;
            ct.ThrowIfCancellationRequested();
            var result = await _app.Api.PatchAsync(CodeRoute(code), new { isEnabled = !enabled }, ct);
            ct.ThrowIfCancellationRequested();
            ReplaceCode(code, result.AsObject(), enabled ? "已停用使用码。" : "已启用使用码。");
        });
        var delete = ActionButton("删除", async ct =>
        {
            if (!await _app.ConfirmAsync("删除使用码", $"确认删除「{name}」？此码将立即失效，删除后无法恢复。", "删除")) return;
            ct.ThrowIfCancellationRequested();
            await _app.Api.DeleteAsync(CodeRoute(code), ct);
            ct.ThrowIfCancellationRequested();
            _codes.Remove(code);
            ShowCodes();
            _app.Notify("使用码已删除。");
        });
        return Ui.Card(Ui.Stack(
            Pair(Ui.Text(name, 18, true), Ui.Text($"{Tier(code)}套餐  ·  {(enabled ? "已启用" : "已停用")}  ·  {scope}", 13, muted: true)),
            Pair(Ui.Text($"图片剩余 {code.Num("remainingImageCredits")}  ·  已用 {code.Num("usedImageCredits")}", 14, true),
                Ui.Text($"视频剩余 {code.Num("remainingVideoCredits")}  ·  已用 {code.Num("usedVideoCredits")}", 14, true)),
            Ui.Text($"最近使用：{lastUsed}  ·  任务 {code.Num("taskCount")}  ·  产出图片 {code.Num("outputImageCount")} / 视频 {code.Num("outputVideoCount")}", 13, muted: true),
            Pair(secret, Ui.Row(reveal, copy)),
            Pair(Ui.Row(Ui.Button("编辑", () => EditCode(code)), Ui.Button("增减额度", () => AdjustCode(code))), Ui.Row(toggle, delete))));
    }

    private void ReplaceCode(JsonObject? previous, JsonObject item, string message)
    {
        int index = previous == null ? -1 : _codes.IndexOf(previous);
        if (index < 0)
        {
            _codes.Insert(0, item);
            _query = "";
            _page = _tierFilter = _stateFilter = 0;
        }
        else _codes[index] = item;
        ShowCodes();
        _app.Notify(message);
    }
}
