using System.Buffers;
using System.Net;
using System.Net.Http.Headers;

namespace Pictelier;

// Open only the current volume, even if a multipart request contains thousands of files.
internal sealed class BackupArchiveContent : HttpContent
{
    private readonly FileInfo part;
    private readonly long size, offset;
    private readonly IProgress<long> progress;

    public BackupArchiveContent(FileInfo part, long offset, IProgress<long> progress)
    {
        this.part = part;
        this.offset = offset;
        size = part.Length;
        this.progress = progress;
        Headers.ContentType = new MediaTypeHeaderValue(part.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)
            ? "application/zip" : "application/json");
    }

    protected override bool TryComputeLength(out long length) { length = size; return true; }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        => SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
    {
        await using var input = new FileStream(part.FullName, FileMode.Open, FileAccess.Read, FileShare.Read,
            8192, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (input.Length != size) throw new IOException($"分包大小已变化：{part.Name}");
        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            long sent = 0;
            while (sent < size)
            {
                int n = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, size - sent)), ct).ConfigureAwait(false);
                if (n == 0) throw new EndOfStreamException($"未能完整读取 {part.Name}");
                await stream.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                sent += n;
                progress.Report(offset + sent);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }
}
