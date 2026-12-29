using Microsoft.UI.Xaml.Media;

namespace Pictelier;

internal sealed partial class ReminderAdmin
{
    private const int PictureLimit = 16;
    private const int FileLimit = 12 * 1024 * 1024;

    private static List<string> Pictures(JsonObject? item) => item.Arr("imageDataUrls").Select(n => n?.ToString() ?? "")
        .Append(item.Str("imageDataUrl")).Select(value => value.Trim()).Where(value => value.Length > 0).Distinct().ToList();

    private static bool IsExternal(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0 && uri.Host.Length > 0;

    private static bool IsMedia(string value)
    {
        if (!value.StartsWith('/') || value.StartsWith("//", StringComparison.Ordinal) || value.Contains('\\')) return false;
        string path = value.Split('?', '#')[0];
        return path.Contains("/media/", StringComparison.Ordinal) && !Uri.UnescapeDataString(path).Split('/').Any(part => part is "." or "..");
    }

    private FrameworkElement Picture(string value, bool small)
    {
        if (IsExternal(value))
        {
            var link = Ui.Text(value, 13, false, true);
            link.IsTextSelectionEnabled = true;
            return Ui.Stack(Ui.Text("外部图片未加载", 13, true), link, Ui.Button("复制地址", () => app.Copy(value)));
        }
        var image = new Image { Stretch = Stretch.Uniform, MaxHeight = small ? 160 : 440 };
        var note = Ui.Text("正在读取配图…", 13, false, true);
        var frame = Ui.Stack(image, note);
        frame.Loaded += async (_, _) => {
            if (image.Source != null || lifetime.IsCancellationRequested) return;
            try
            {
                byte[] bytes;
                if (value.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase) && value.Contains(";base64,", StringComparison.OrdinalIgnoreCase))
                    bytes = Convert.FromBase64String(value[(value.IndexOf(',') + 1)..]);
                else if (IsMedia(value)) bytes = await app.Api.BytesAsync(value, lifetime.Token);
                else throw new InvalidDataException();
                if (lifetime.IsCancellationRequested || !frame.IsLoaded) return;
                image.Source = await Ui.BitmapAsync(bytes, small ? 360 : 1000);
                note.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { note.Text = "暂时无法预览这张图片。"; }
        };
        return frame;
    }

    private static string MediaType(byte[] bytes)
    {
        var span = bytes.AsSpan();
        if (span.Length >= 8 && span[0] == 0x89 && span[1..].StartsWith("PNG\r\n\u001a\n"u8)) return "png";
        if (span.Length >= 3 && span[0] == 0xff && span[1] == 0xd8 && span[2] == 0xff) return "jpeg";
        if (span.StartsWith("GIF87a"u8) || span.StartsWith("GIF89a"u8)) return "gif";
        if (span.Length >= 12 && span.StartsWith("RIFF"u8) && span[8..].StartsWith("WEBP"u8)) return "webp";
        if (span.Length >= 12 && (span[4..].StartsWith("ftypavif"u8) || span[4..].StartsWith("ftypavis"u8))) return "avif";
        throw new InvalidDataException("请选择有效的 PNG、JPEG、GIF、WebP 或 AVIF 图片。");
    }

    private FrameworkElement PictureEditor(List<string> pictures, out Action applyLinks)
    {
        var urls = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 72, MaxHeight = 180,
            PlaceholderText = "每行一个 HTTP(S) 图片地址或本站 /media/ 路径" };
        var heading = Ui.Text("", 18, true);
        var rows = Ui.Stack();
        void Render()
        {
            heading.Text = $"公告配图  ·  {pictures.Count} / {PictureLimit}";
            rows.Children.Clear();
            for (int i = 0; i < pictures.Count; i++)
            {
                int index = i;
                void Move(int delta)
                {
                    int other = index + delta;
                    (pictures[index], pictures[other]) = (pictures[other], pictures[index]);
                    Render();
                }
                var up = Ui.Button("上移", () => Move(-1));
                var down = Ui.Button("下移", () => Move(1));
                up.IsEnabled = i > 0;
                down.IsEnabled = i < pictures.Count - 1;
                var remove = Ui.Button("移除", () => { pictures.RemoveAt(index); Render(); });
                var actions = Ui.Stack(Ui.Text(index == 0 ? "第 1 张 · 首图" : $"第 {i + 1} 张", 13, true), Ui.Row(up, down, remove));
                rows.Children.Add(Pair(Picture(pictures[i], true), actions));
            }
        }
        void AddLinks()
        {
            var links = urls.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (links.Length == 0) return;
            foreach (var link in links)
                if (!IsExternal(link) && !IsMedia(link)) throw new InvalidOperationException("配图地址无效。请每行输入一个 HTTP(S) 地址或本站媒体路径。");
            var additions = links.Except(pictures).ToList();
            if (pictures.Count + additions.Count > PictureLimit) throw new InvalidOperationException("每条公告最多可添加 16 张图片。");
            pictures.AddRange(additions);
            urls.Text = "";
            Render();
        }
        applyLinks = AddLinks;
        async Task Import(CancellationToken ct)
        {
            string[] files = await app.PickFilesAsync(true, ".png", ".jpg", ".jpeg", ".gif", ".webp", ".avif");
            if (files.Length == 0) return;
            if (files.Length + pictures.Count > PictureLimit) throw new InvalidOperationException($"还可以添加 {PictureLimit - pictures.Count} 张图片。");
            var imported = new List<string>();
            long total = pictures.Where(v => v.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)).Sum(v => (long)v.Length * 3 / 4);
            foreach (string file in files)
            {
                ct.ThrowIfCancellationRequested();
                await using var stream = File.OpenRead(file);
                if (stream.Length is <= 0 or > FileLimit) throw new InvalidDataException($"{Path.GetFileName(file)} 为空或超过 12 MB。");
                if ((total += stream.Length) > 32L * 1024 * 1024) throw new InvalidDataException("本地配图合计不能超过 32 MB，请先压缩图片。");
                var bytes = new byte[(int)stream.Length];
                await stream.ReadExactlyAsync(bytes, ct);
                string mime = MediaType(bytes);
                try { await Ui.BitmapAsync(bytes, 160); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { throw new InvalidDataException($"无法解码 {Path.GetFileName(file)}，请确认图片有效且系统支持该格式。", ex); }
                imported.Add($"data:image/{mime};base64,{Convert.ToBase64String(bytes)}");
            }
            ct.ThrowIfCancellationRequested();
            pictures.AddRange(imported.Except(pictures).ToArray());
            Render();
        }
        Render();
        var buttons = Ui.Row(Ui.Async("导入本地图片", app, () => ExclusiveAsync(Import), false, "\uE8B9"),
            Ui.Async("添加链接", app, () => { AddLinks(); return Task.CompletedTask; }));
        return Ui.Card(Ui.Stack(heading, Ui.Text("本地图片随公告保存，单张最多 12 MB，合计最多 32 MB。仅预览本站及本地图片，外部地址不会自动加载。", 13, false, true),
            Ui.Field("图片链接（可选）", urls), buttons, rows));
    }
}
