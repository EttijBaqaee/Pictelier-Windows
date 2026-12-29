using System.Security.Cryptography;
using System.Text;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.DataProtection;

namespace Pictelier;

internal sealed partial class Composer
{
    private readonly SemaphoreSlim storage = new(1, 1);
    private CancellationTokenSource? debounce;
    private string DraftDir => Path.Combine(directory, "composer");
    private string DraftIndex => Path.Combine(DraftDir, "draft.dat");
    private bool Persist => app.Prefs.Flag("persistInputOnRestart", true);
    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static async Task<byte[]> UnprotectAsync(string path)
    {
        var encrypted = CryptographicBuffer.CreateFromByteArray(await File.ReadAllBytesAsync(path));
        var buffer = await new DataProtectionProvider().UnprotectAsync(encrypted);
        CryptographicBuffer.CopyToByteArray(buffer, out var data);
        return data;
    }

    private static async Task ProtectAsync(string path, byte[] data)
    {
        var buffer = await new DataProtectionProvider("LOCAL=user").ProtectAsync(CryptographicBuffer.CreateFromByteArray(data));
        CryptographicBuffer.CopyToByteArray(buffer, out var encrypted);
        string temporary = path + ".part";
        await File.WriteAllBytesAsync(temporary, encrypted);
        File.Move(temporary, path, true);
    }

    private async Task<byte[]> ReadBlobAsync(string hash)
    {
        if (hash.Length != 64 || !hash.All(char.IsAsciiHexDigit)) throw new InvalidDataException("草稿引用不正确。");
        var data = await UnprotectAsync(Path.Combine(DraftDir, hash + ".blob"));
        if (Digest(data) != hash) throw new InvalidDataException("草稿图片损坏。");
        return data;
    }

    private async Task RestoreAsync()
    {
        changing = true;
        try
        {
            if (!File.Exists(DraftIndex)) return;
            var index = JsonNode.Parse(await UnprotectAsync(DraftIndex))?.AsObject() ?? new();
            if (!SameAccount) return;
            imageId = index.Str("imageId"); videoId = index.Str("videoId"); isVideo = index.Flag("isVideo");
            image = index.Obj("image"); video = index.Obj("video"); museVideo = index.Obj("museVideo");
            foreach (var entry in index.Obj("pending"))
                if (entry.Key.Length == 64 && Guid.TryParseExact(entry.Value?.ToString(), "N", out var id)) pending[entry.Key] = id.ToString("N");
            if (!Persist) return;
            var restored = new List<Reference>();
            foreach (var item in index.Arr("references").OfType<JsonObject>().Take(20))
            {
                var data = await ReadBlobAsync(item.Str("data"));
                var overlay = item.Str("overlay") == "" ? null : await ReadBlobAsync(item.Str("overlay"));
                restored.Add(await ReadReferenceAsync(data, item.Str("name"), item.Str("layer"), overlay, true));
            }
            if (!SameAccount || !Persist) return;
            references.AddRange(restored);
            prompt.Text = index.Str("prompt");
            temporaryId = index.Str("temporaryId");
        }
        catch (Exception e) { app.Notify("无法读取上次的创作草稿：" + e.Message, true); }
        finally { changing = false; initialized = true; }
    }

    private void ScheduleSave()
    {
        if (!initialized || changing) return;
        debounce?.Cancel(); debounce?.Dispose();
        debounce = new CancellationTokenSource();
        var token = debounce.Token;
        _ = SaveLaterAsync(token);
    }

    private async Task SaveLaterAsync(CancellationToken ct)
    {
        try { await Task.Delay(500, ct); if (!ct.IsCancellationRequested) await FlushDraftAsync(); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e) { app.Notify("草稿未保存：" + e.Message, true); }
    }

    public async Task FlushDraftAsync()
    {
        debounce?.Cancel();
        if (!initialized || !SameAccount) return;
        await storage.WaitAsync();
        try
        {
            if (!SameAccount) return;
            var keys = new JsonObject();
            foreach (var pair in pending) keys[pair.Key] = pair.Value;
            var index = new JsonObject
            {
                ["imageId"] = imageId, ["videoId"] = videoId, ["isVideo"] = isVideo,
                ["image"] = image.DeepClone(), ["video"] = video.DeepClone(), ["museVideo"] = museVideo.DeepClone(), ["pending"] = keys
            };
            var snapshot = Persist ? references.ToArray() : Array.Empty<Reference>();
            if (Persist) { index["prompt"] = prompt.Text; index["temporaryId"] = temporaryId; }
            var dir = DraftDir;
            var manifest = DraftIndex;
            await Task.Run(async () =>
            {
                Directory.CreateDirectory(dir);
                var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                async Task<string> Store(byte[] bytes)
                {
                    string hash = Digest(bytes), path = Path.Combine(dir, hash + ".blob");
                    keep.Add(path);
                    if (!File.Exists(path)) await ProtectAsync(path, bytes);
                    return hash;
                }
                var items = new JsonArray();
                foreach (var r in snapshot)
                {
                    var record = new JsonObject { ["name"] = r.Name, ["data"] = await Store(r.Data), ["layer"] = r.Layer };
                    if (r.Overlay != null) record["overlay"] = await Store(r.Overlay);
                    items.Add(record);
                }
                index["references"] = items;
                await ProtectAsync(manifest, Encoding.UTF8.GetBytes(index.ToJsonString()));
                foreach (string file in Directory.EnumerateFiles(dir, "*.blob"))
                    if (!keep.Contains(file) && Path.GetFileNameWithoutExtension(file).Length == 64 && Path.GetFileNameWithoutExtension(file).All(char.IsAsciiHexDigit)) File.Delete(file);
            });
        }
        finally { storage.Release(); }
    }
}
