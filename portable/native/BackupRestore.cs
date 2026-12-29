using System.Text.Json;
using System.Text.RegularExpressions;

namespace Pictelier;

internal sealed partial class BackupPage
{
    private readonly PasswordBox sourceSecret = new() { MaxLength = 4096, PlaceholderText = "本机备份留空" };
    private readonly ComboBox restoreMode = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel candidates = Ui.Stack();

    private FrameworkElement BuildBackup()
    {
        var export = Ui.Card(Ui.Stack(Ui.Text("服务器备份", 20, true),
            Hint("全量备份保存当前数据与媒体。增量备份首次建立基线，以后复用未变动的媒体分卷。每个批次目录都可独立恢复。"),
            Buttons(Cmd("全量备份", ct => StartBackupAsync(false, ct), true), Cmd("增量备份", ct => StartBackupAsync(true, ct)),
                Ui.Button("打开数据目录", () => app.Send("data"))),
            Hint("备份写入服务器的 backups 目录。完成后可在上方复制文件路径，请妥善保存完整批次和来源密钥。")));
        restoreMode.Items.Add("合并作品 · 保留当前设置");
        restoreMode.Items.Add("覆盖恢复 · 替换现有数据");
        restoreMode.SelectedIndex = 0;
        var note = Hint("只追加历史作品和相关使用码。新使用码默认停用，需重新授权节点。");
        restoreMode.SelectionChanged += (_, _) => note.Text = restoreMode.SelectedIndex == 0
            ? "只追加历史作品和相关使用码。新使用码默认停用，需重新授权节点。"
            : "将替换任务、媒体、使用码和设置。请先备份当前数据，暂停接单并等待队列清空。";
        var restore = Ui.Card(Ui.Stack(Ui.Text("导入备份", 20, true), Ui.Field("导入方式", restoreMode), note,
            Ui.Field("来源 APP_SECRET（可选）", sourceSecret, "仅当加密备份来自使用不同密钥的实例时填写。此项不是管理员密码。"),
            Hint("单包选择一个 ZIP；多卷请选择同一批次的 .index.json 和全部 ZIP 分包。上传期间请保持页面打开。"),
            Buttons(Cmd("选择本地备份", PickBackupAsync), Cmd("读取服务器目录", ScanAsync)), candidates));
        return Ui.Stack(export, restore);
    }

    private async Task StartBackupAsync(bool incremental, CancellationToken ct)
    {
        if (!await app.ConfirmAsync(incremental ? "开始增量备份？" : "开始全量备份？",
            "所有终端将暂时停止提交和派发新任务。执行中的任务结束后开始备份，排队任务在备份结束后继续。", "开始备份")) return;
        var state = await app.Api.PostAsync(Data + "export/start", new { incremental }, ct);
        ct.ThrowIfCancellationRequested();
        Result("");
        candidates.Children.Clear();
        SetJob(state);
        app.Notify("服务器已接收备份任务。");
    }

    private async Task ScanAsync(CancellationToken ct)
    {
        candidates.Children.Clear();
        candidates.Children.Add(Hint("正在读取服务器备份目录…"));
        JsonArray items;
        try { items = (await app.Api.GetAsync(Data + "import-candidates", ct)).Arr("items"); }
        finally { candidates.Children.Clear(); }
        ct.ThrowIfCancellationRequested();
        if (items.Count == 0) candidates.Children.Add(Hint("服务器上暂未发现可导入的备份。"));
        foreach (var file in items.OfType<JsonObject>())
        {
            string path = file.Str("filePath"), name = file.Str("fileName");
            string text = $"{LocalTime(file.Str("modifiedAt"))}   ·   {Size(Count(file, "bytes"))}";
            bool complete = path.Length > 0;
            if (file.Str("kind") == "split")
            {
                int found = file.Num("foundPartCount"), total = file.Num("partCount");
                var missing = file.Arr("missingPartNames");
                complete &= total > 0 && found == total && missing.Count == 0;
                text += $"   ·   分卷 {found} / {total}";
                if (missing.Count > 0) text += "\n缺少：" + string.Join("、", missing.Select(n => n?.ToString()));
            }
            var use = Cmd(complete ? "导入此备份" : "备份不完整", token => RestoreAsync(name, path, [], token));
            use.IsEnabled = complete;
            candidates.Children.Add(Ui.Card(Ui.Stack(Ui.Text(name, 14, true), Hint(text), use)));
        }
    }

