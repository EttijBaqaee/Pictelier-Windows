using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;

namespace Pictelier;

internal sealed partial class Composer
{
    public async Task ReuseAsync(JsonObject task)
    {
        await EnsureReadyAsync();
        if (!SameAccount || busy) throw new InvalidOperationException("创作区正忙，请稍后再复用任务。");
        var ct = page is { IsCancellationRequested: false } ? page.Token : default;
        SetBusy("正在取回任务参数和参考图…");
        try
        {
            async Task<byte[]> Download(string id)
            {
                string url = task.Obj("imageUrlsById").Str(id, task.Obj("mediaUrlsById").Str(id));
                if (url.Length == 0) throw new InvalidDataException("参考图或图层已缺失，未改动原草稿。");
                return await app.Api.BytesAsync(url, ct);
            }
            if (providers.Count == 0) await LoadAsync(ct);
            var files = new List<Reference>();
            var p = task.Obj("params");
            string mask = task.Str("maskImageId");
            string target = task.Str("maskTargetImageId", task.Arr("inputImageIds").FirstOrDefault()?.ToString() ?? "");
            foreach (var node in task.Arr("inputImageIds"))
            {
                string id = node?.ToString() ?? "";
                byte[] bytes = await Download(id);
                var overlay = id == target && mask.Length != 0 ? await Download(mask) : null;
                string layer = overlay == null ? "" : p.Str("annotation_mode") == "markup" ? "markup" : "mask";
                files.Add(await ReadReferenceAsync(bytes, $"参考图 {files.Count + 1}", layer, overlay, true));
                ct.ThrowIfCancellationRequested();
            }
            if (mask.Length > 0 && files.FirstOrDefault()?.Overlay == null) throw new InvalidDataException("原任务的蒙版主图不完整，未改动原草稿。");
            if (!SameAccount) return;
            string idOfProfile = task.Str("providerProfileId");
            bool nextVideo = task.Str("taskType") == "video";
            bool canUse = providers.Any(o => o.Str("id") == idOfProfile && new ComposeRules(o, 0).Video == nextVideo);
            bool requested = app.Prefs.Flag("reuseTaskApiProfileTemporarily");
            temporaryId = requested && canUse ? idOfProfile : "";
            isVideo = nextVideo;
            references.Clear(); references.AddRange(files);
            if (isVideo)
            {
                video = (JsonObject)p.DeepClone();
                museVideo = (JsonObject)p.DeepClone();
            }
            else image = (JsonObject)p.DeepClone();
            var text = task.Str("prompt");
            if (files.Count > 0)
            {
                var pattern = task.Str("providerProfileApiMode") is "muse_images" or "muse_videos" ? @"@Image([0-9]+)" : isVideo ? @"<IMAGE_([0-9]+)>" : @"\[image ([0-9]+)\]";
                text = Regex.Replace(text, pattern, m => int.TryParse(m.Groups[1].Value, out int n) && n > 0 && n <= files.Count ? $"@图{n}" : m.Value);
            }
            changing = true;
            try { prompt.Text = text; }
            finally { changing = false; }
            RefreshOptions();
            app.Notify(requested && !canUse ? "已复用草稿，原节点不可用。请确认当前节点和参数。" : "任务已填入创作区，请确认后提交。");
        }
        finally { SetBusy(null); }
    }

