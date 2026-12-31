using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Pictelier;

// The injected handler never makes an external request, including on redirect.
internal static class WindowsFeedTests
{
    private const string Current = "v0.3.66.28-win.1";
    private const string Prefix = "https://github.com/" + WindowsFeed.Repository + "/releases/download/";
    private const string Next = "v0.3.66.28-win.10";
    private const string Package = "Pictelier-0.3.66.28-Windows-x64.zip";
    private const string Asset = Prefix + Next + "/" + Package;
    private const string Cdn = "https://release-assets.githubusercontent.com/github-production-release-asset/1/fixture?download=1";
    private static readonly byte[] Payload = Enumerable.Range(0, 199999).Select(i => (byte)(i % 251)).ToArray();
    private static readonly string Digest = Convert.ToHexStringLower(SHA256.HashData(Payload));

    private sealed class Handler(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Check(request.Method == HttpMethod.Get && request.Headers.Authorization is null &&
                !request.Headers.Contains("Cookie") && !request.Headers.Contains("X-Pictelier-Desktop"), "anonymous request only");
            return Task.FromResult(respond(request.RequestUri!));
        }
    }
    private sealed class Counter(Action<long> callback) : IProgress<long>
    {
        public void Report(long value) => callback(value);
    }
    private static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException("WindowsFeed: " + name);
    }
    private static async Task RejectAsync<T>(Func<Task> action, string name, string? fragment = null) where T : Exception
    {
        try { await action(); }
        catch (T e) when (fragment == null || e.Message.Contains(fragment, StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException("WindowsFeed did not reject " + name);
    }
    private static object Item(string tag, bool preview = false, bool draft = false, string? digest = null,
        string? url = null, long? size = null, string? name = null, string state = "uploaded")
    {
        string core = tag.Split('-')[0].TrimStart('v');
        string file = name ?? $"Pictelier-{core}-Windows-x64.zip";
        return new { tag_name = tag, draft, prerelease = preview, immutable = true, body = "离线测试",
            assets = new[] { new { name = file, state, digest = digest ?? "sha256:" + Digest,
                browser_download_url = url ?? Prefix + tag + "/" + file, size = size ?? Payload.Length } } };
    }
    private static WindowsFeed List(params object[] releases) => new(new Handler(uri =>
    {
        Check(uri.AbsoluteUri == "https://api.github.com/repos/EttijBaqaee/Pictelier-Windows/releases?per_page=100", "REST repository");
        return Ok(JsonSerializer.SerializeToUtf8Bytes(releases));
    }));
    private static HttpResponseMessage Ok(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
    private static HttpResponseMessage Redirect(string url)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Redirect);
        response.Headers.Location = new Uri(url, UriKind.RelativeOrAbsolute);
        return response;
    }

    internal static async Task RunAsync()
    {
        Check(File.Exists(Path.Combine(Service.Home, ".test-only")), "isolated QA directory required");
        using (var upgrade = List(Item(WindowsBuild.Tag), Item("v0.3.66.28-win.2", draft: true)))
        {
            foreach (string previous in new[] { "v0.3.66.28-win.1", "v0.3.66.28-win.2", "v0.3.66.29-win.1", "v0.3.66.30-win.1", "v0.3.66.30-win.2", "v0.3.66.30-win.3", "v0.3.66.30-win.4", "v0.3.66.30-win.5", "v0.3.66.30-win.6" })
            {
                var offer = await upgrade.LatestAsync(previous, false, default);
                Check(offer != null && offer.Tag == WindowsBuild.Tag && offer.Core == WindowsBuild.Core &&
                    offer.Revision == WindowsBuild.Revision && offer.Download.AbsoluteUri ==
                    $"{Prefix}{WindowsBuild.Tag}/Pictelier-{WindowsBuild.Core}-Windows-x64.zip", "upgrade from " + previous);
            }
            Check(await upgrade.LatestAsync(WindowsBuild.Tag, false, default) is null, "current build must not offer itself");
        }
        using var list = List(Item("v0.3.66.29-win.1", preview: true), Item("v0.3.66.28-win.2"),
            Item("v0.3.66.27-win.200"), Item("v1.0.0.0-win.1", draft: true), Item("v0.3.90.29"), Item("v0.3.66.29-win.02"),
            Item("v0.3.66.29-win.2-beta"), Item(Next), Item("v0.3.66.28-win.9"), Item(Current));
        var stable = await list.LatestAsync(Current, false, default) ?? throw new InvalidDataException("No stable release");
        Check(stable.Tag == Next && stable.Core == "0.3.66.28" && stable.Revision == 10 && !stable.Preview &&
              stable.Immutable && stable.Notes == "离线测试" && stable.Download.AbsoluteUri == Asset &&
              stable.Sha256 == Digest && stable.Size == Payload.Length, "stable release, numeric ordering and metadata");
        var preview = await list.LatestAsync(Current, true, default);
        Check(preview is { Preview: true, Core: "0.3.66.29", Revision: 1 }, "preview channel");
        Check(await list.LatestAsync(Next, false, default) is null &&
              await list.LatestAsync("v0.3.66.30-win.1", true, default) is null, "ignore equal and older releases");
        await RejectAsync<InvalidDataException>(() => list.LatestAsync("v0.3.66.28", false, default), "malformed installed version");
        foreach (var bad in new[] { Item(Next, digest: ""), Item(Next, digest: "sha256:" + new string('X',64)),
            Item(Next, name: "Pictelier-0.3.66.28-Windows-source.zip"), Item(Next, state: "new"),
            Item(Next, size: 768L*1024*1024+1), Item(Next, size: 0),
            Item(Next, url: Asset.Replace("/Pictelier-Windows/", "/pictelier/")), Item(Next, url: Asset + "?x=1") })
        {
            using var invalid = List(bad);
            await RejectAsync<InvalidDataException>(() => invalid.LatestAsync(Current, false, default), "invalid package metadata");
        }
        using (var missing = new WindowsFeed(new Handler(_ => new HttpResponseMessage(HttpStatusCode.NotFound))))
            await RejectAsync<HttpRequestException>(() => missing.LatestAsync(Current, false, default), "404", "尚未发布");
        using (var huge = new WindowsFeed(new Handler(_ => Ok(new byte[4*1024*1024+1]))))
            await RejectAsync<InvalidDataException>(() => huge.LatestAsync(Current, false, default), "metadata limit");

        var basename = "feed-" + Guid.NewGuid().ToString("N") + ".zip";
        string destination = Path.Combine(Service.Home, basename);
        void Clean() => Check(!Directory.EnumerateFiles(Service.Home, basename + "*").Any(), "failed transfer cleanup");
        Clean();
        int requests = 0, samples = 0;
        long received = 0;
        var progress = new Counter(n => { samples++; received = n; });
        using var feed = new WindowsFeed(new Handler(uri =>
        {
            requests++;
            if (uri.AbsoluteUri == Asset) return Redirect(Cdn);
            Check(uri.AbsoluteUri == Cdn, "restricted CDN redirect");
            return Ok(Payload);
        }));
        await feed.DownloadAsync(stable, destination, progress, default);
        try
        {
            Check(requests == 2 && samples >= 2 && received == Payload.Length &&
                File.ReadAllBytes(destination).SequenceEqual(Payload), "complete download and byte progress");
            await RejectAsync<IOException>(() => feed.DownloadAsync(stable, destination, progress, default), "existing destination");
            Check(File.ReadAllBytes(destination).SequenceEqual(Payload), "existing file preserved");
        }
        finally { File.Delete(destination); }
        Clean();
        await RejectAsync<InvalidDataException>(() => feed.DownloadAsync(stable with { Sha256 = new string('0',64) },
            destination, progress, default), "SHA-256 mismatch");
        Clean();
        await RejectAsync<InvalidDataException>(() => feed.DownloadAsync(stable with { Size = stable.Size - 1 },
            destination, progress, default), "length mismatch");
        using var cancelled = new CancellationTokenSource();
        await RejectAsync<OperationCanceledException>(() => feed.DownloadAsync(stable, destination,
            new Counter(_ => cancelled.Cancel()), cancelled.Token), "cancel transfer");
        Clean();
        foreach (var bad in new[] { "http://release-assets.githubusercontent.com/fixture", "https://untrusted.invalid/file",
            "https://name@release-assets.githubusercontent.com/fixture", "https://release-assets.githubusercontent.com:8443/fixture",
            "https://github.com/other/project/releases/download/test/archive.zip", "/file.zip", Cdn + "#test", Asset })
        {
            int sent = 0;
            using var wrong = new WindowsFeed(new Handler(_ => { sent++; return Redirect(bad); }));
            await RejectAsync<InvalidDataException>(() => wrong.DownloadAsync(stable, destination, progress, default), "invalid redirect or loop");
            Check(sent == (bad == Asset ? 4 : 1), "no untrusted follow-up request");
        }
        Clean();
    }
}
