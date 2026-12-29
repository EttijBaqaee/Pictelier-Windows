using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Pictelier;

internal sealed record WindowsRelease(string Tag, string Core, int Revision, bool Preview,
    string Notes, long Size, string Sha256, Uri Download, bool Immutable);

// Independent of the desktop session, local Web service and model credentials.
internal sealed class WindowsFeed : IDisposable
{
    public const string Repository = "EttijBaqaee/Pictelier-Windows";
    public const string ProjectUrl = "https://github.com/" + Repository;
    private const string Releases = "https://api.github.com/repos/" + Repository + "/releases?per_page=100";
    private const string Assets = ProjectUrl + "/releases/download/";
    private const string Cdn = "release-assets.githubusercontent.com";
    private const int MetadataLimit = 4 * 1024 * 1024;
    private const long PackageLimit = 768L * 1024 * 1024;
    private static readonly Regex VersionTag = new(
        @"\Av((?:0|[1-9][0-9]{0,9})(?:\.(?:0|[1-9][0-9]{0,9})){3})-win\.([1-9][0-9]{0,9})\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private readonly HttpClient client;

    public WindowsFeed() : this(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, Credentials = null, UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(12), PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        AutomaticDecompression = DecompressionMethods.None, MaxResponseHeadersLength = 64
    }) { }

    internal WindowsFeed(HttpMessageHandler handler)
    {
        client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Pictelier-Windows/1.0");
    }

    public void Dispose() => client.Dispose();

