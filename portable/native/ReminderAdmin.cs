using System.Globalization;

namespace Pictelier;

internal sealed partial class ReminderAdmin : UserControl
{
    private const string Route = "/api/admin/reminders";
    private readonly Studio app;
    private readonly CancellationTokenSource lifetime = new();
    private List<JsonObject> items = [];
    private string query = "";
    private int filter;
    private bool busy;

    public ReminderAdmin(Studio app)
    {
        this.app = app;
        Content = Ui.Page("公告管理", "正在读取公告…", new ProgressBar { IsIndeterminate = true });
        Loaded += (_, _) => _ = app.Run(ReloadAsync);
        Unloaded += (_, _) => lifetime.Cancel();
    }

    private Button BackToDistribution() => Ui.Button("返回分发管理", () => app.Navigate("distribution"), false, "\uE72B");

    private async Task ExclusiveAsync(Func<CancellationToken, Task> operation)
    {
        if (busy || lifetime.IsCancellationRequested) return;
        if (!app.IsAdmin) throw new InvalidOperationException("仅管理员可管理公告。");
        busy = true;
        IsEnabled = false;
        try { await operation(lifetime.Token); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally { busy = false; IsEnabled = true; }
    }

    private static List<JsonObject> ReadItems(JsonNode payload)
    {
        // An unexpected response must not be mistaken for an empty list: PUT replaces all rows.
        if (payload is not JsonObject obj || obj["items"] is not JsonArray array || array.Any(n => n is not JsonObject))
            throw new InvalidDataException("服务返回的列表格式不正确，请刷新后重试。");
        return array.Cast<JsonObject>().ToList();
    }

    private Task ReloadAsync() => ExclusiveAsync(async ct =>
    {
        try
        {
            var result = await app.Api.GetAsync(Route, ct);
            ct.ThrowIfCancellationRequested();
            items = ReadItems(result);
            ShowList();
        }
        catch when (!ct.IsCancellationRequested)
        {
            Content = Ui.Page("公告管理", "暂时无法读取公告。", Ui.Row(BackToDistribution(), Ui.Async("重试", app, ReloadAsync, true)));
            throw;
        }
    });

    private static DateTimeOffset LocalDate(JsonObject item, string field) =>
        DateTimeOffset.Parse(item.Str(field), CultureInfo.InvariantCulture).ToLocalTime();

    private static string TitleOf(JsonObject item) => item.Str("title") is { Length: > 0 } title ? title : "未命名公告";

    private static string Phase(JsonObject item, DateTimeOffset now)
    {
        if (LocalDate(item, "endAt") <= now) return "已结束";
        if (!item.Flag("enabled")) return "已关闭";
        if (LocalDate(item, "startAt") > now) return "未开始";
        string time = now.ToString("HH:mm", CultureInfo.InvariantCulture);
        int start = string.CompareOrdinal(time, item.Str("startTime"));
        int end = string.CompareOrdinal(time, item.Str("endTime"));
        bool inside = string.CompareOrdinal(item.Str("startTime"), item.Str("endTime")) < 0
            ? start >= 0 && end < 0 : start >= 0 || end < 0;
        return inside ? "提醒中" : "等待下一时段";
    }

    private static string Period(JsonObject item) =>
        $"{LocalDate(item, "startAt"):yyyy-MM-dd HH:mm}  至  {LocalDate(item, "endAt"):yyyy-MM-dd HH:mm}";

    private static string WindowLabel(string start, string end) => start == end ? "全天" :
        $"{start} – {(string.CompareOrdinal(start, end) > 0 ? "次日 " : "")}{end}";

    private static string Summary(JsonObject item) =>
        $"{AudienceLabels[AudienceIndex(item)]}  ·  {WindowLabel(item.Str("startTime"), item.Str("endTime"))}  ·  每天最多 {item.Num("maxDailyShows", 1)} 次";

    private void ShowList()
    {
        var search = new TextBox { Text = query, PlaceholderText = "搜索标题或正文" };
        var status = new ComboBox { ItemsSource = new[] { "全部状态", "已启用", "已关闭", "已结束" }, SelectedIndex = filter };
        var count = Ui.Text("", 13, false, true);
        var results = Ui.Stack();
        var add = Ui.Button("新建公告", () => Edit(null), true, "\uE710");
        var toolbar = Ui.Row(BackToDistribution(), Ui.Async("刷新", app, ReloadAsync, false, "\uE72C"));
        var filters = Ui.Card(Ui.Stack(Pair(search, Ui.Row(status, add)), count));
        Content = Ui.Page("公告管理", "向使用码用户发布提醒。已结束的公告保留在历史记录中，可复制后重新发布。", Ui.Stack(toolbar, filters, results), 880);

        void Render()
        {
            query = search.Text;
            filter = Math.Max(0, status.SelectedIndex);
            string term = query.Trim();
            var now = DateTimeOffset.Now;
            var matches = items.Where(item => item.Str("title").Contains(term, StringComparison.OrdinalIgnoreCase)
                    || item.Str("message").Contains(term, StringComparison.OrdinalIgnoreCase))
                .Where(item => filter switch {
                    1 => item.Flag("enabled") && LocalDate(item, "endAt") > now,
                    2 => !item.Flag("enabled") && LocalDate(item, "endAt") > now,
                    3 => LocalDate(item, "endAt") <= now,
                    _ => true })
                .OrderBy(item => LocalDate(item, "endAt") <= now)
                .ThenByDescending(item => item.Str("updatedAt", item.Str("startAt")), StringComparer.Ordinal).ToList();
            results.Children.Clear();
            count.Text = $"显示 {matches.Count} / {items.Count} 条公告";
            if (matches.Count == 0)
                results.Children.Add(Ui.Card(Ui.Text(items.Count == 0 ? "暂无公告。点击“新建公告”开始编写。" : "没有符合条件的公告。")));
            int shown = 0;
            void More()
            {
                int limit = Math.Min(matches.Count, shown + 20);
                while (shown < limit) results.Children.Add(ListCard(matches[shown++], now));
                if (shown < matches.Count) results.Children.Add(Ui.Button("显示更多", () => {
                    results.Children.RemoveAt(results.Children.Count - 1);
                    More();
                }));
            }
            More();
        }
        search.TextChanged += (_, _) => Render();
        status.SelectionChanged += (_, _) => Render();
        Render();
    }

    private FrameworkElement ListCard(JsonObject item, DateTimeOffset now)
    {
        string state = Phase(item, now);
        var excerpt = Ui.Text(item.Str("message"));
        excerpt.MaxLines = 3;
        excerpt.TextTrimming = TextTrimming.CharacterEllipsis;
        var buttons = Ui.Row(Ui.Button("查看", () => Preview(item, false)));
        if (state == "已结束") buttons.Children.Add(Ui.Button("复制新建", () => Edit(item, true)));
        else
        {
            buttons.Children.Add(Ui.Button("编辑", () => Edit(item)));
            bool enabled = item.Flag("enabled");
            buttons.Children.Add(Ui.Async(enabled ? "关闭" : "启用", app, async () => {
                string action = enabled ? "关闭" : "启用";
                if (!await app.ConfirmAsync($"{action}公告", $"确定{action}“{TitleOf(item)}”？\n{Summary(item)}", action)) return;
                var changed = item.DeepClone().AsObject();
                changed["enabled"] = !enabled;
                await SaveAsync(item, changed);
            }));
        }
        buttons.Children.Add(Ui.Async("删除", app, async () => {
            if (await app.ConfirmAsync("删除公告", $"确定删除“{TitleOf(item)}”？此操作无法撤销。", "删除"))
                await SaveAsync(item, null);
        }));
        int pictures = item.Arr("imageDataUrls").Count;
        return Ui.Card(Ui.Stack(Ui.Text($"{state}  ·  {Summary(item)}", 13, true), Ui.Text(TitleOf(item), 19, true),
            excerpt, Ui.Text(Period(item) + (pictures > 0 ? $"  ·  {pictures} 张配图" : ""), 13, false, true), buttons));
    }

    private void Preview(JsonObject item, bool draft)
    {
        var previous = Content;
        var text = Ui.Text(item.Str("message"), 15);
        text.IsTextSelectionEnabled = true;
        var body = Ui.Stack(Ui.Text(TitleOf(item), 20, true), text);
        foreach (string value in Pictures(item)) body.Children.Add(Picture(value, false));
        var meta = Ui.Stack(Ui.Text($"{Phase(item, DateTimeOffset.Now)}  ·  {Summary(item)}", 14, true), Ui.Text(Period(item), 13, false, true));
        if (!draft && item["createdAt"] != null && item["updatedAt"] != null)
            meta.Children.Add(Ui.Text($"创建于 {LocalDate(item, "createdAt"):g}  ·  更新于 {LocalDate(item, "updatedAt"):g}", 13, false, true));
        var back = Ui.Button(draft ? "返回编辑" : "返回列表", () => Content = previous, false, "\uE72B");
        Content = Ui.Page(draft ? "公告预览" : "公告详情", draft ? "仅供预览，尚未保存。" : "", Ui.Stack(back, meta, Ui.Card(body)), 760);
    }

    // Re-read and merge a single change: the server only accepts whole lists.
    private Task SaveAsync(JsonObject? original, JsonObject? replacement) => ExclusiveAsync(async ct =>
    {
        var current = ReadItems(await app.Api.GetAsync(Route, ct));
        ct.ThrowIfCancellationRequested();
        if (original == null) current.Insert(0, replacement!);
        else
        {
            int index = current.FindIndex(item => item.Str("id") == original.Str("id"));
            // Legacy single announcements receive a new UUID and timestamps on every GET until first saved.
            bool legacy = index < 0 && items.Count == 1 && current.Count == 1 && Equivalent(original, current[0], true);
            if (legacy)
            {
                if (!await app.ConfirmAsync("确认旧版公告", "服务器返回了内容相同、标识不同的单条公告。要将这次修改应用到它吗？", "应用")) return;
                index = 0;
            }
            else if (index < 0 || !Equivalent(original, current[index], false))
                throw new InvalidOperationException("这条公告已被其他管理员修改或删除。请返回列表刷新后重试。");
            if (replacement == null) current.RemoveAt(index);
            else current[index] = replacement;
        }
        ct.ThrowIfCancellationRequested();
        var response = await app.Api.PutAsync(Route, new { items = current }, ct);
        ct.ThrowIfCancellationRequested();
        items = ReadItems(response);
        query = "";
        filter = 0;
        ShowList();
        app.Notify(replacement == null ? "公告已删除。" : replacement.Flag("enabled") ? "公告已保存并启用。" : "公告已保存，当前未启用。");
    });

    private static bool Equivalent(JsonObject left, JsonObject right, bool legacy)
    {
        // updatedAt changes on all rows even when another announcement was modified.
        string[] ignore = legacy ? ["updatedAt", "id", "createdAt", "startAt", "endAt"] : ["updatedAt"];
        return left.Concat(right).Select(pair => pair.Key).Distinct().Except(ignore)
            .All(key => JsonNode.DeepEquals(left[key], right[key]));
    }
}
