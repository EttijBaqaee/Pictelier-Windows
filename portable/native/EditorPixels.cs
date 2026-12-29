using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;

namespace Pictelier;

// All raster buffers use premultiplied BGRA8 for WIC, GDI+ and WriteableBitmap.
internal sealed record EditorPixels(int Width, int Height, byte[] Bytes)
{
    public EditorPixels(int width, int height) : this(width, height, new byte[checked(width * height * 4)]) { }

    public static async Task<EditorPixels> DecodeAsync(byte[] data, bool markup = false, CancellationToken ct = default)
    {
        using var input = new MemoryStream(data, writable: false);
        using var stream = input.AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        ct.ThrowIfCancellationRequested();
        long w = decoder.OrientedPixelWidth, h = decoder.OrientedPixelHeight;
        if (w is < 1 or > 65535 || h is < 1 or > 65535 || w * h > 33_554_432)
            throw new InvalidDataException("图片尺寸过大，请使用不超过 33,554,432 像素的图片。");
        if (markup && w * h > 16_777_216)
            throw new InvalidDataException("标注主图不能超过 16,777,216 像素。");
        var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            new BitmapTransform(), ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
        ct.ThrowIfCancellationRequested();
        var bytes = pixels.DetachPixelData();
        if (bytes.Length != w * h * 4) throw new InvalidDataException("图片解码尺寸不正确。");
        return new((int)w, (int)h, bytes);
    }

    public async Task<EditorPixels> DecodeLayerAsync(byte[] data, string mode, CancellationToken ct = default)
    {
        var layer = await DecodeAsync(data, mode == "markup", ct);
        if (layer.Width != Width || layer.Height != Height)
            throw new InvalidDataException("图层与参考图尺寸不一致，请移除原有图层后重新绘制。");
        if (mode == "mask")
        {
            // Invert just at the PNG boundary. Internally opaque blue means edit.
            var b = layer.Bytes;
            for (int i = 0; i < b.Length; i += 4)
            {
                int a = 255 - b[i + 3];
                b[i] = (byte)((246 * a + 127) / 255);
                b[i + 1] = (byte)((130 * a + 127) / 255);
                b[i + 2] = (byte)((59 * a + 127) / 255);
                b[i + 3] = (byte)a;
            }
        }
        return layer;
    }

    public void PrepareLayer(string mode)
    {
        bool painted = false, transparent = false;
        for (int i = 0; i < Bytes.Length; i += 4)
        {
            byte a = Bytes[i + 3];
            painted |= a > 0;
            transparent |= a < 255;
            if (mode == "mask") Bytes[i] = Bytes[i + 1] = Bytes[i + 2] = Bytes[i + 3] = (byte)(255 - a);
        }
        if (!painted && mode == "mask") throw new InvalidOperationException("请先涂抹需要重绘的区域。");
        if (mode == "markup" && (!painted || !transparent))
            throw new InvalidOperationException("标注层须包含绘制内容并保留透明区域。");
    }

    public async Task<byte[]> PngAsync()
    {
        using var output = new MemoryStream();
        using var stream = output.AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)Width, (uint)Height, 96, 96, Bytes);
        await encoder.FlushAsync();
        return output.ToArray();
    }

    public WriteableBitmap WriteTo(WriteableBitmap? bitmap)
    {
        if (bitmap == null || bitmap.PixelWidth != Width || bitmap.PixelHeight != Height)
            bitmap = new WriteableBitmap(Width, Height);
        using var target = bitmap.PixelBuffer.AsStream();
        target.Write(Bytes, 0, Bytes.Length);
        bitmap.Invalidate();
        return bitmap;
    }
}