    private static (Version Core, int Revision)? Parse(string tag)
    {
        if (string.IsNullOrEmpty(tag) || tag.Length > 60) return null;
        var match = VersionTag.Match(tag);
        if (!match.Success || !Version.TryParse(match.Groups[1].Value, out var core) ||
            core.Major > 65535 || core.Minor > 65535 || core.Build > 65535 || core.Revision > 65535 ||
            !int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int revision)) return null;
        return (core, revision);
    }

    private static string Text(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? "" : "";
    private static string FileName(string core) => "Pictelier-" + core + "-Windows-x64.zip";
    private static bool IsPackage(string url, string tag, string core) =>
        url.StartsWith(Assets, StringComparison.OrdinalIgnoreCase) && url[Assets.Length..] == tag + "/" + FileName(core);
    private static bool IsDigest(string hex) => hex.Length == 64 && hex.All(char.IsAsciiHexDigit);

    private static WindowsRelease? SelectRelease(JsonElement releases, (Version Core, int Revision) installed, bool previews)
    {
        if (releases.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Windows 更新列表格式不正确。");
        var best = installed;
        JsonElement selected = default;
        foreach (var release in releases.EnumerateArray())
        {
            if (release.ValueKind != JsonValueKind.Object || !release.TryGetProperty("draft", out var draft) ||
                draft.ValueKind != JsonValueKind.False || !release.TryGetProperty("prerelease", out var preview) ||
                preview.ValueKind is not (JsonValueKind.False or JsonValueKind.True) || (!previews && preview.GetBoolean())) continue;
            if (Parse(Text(release, "tag_name")) is not { } version || version.CompareTo(best) <= 0) continue;
            best = version;
            selected = release;
        }
        if (selected.ValueKind == JsonValueKind.Undefined) return null;

        // Do not silently fall back to another release if the newest one is incomplete.
        string core = best.Core.ToString(4), tag = Text(selected, "tag_name");
        if (!selected.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Windows 新版本还没有可用的发布文件。");
        var matches = assets.EnumerateArray().Where(a => Text(a, "name") == FileName(core)).Take(2).ToArray();
        if (matches.Length != 1 || Text(matches[0], "state") != "uploaded")
            throw new InvalidDataException("Windows x64 安装包缺失、重复或尚未上传完成。");
        var asset = matches[0];
        string digest = Text(asset, "digest"), url = Text(asset, "browser_download_url");
        if (!digest.StartsWith("sha256:", StringComparison.Ordinal) || !IsDigest(digest[7..]))
            throw new InvalidDataException("GitHub 未提供有效的 SHA-256 摘要，已拒绝更新。");
        if (!IsPackage(url, tag, core)) throw new InvalidDataException("Windows 安装包来源不匹配，已拒绝更新。");
        if (!asset.TryGetProperty("size", out var length) || length.ValueKind != JsonValueKind.Number ||
            !length.TryGetInt64(out long size) || size is <= 0 or > PackageLimit)
            throw new InvalidDataException("安装包大小无效或超过 768 MiB。");
        string notes = Text(selected, "body").Trim();
        if (notes.Length > 4000) notes = notes[..(char.IsHighSurrogate(notes[3999]) ? 3999 : 4000)] + "…";
        return new WindowsRelease(tag, core, best.Revision, selected.GetProperty("prerelease").GetBoolean(), notes,
            size, digest[7..].ToLowerInvariant(), new Uri(url), selected.TryGetProperty("immutable", out var flag) && flag.ValueKind == JsonValueKind.True);
    }

    private static void CheckStatus(HttpResponseMessage response, bool metadata)
    {
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new HttpRequestException(metadata ? "Windows 更新仓库尚未公开或尚未发布版本。" : "此版本的安装包已不可用，请重新检查更新。");
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            throw new HttpRequestException("GitHub 暂时限制了请求，请稍后再试。");
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentEncoding.Count != 0)
            throw new HttpRequestException($"无法取得 Windows 更新，HTTP {(int)response.StatusCode}。");
    }

    public async Task<WindowsRelease?> LatestAsync(string currentTag, bool includePreview, CancellationToken ct)
    {
        var installed = Parse(currentTag) ?? throw new InvalidDataException("当前 Windows 版本标记无效。");
        using var ttl = CancellationTokenSource.CreateLinkedTokenSource(ct);
        ttl.CancelAfter(TimeSpan.FromSeconds(25));
        using var request = new HttpRequestMessage(HttpMethod.Get, Releases);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ttl.Token).ConfigureAwait(false);
        CheckStatus(response, true);
        if (response.Content.Headers.ContentLength > MetadataLimit) throw new InvalidDataException("Windows 更新列表过大。");
        await using var stream = await response.Content.ReadAsStreamAsync(ttl.Token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var block = new byte[32768];
        int n;
        while ((n = await stream.ReadAsync(block, ttl.Token).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + n > MetadataLimit) throw new InvalidDataException("Windows 更新列表过大。");
            buffer.Write(block, 0, n);
        }
        if (response.Content.Headers.ContentLength is long length && buffer.Length != length)
            throw new InvalidDataException("下载的更新列表不完整。");
        using var json = JsonDocument.Parse(buffer.GetBuffer().AsMemory(0, (int)buffer.Length),
            new JsonDocumentOptions { MaxDepth = 32, AllowDuplicateProperties = false });
        return SelectRelease(json.RootElement, installed, includePreview);
    }

    private async Task<HttpResponseMessage> OpenPackageAsync(WindowsRelease release, CancellationToken ct)
    {
        Uri url = release.Download;
        for (int hops = 0; ; hops++)
        {
            var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)) return response;
            using (response)
            {
                Uri? next = response.Headers.Location;
                if (hops >= 3 || next is not { IsAbsoluteUri: true } || next.Scheme != Uri.UriSchemeHttps || !next.IsDefaultPort ||
                    next.UserInfo.Length > 0 || next.Fragment.Length > 0 || next.OriginalString.Contains('\\') ||
                    !(IsPackage(next.OriginalString, release.Tag, release.Core) ||
                      (next.Host == Cdn && next.OriginalString.StartsWith("https://" + Cdn + "/", StringComparison.OrdinalIgnoreCase))))
                    throw new InvalidDataException("安装包跳转地址不受信任或跳转次数过多。");
                url = next;
            }
        }
    }

    public async Task DownloadAsync(WindowsRelease release, string destination, IProgress<long> bytes, CancellationToken ct)
    {
        if (Parse(release.Tag) is not { } v || v.Core.ToString(4) != release.Core || v.Revision != release.Revision ||
            !IsPackage(release.Download.OriginalString, release.Tag, release.Core) || !IsDigest(release.Sha256) ||
            release.Size is <= 0 or > PackageLimit) throw new InvalidDataException("Windows 安装包信息无效。");
        using var ttl = CancellationTokenSource.CreateLinkedTokenSource(ct);
        ttl.CancelAfter(TimeSpan.FromMinutes(4.5));
        using var response = await OpenPackageAsync(release, ttl.Token).ConfigureAwait(false);
        CheckStatus(response, false);
        if (response.Content.Headers.ContentLength is long length && length != release.Size)
            throw new InvalidDataException("安装包大小与发布记录不符。");
        await using var stream = await response.Content.ReadAsStreamAsync(ttl.Token).ConfigureAwait(false);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        string target = Path.GetFullPath(destination);
        string partial = target + "." + Guid.NewGuid().ToString("N") + ".part";
        bool owned = false;
        try
        {
            await using (var file = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                owned = true;
                var block = new byte[131072];
                long total = 0;
                int n;
                while ((n = await stream.ReadAsync(block, ttl.Token).ConfigureAwait(false)) > 0)
                {
                    total += n;
                    if (total > release.Size) throw new InvalidDataException("下载内容超过安装包声明大小。");
                    hash.AppendData(block, 0, n);
                    await file.WriteAsync(block.AsMemory(0, n), ttl.Token).ConfigureAwait(false);
                    bytes.Report(total);
                }
                if (total != release.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("安装包不完整或 SHA-256 校验失败，已停止更新。");
                await file.FlushAsync(ttl.Token).ConfigureAwait(false);
            }
            ttl.Token.ThrowIfCancellationRequested();
            File.Move(partial, target, overwrite: false);
            owned = false;
        }
        finally { if (owned) File.Delete(partial); }
    }
}
