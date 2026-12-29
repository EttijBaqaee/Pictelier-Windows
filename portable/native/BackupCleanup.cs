namespace Pictelier;

internal sealed partial class BackupPage
{
    private sealed record CleanupItem(string Id, string Label, string Search, long Tasks, long Images, long Videos, long Bytes);
    private readonly ComboBox cleanupKind = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox search = new();
    private readonly StackPanel cleanupRows = Ui.Stack();
    private readonly TextBlock matches = Hint(""), selection = Ui.Text("", 14, true), cleanupNote = Hint("");
    private readonly HashSet<string> selectedIds = new(StringComparer.Ordinal);
    private CleanupItem[] cleanupItems = [], filtered = [];
    private readonly Button removeSelected = new() { Content = "清理所选任务与媒体", IsEnabled = false };
    private int cleanupPage;
    private const int PageSize = 20;
    private bool ByCode => cleanupKind.SelectedIndex == 0;

    private FrameworkElement BuildCleanup()
    {
        cleanupKind.Items.Add("按使用码清理");
        cleanupKind.Items.Add("按管理员任务清理");
        cleanupKind.SelectedIndex = 0;
        cleanupKind.SelectionChanged += (_, _) =>
        {
            selectedIds.Clear();
            cleanupItems = [];
            search.Text = "";
            FilterCleanup();
            _ = app.Run(() => ExecuteAsync(LoadCleanupAsync));
        };
        search.TextChanged += (_, _) => FilterCleanup();
        var all = Ui.Button("全选筛选结果", () => { selectedIds.UnionWith(filtered.Select(item => item.Id)); RenderCleanup(); });
        var none = Ui.Button("取消筛选结果", () => { selectedIds.ExceptWith(filtered.Select(item => item.Id)); RenderCleanup(); });
        var clear = Ui.Button("清空选择", () => { selectedIds.Clear(); RenderCleanup(); });
        removeSelected.Click += (_, _) => _ = app.Run(() => ExecuteAsync(CleanSelectedAsync));
        var targeted = Ui.Card(Ui.Stack(Ui.Text("定向清理", 20, true), cleanupKind, cleanupNote, search,
            matches, Buttons(all, none, clear), cleanupRows, selection, removeSelected));

        var scope = new ComboBox { PlaceholderText = "请选择要清空的范围", HorizontalAlignment = HorizontalAlignment.Stretch };
        (string mode, string label, string message)[] choices =
        [
            ("usage_code_tasks_only", "全部使用码任务与媒体", "删除全部使用码用户提交的任务和媒体文件。保留管理员任务、使用码、配额、活动日志和设置。"),
            ("admin_tasks_only", "全部管理员任务与媒体", "删除所有管理员任务和媒体文件，包括未列入候选清单的旧任务。保留使用码任务和设置。"),
            ("tasks", "全部任务与媒体", "删除所有人的任务、事件记录及对应的参考图、遮罩、图片、视频和缩略图。保留使用码与运行配置。"),
            ("all", "重置服务器全部运行数据", "删除所有任务与媒体、使用码、配额记录、API 节点及密钥、运行设置和登录会话。所有终端均需重新登录。")
        ];
        foreach (var choice in choices) scope.Items.Add(choice.label);
        var explanation = Hint("不受上方筛选与勾选限制。请先创建一份可恢复的完整备份。");
        var reset = Cmd("核对范围并清空", async ct =>
        {
            if (scope.SelectedIndex < 0) return;
            var option = choices[scope.SelectedIndex];
            if (!await VerifyAsync(option.label, option.message + "\n\n此操作无法撤销，也不能在执行中停止。请确认已备份。", "确认清空", ct)) return;
            await SubmitResetAsync(new { mode = option.mode }, ct);
            scope.SelectedIndex = -1;
        });
        reset.IsEnabled = false;
        scope.SelectionChanged += (_, _) =>
        {
            reset.IsEnabled = scope.SelectedIndex >= 0;
            explanation.Text = scope.SelectedIndex < 0 ? "不受上方筛选与勾选限制。请先创建一份可恢复的完整备份。"
                : choices[scope.SelectedIndex].message + " 此操作无法撤销。";
        };
        return Ui.Stack(targeted, Ui.Card(Ui.Stack(Ui.Text("批量清空与重置", 20, true),
            Hint("以下操作针对完整范围，不受定向清理列表限制。"), scope, explanation, reset)));
    }

    private async Task LoadCleanupAsync(CancellationToken ct)
    {
        bool codes = ByCode;
        search.PlaceholderText = codes ? "搜索使用码别名、码值或分组" : "搜索提示词、节点、类型或任务编号";
        cleanupNote.Text = codes ? "只清理所选使用码的任务和媒体，保留使用码、配额及活动日志。搜索不会取消已有选择。"
            : "列出最近 1,000 条管理员任务。仅清理勾选项，不影响使用码任务。搜索不会取消已有选择。";
        var data = await app.Api.GetAsync(codes ? "/api/admin/usage-codes" : Data + "admin-task-cleanup-candidates", ct);
        ct.ThrowIfCancellationRequested();
        if (codes != ByCode) return;
        cleanupItems = data.Arr("items").OfType<JsonObject>().Where(item => !string.IsNullOrWhiteSpace(item.Str("id"))).Select(item =>
        {
            string id = item.Str("id"), brief = id[..Math.Min(8, id.Length)];
            long bytes = Count(item, "taskMediaBytes");
            if (codes)
            {
                string name = item.Str("name");
                if (string.IsNullOrWhiteSpace(name)) name = "未命名使用码";
                string tier = item.Str("userTier") == "paid" ? "付费" : "免费";
                return new CleanupItem(id, $"{name} · {tier} · {brief}", $"{name} {tier} {id} {item.Str("code")}", Count(item, "taskCount"),
                    Count(item, "artifactImageCount"), Count(item, "artifactVideoCount"), bytes);
            }
            string prompt = item.Str("prompt").ReplaceLineEndings(" ");
            string kind = item.Str("taskType") == "video" ? "视频" : "图片";
            string metadata = $"{LocalTime(item.Str("createdAt"))} · {kind} · {item.Str("providerProfileLabel")} · {brief}";
            return new CleanupItem(id, metadata + "\n" + (prompt.Length > 130 ? prompt[..130] + "…" : prompt),
                $"{metadata} {prompt} {item.Str("taskType")} {id}", 1, Count(item, "outputImageCount"), Count(item, "outputVideoCount"), bytes);
        }).ToArray();
        selectedIds.IntersectWith(cleanupItems.Select(item => item.Id));
        FilterCleanup();
    }