    private async Task SubmitAsync()
    {
        if (sending || busy || !initialized || !SameAccount) return;
        if (selected.Str("id") == "") { app.Navigate("providers"); return; }
        if (app.Auth.Flag("submissionsPaused") || app.Auth.Obj("maintenance").Flag("active")) throw new InvalidOperationException("服务器维护中，暂不接收新任务。");
        var rules = Rules;
        if (rules.InputError(Layer) is string issue) throw new InvalidOperationException(issue);
        var text = rules.Prompt(prompt.Text);
        var files = references.ToArray();
        var layer = files.FirstOrDefault()?.Overlay;
        string layerName = Layer;
        if (rules.Muse && files.Any(r => r.Data.Length > 50_000_000 || r.Mime == "image/avif")) throw new InvalidOperationException("Muse 需要 50 MB 以内的 PNG、JPEG、WebP 或 GIF 参考图。");
        if (rules.Muse && isVideo && files.Any(r => Math.Min(r.Width, r.Height) < 16 || Math.Max(r.Width, r.Height) > 16384)) throw new InvalidOperationException("Muse 视频参考图的宽高须为 16–16,384 像素。");
        var request = isVideo ? new JsonObject() : rules.ImageParams(image, layerName == "markup");
        if (!isVideo) request["size"] = rules.Size(request.Str("size"));
        var fields = new Dictionary<string, string>
        {
            ["prompt"] = text, ["taskType"] = isVideo ? "video" : "image", ["params"] = request.ToJsonString(), ["providerProfileId"] = selected.Str("id")
        };
        if (isVideo) fields["videoParams"] = rules.VideoParams(VideoDraft).ToJsonString();
        var ct = workspace.Token;
        sending = true;
        SetBusy("正在检查创作参数…");
        try
        {
            if (layerName == "mask" && layer != null && await Task.Run(() => IsFullMaskAsync(layer)) &&
                !await app.ConfirmAsync("确认编辑整张图片？", "当前蒙版覆盖了整张图片，可能会重绘全部内容。", "继续提交")) return;
            var clean = layer == null ? null : await WithoutLayerAsync(files[0]);
            string hash = await Task.Run(() =>
            {
                var data = new JsonArray();
                foreach (var pair in fields) { data.Add(pair.Key); data.Add(pair.Value); }
                foreach (var file in files) { data.Add(file.Mime); data.Add(Digest(file.Data)); }
                if (layer != null) { data.Add(layerName); data.Add(Digest(layer)); }
                return Digest(Encoding.UTF8.GetBytes(data.ToJsonString()));
            });
            if (!pending.TryGetValue(hash, out string? key)) pending[hash] = key = Guid.NewGuid().ToString("N");
            await FlushDraftAsync();
            ct.ThrowIfCancellationRequested();
            if (!SameAccount) return;
            using var form = new MultipartFormDataContent();
            foreach (var pair in fields) form.Add(new StringContent(pair.Value, Encoding.UTF8), pair.Key);
            void FilePart(string field, byte[] bytes, string mime, string name)
            {
                var content = new ByteArrayContent(bytes);
                content.Headers.ContentType = new MediaTypeHeaderValue(mime);
                form.Add(content, field, name);
            }
            for (int i = 0; i < files.Length; i++)
            {
                var file = files[i];
                FilePart("input", file.Data, file.Mime, $"input-{i + 1}.{file.Mime.Split('/')[^1]}");
            }
            if (layer != null) FilePart(layerName, layer, "image/png", layerName + ".png");
            status.Text = "正在提交到绘坊队列…";
            try
            {
                var result = await app.Api.MultipartAsync("/api/tasks", form, key, ct);
                if (result.Obj("task").Str("id").Length == 0) throw new InvalidDataException("服务器没有返回任务编号。");
                pending.Remove(hash);
            }
            catch (ApiError e) when (e.Status is >= 400 and < 500 and not 408)
            {
                pending.Remove(hash);
                await FlushDraftAsync();
                throw;
            }
            catch (Exception e)
            {
                throw new InvalidOperationException("提交结果未确认，请先检查作品列表。原样重试会使用相同提交标识。" + e.Message, e);
            }
            if (!SameAccount) return;
            temporaryId = "";
            if (app.Prefs.Flag("clearInputAfterSubmit")) { prompt.Text = ""; references.Clear(); }
            else if (clean != null) references[0] = clean;
            RefreshOptions();
            app.RefreshGallery(newTask:true);
            app.Notify("任务已加入创作队列。");
            try { await FlushDraftAsync(); }
            catch (Exception e) { app.Notify("已提交，但草稿状态未更新：" + e.Message, true); }
        }
        finally { sending = false; SetBusy(null); }
    }
}