    private async Task PickBackupAsync(CancellationToken ct)
    {
        var paths = await app.PickFilesAsync(true, ".zip", ".json");
        if (paths.Length == 0) return;
        FileInfo[] files;
        try { files = await Task.Run(() => CheckVolumes(paths, ct), ct); }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or FormatException or InvalidOperationException)
        {
            throw new InvalidDataException("无法读取备份引导文件。请选择同一批次的原始引导文件和全部分卷。", ex);
        }
        ct.ThrowIfCancellationRequested();
        var name = $"{files[0].Name} · 共 {files.Length} 个文件 · {Size(files.Sum(f => f.Length))}";
        await RestoreAsync(name, null, files, ct);
    }

    private static FileInfo[] CheckVolumes(string[] paths, CancellationToken ct)
    {
        const string prompt = "请选择单个完整 ZIP，或同一批次的 JSON 引导文件与全部 ZIP 分卷。";
        if (paths.Length > 4096) throw new InvalidDataException("本地一次最多上传 4096 个文件，请改用服务器目录导入。");
        var files = paths.Select(path => new FileInfo(path)).OrderBy(f => f.Extension, StringComparer.OrdinalIgnoreCase).ToArray();
        var zips = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        FileInfo? index = null;
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            if (file.Length == 0 || !string.Equals(file.DirectoryName, files[0].DirectoryName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(prompt);
            if (file.Extension.Equals(".json", StringComparison.OrdinalIgnoreCase) && index == null) index = file;
            else if (!file.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase) || !zips.TryAdd(file.Name, file.Length))
                throw new InvalidDataException(prompt);
        }
        if (index == null)
        {
            if (zips.Count != 1 || Regex.IsMatch(files[0].Name, @"\.part-\d+\.zip$", RegexOptions.IgnoreCase))
                throw new InvalidDataException(prompt);
            return files;
        }
        if (zips.Count == 0) throw new InvalidDataException(prompt);
        // Keep the local preflight bounded. The server checks every part's size and digest before commit.
        if (index.Length <= 8 * 1024 * 1024)
        {
            using var input = index.OpenRead();
            using var doc = JsonDocument.Parse(input);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("kind", out var kind) || kind.GetString() != "admin_split_backup_index"
                || !root.TryGetProperty("parts", out var parts) || parts.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("不是绘坊管理员分卷备份引导文件。");
            foreach (var part in parts.EnumerateArray())
            {
                string name = part.GetProperty("name").GetString() ?? "";
                if (!zips.Remove(name, out var bytes)) throw new InvalidDataException($"备份缺少分包：{name}");
                if (part.GetProperty("bytes").GetInt64() != bytes) throw new InvalidDataException($"分包大小不匹配：{name}");
            }
            if (zips.Count != 0) throw new InvalidDataException("选择了不属于该批次的分包，请重新选择。");
        }
        return files;
    }

    private async Task RestoreAsync(string name, string? archivePath, FileInfo[] files, CancellationToken ct)
    {
        bool merge = restoreMode.SelectedIndex == 0;
        if (!merge && ops.Num("queued") > 0) throw new InvalidOperationException("仍有排队任务，请先暂停接单并等待队列清空。");
        string warning = merge ? "仅追加作品与相关使用码，不覆盖本机设置。新增使用码默认停用且未授权节点。"
            : "将替换当前任务、媒体、使用码和设置，所有终端暂停写入。备份中未派发的任务会取消并退回预留额度，不会自动重发。此操作无法撤销。";
        if (!await VerifyAsync(merge ? "确认合并作品" : "确认覆盖恢复", name + "\n\n" + warning, merge ? "合并作品" : "覆盖恢复", ct)) return;
        string secret = sourceSecret.Password;
        sourceSecret.Password = "";
        string route = Data + (merge ? "merge" : "import");
        restoring = true;
        Result("正在等待服务器处理备份，请勿离开此页。");
        try
        {
            JsonNode result;
            if (archivePath != null)
            {
                object body = secret.Length > 0 ? new { archivePath, sourceSecret = secret } : new { archivePath };
                result = await app.Api.PostAsync(route + "-from-server", body, ct);
            }
            else
            {
                using var form = new MultipartFormDataContent();
                if (secret.Length > 0) form.Add(new StringContent(secret), "sourceSecret");
                using var meter = BeginTransfer("上传备份", files.Sum(f => f.Length));
                long offset = 0;
                foreach (var part in files)
                {
                    form.Add(new BackupArchiveContent(part, offset, meter), "archive", part.Name);
                    offset += part.Length;
                }
                result = await app.Api.MultipartAsync(route, form, ct: ct);
            }
            ct.ThrowIfCancellationRequested();
            if (!result.Flag("ok")) throw new InvalidDataException("服务器未确认导入结果，请核对操作日志。");
            changed = reload = true;
            candidates.Children.Clear();
            Result($"{(merge ? "合并" : "恢复")}完成 · 任务 {result.Num("importedTasks")} · 媒体 {result.Num("importedImages")} · 使用码 {result.Num("importedUsageCodes")}"
                + (merge ? $" · 跳过 {result.Num("skippedTasks")} 条任务" : $" · 节点 {result.Num("importedProviderProfiles")}"));
        }
        catch
        {
            if (!ct.IsCancellationRequested) Result("导入未获得成功确认。请先查看任务状态和操作日志，再决定是否重试。");
            throw;
        }
        finally
        {
            restoring = false;
            transfer.Children.Clear();
            transfer.Visibility = Visibility.Collapsed;
            if (!ct.IsCancellationRequested) await app.Run(() => PollAsync(ct));
        }
    }

    private ByteMeter BeginTransfer(string label, long total)
    {
        var text = Hint($"{label} · {Size(total)}");
        var bar = new ProgressBar();
        transfer.Children.Clear();
        transfer.Children.Add(text);
        transfer.Children.Add(bar);
        transfer.Visibility = Visibility.Visible;
        var dispatcher = DispatcherQueue;
        return new ByteMeter(total, amount => dispatcher.TryEnqueue(() =>
        {
            bar.Value = Math.Clamp(amount * 100d / Math.Max(total, 1), 0, 100);
            text.Text = $"{label} · {Size(amount)} / {Size(total)} · {bar.Value:0}%";
        }));
    }

    // Multipart content reports on worker threads. Coalesce UI updates.
    private sealed class ByteMeter(long total, Action<long> update) : IProgress<long>, IDisposable
    {
        private long lastTick;
        private volatile bool finished;
        public void Report(long value)
        {
            long now = Environment.TickCount64;
            if (finished || (now - lastTick < 125 && value < total)) return;
            lastTick = now;
            update(value);
        }
        public void Dispose() => finished = true;
    }
}