    private void FilterCleanup()
    {
        string text = search.Text.Trim();
        filtered = text.Length == 0 ? cleanupItems : cleanupItems.Where(item => item.Search.Contains(text, StringComparison.OrdinalIgnoreCase)).ToArray();
        cleanupPage = 0;
        RenderCleanup();
    }

    private void RenderCleanup()
    {
        cleanupRows.Children.Clear();
        int pages = Math.Max(1, (filtered.Length + PageSize - 1) / PageSize);
        cleanupPage = Math.Clamp(cleanupPage, 0, pages - 1);
        matches.Text = $"匹配 {filtered.Length:N0} / {cleanupItems.Length:N0} 项    ·    第 {cleanupPage + 1} / {pages} 页";
        var list = Ui.Stack();
        foreach (var item in filtered.Skip(cleanupPage * PageSize).Take(PageSize))
        {
            var info = Hint($"任务 {item.Tasks:N0} · 图片 {item.Images:N0} · 视频 {item.Videos:N0} · {Size(item.Bytes)}");
            var check = new CheckBox { IsChecked = selectedIds.Contains(item.Id), Content = Ui.Stack(Ui.Text(item.Label), info),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            check.Click += (_, _) =>
            {
                if (check.IsChecked == true) selectedIds.Add(item.Id); else selectedIds.Remove(item.Id);
                UpdateSelection();
            };
            list.Children.Add(check);
        }
        if (filtered.Length == 0) list.Children.Add(Hint("没有匹配的项目。"));
        cleanupRows.Children.Add(Bounded(list, 330));
        if (pages > 1)
        {
            var prev = Ui.Button("上一页", () => { cleanupPage--; RenderCleanup(); });
            var next = Ui.Button("下一页", () => { cleanupPage++; RenderCleanup(); });
            prev.IsEnabled = cleanupPage > 0;
            next.IsEnabled = cleanupPage + 1 < pages;
            cleanupRows.Children.Add(Buttons(prev, next));
        }
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        var items = cleanupItems.Where(i => selectedIds.Contains(i.Id)).ToArray();
        removeSelected.IsEnabled = items.Length > 0;
        int hidden = items.Length - filtered.Count(i => selectedIds.Contains(i.Id));
        selection.Text = items.Length == 0 ? "尚未选择清理对象" :
            $"已选 {items.Length:N0} 个{(ByCode ? "使用码" : "任务")}" + (hidden > 0 ? $"（另有 {hidden} 项不在筛选结果内，已计入）" : "")
            + $"\n任务 {items.Sum(i => i.Tasks):N0} · 图片 {items.Sum(i => i.Images):N0} · 视频 {items.Sum(i => i.Videos):N0} · {Size(items.Sum(i => i.Bytes))}";
    }

    private async Task CleanSelectedAsync(CancellationToken ct)
    {
        var items = cleanupItems.Where(i => selectedIds.Contains(i.Id)).ToArray();
        var ids = items.Select(i => i.Id).Distinct().ToArray();
        // The server interprets omitted or whitespace-only IDs as the entire owner class.
        if (ids.Length == 0 || ids.Length != selectedIds.Count || ids.Any(string.IsNullOrWhiteSpace))
            throw new InvalidOperationException("选择列表无效，请刷新并重新选择。");
        bool codes = ByCode;
        string targets = string.Join("\n", items.Take(4).Select(i => i.Label.Split('\n')[0])) + (items.Length > 4 ? "\n…" : "");
        string warning = codes ? "将删除所选使用码的全部任务和媒体，保留使用码及配额。" : "仅删除所选管理员任务和媒体。";
        if (!await VerifyAsync(codes ? "清理所选使用码产物" : "清理所选管理员任务",
            $"{selection.Text}\n{targets}\n\n{warning}此操作无法撤销。", "确认清理", ct)) return;
        object body = codes ? new { mode = "usage_code_tasks_only", usageCodeIds = ids } : new { mode = "admin_tasks_only", taskIds = ids };
        await SubmitResetAsync(body, ct);
    }

    private async Task SubmitResetAsync(object body, CancellationToken ct)
    {
        var state = await app.Api.PostAsync(Data + "reset", body, ct);
        ct.ThrowIfCancellationRequested();
        selectedIds.Clear();
        cleanupItems = [];
        FilterCleanup();
        InvalidatePreview();
        Result("");
        SetJob(state);
        if (!state.Flag("active")) changed = reload = true;
        app.Notify("已提交清理任务，请在页首查看进度。");
    }
}
