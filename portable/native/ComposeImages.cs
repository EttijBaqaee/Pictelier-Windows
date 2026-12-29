using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;

namespace Pictelier;

internal sealed partial class Composer
{
    private sealed class Reference(string name, byte[] bytes, string mime, BitmapImage preview, string layer, byte[]? overlay, int width, int height)
    {
        public readonly string Name = name, Mime = mime, Layer = layer;
        public readonly byte[] Data = bytes;
        public readonly byte[]? Overlay = overlay;
        public readonly BitmapImage Preview = preview;
        public readonly int Width = width, Height = height;
        public readonly string Id = Guid.NewGuid().ToString("N");
    }

    private static async Task<Reference> ReadReferenceAsync(byte[] bytes, string name, string layer = "", byte[]? overlay = null, bool preserve = false)
    {
        if (bytes.Length is 0 or > 134217728) throw new InvalidDataException("参考图为空或超过 128 MB。");
        if (overlay != null && (layer is not ("mask" or "markup") || overlay.Length is 0 or > 52428800)) throw new InvalidDataException("蒙版或标注无效，图层不能超过 50 MB。");
        if (overlay == null) layer = "";
        var source = await Task.Run(() => PrepareAsync(bytes, preserve || overlay != null));
        byte[] display = overlay == null ? source.Data : await ImageEditor.PreviewAsync(source.Data, overlay, layer);
        var preview = await Ui.BitmapAsync(display, Math.Max(1, (int)(120d * source.W / Math.Max(source.W, source.H))));
        return new Reference(name, source.Data, source.Mime, preview, layer, overlay, source.W, source.H);
    }

    private static async Task<(byte[] Data, string Mime, int W, int H)> PrepareAsync(byte[] data, bool preserve)
    {
        using var input = new MemoryStream(data, false);
        using var stream = input.AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        int w = checked((int)decoder.OrientedPixelWidth), h = checked((int)decoder.OrientedPixelHeight);
        if (w < 1 || h < 1 || (long)w * h > 160_000_000) throw new InvalidDataException("参考图尺寸无效或过大。");
        string mime = decoder.DecoderInformation.MimeTypes.FirstOrDefault() ?? "";
        bool direct = mime is "image/png" or "image/jpeg" or "image/webp" or "image/gif" or "image/avif";
        if (direct && (preserve || (Math.Max(w, h) <= 3840 && data.Length <= 2 * 1024 * 1024))) return (data, mime, w, h);
        int longest = Math.Max(w, h);
        int edge = preserve ? longest : Math.Min(3840, longest);
        while (true)
        {
            double scale = (double)edge / longest;
            int width = Math.Max(1, (int)(w * scale)), height = Math.Max(1, (int)(h * scale));
            var transform = new BitmapTransform
            {
                ScaledWidth = (uint)Math.Max(1, (int)(decoder.PixelWidth * scale)),
                ScaledHeight = (uint)Math.Max(1, (int)(decoder.PixelHeight * scale)), InterpolationMode = BitmapInterpolationMode.Fant
            };
            var decoded = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
            var pixels = decoded.DetachPixelData();
            if (pixels.Length != (long)width * height * 4) throw new InvalidDataException("无法解析参考图方向或尺寸。");
            bool alpha = false;
            for (int i = 3; i < pixels.Length; i += 4) if (pixels[i] != 255) { alpha = true; break; }
            bool png = alpha || preserve || (data.Length <= 2 * 1024 * 1024 && mime != "image/jpeg");
            byte[] encoded = [];
            foreach (float quality in png ? new[] { 1f } : new[] { .92f, .82f, .72f })
            {
                using var output = new MemoryStream();
                using var target = output.AsRandomAccessStream();
                var encoder = png ? await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, target) :
                    await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, target, new BitmapPropertySet
                    {
                        ["ImageQuality"] = new BitmapTypedValue(quality, Windows.Foundation.PropertyType.Single)
                    });
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, png ? BitmapAlphaMode.Premultiplied : BitmapAlphaMode.Ignore,
                    (uint)width, (uint)height, 96, 96, pixels);
                await encoder.FlushAsync();
                encoded = output.ToArray();
                if (encoded.Length <= 2 * 1024 * 1024 || preserve) break;
            }
            if (preserve || edge <= 1024 || encoded.Length <= 2 * 1024 * 1024)
                return (encoded, png ? "image/png" : "image/jpeg", width, height);
            edge = Math.Max(1024, (int)(edge * 0.9));
        }
    }

    private static async Task<bool> IsFullMaskAsync(byte[] data)
    {
        using var input = new MemoryStream(data, false);
        using var stream = input.AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var result = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        var pixels = result.DetachPixelData();
        bool any = false, full = true;
        for (int i = 3; i < pixels.Length; i += 4) { any |= pixels[i] != 255; full &= pixels[i] == 0; }
        if (!any) throw new InvalidDataException("蒙版没有涂抹区域，请重新绘制。");
        return full;
    }
}
