using Windows.Graphics.Imaging;

namespace PixelLift.Engine;

internal sealed record Raster(int Width, int Height, byte[] Rgba)
{
    public static async Task<Raster> ReadAsync(string path)
    {
        await using var file = File.OpenRead(path);
        using var stream = file.AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        uint w = decoder.OrientedPixelWidth;
        uint h = decoder.OrientedPixelHeight;
        if (w is 0 or > 32768 || h is 0 or > 32768 || (long)w * h > 64_000_000)
            throw new InvalidDataException("请使用不超过 6400 万像素且单边不超过 32768 像素的图片。");
        if (decoder.FrameCount != 1) throw new InvalidDataException("请使用单帧静态图片。");
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Rgba8, BitmapAlphaMode.Straight,
            new BitmapTransform(), ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
        byte[] bytes = data.DetachPixelData();
        if (bytes.Length != w * h * 4) throw new InvalidDataException("无法读取完整的图像。");
        return new Raster((int)w, (int)h, bytes);
    }

    // Bilinear interpolation of straight alpha on pixel centers. SPANV2 only processes RGB.
    public byte AlphaAt4x(int x, int y)
    {
        float u = Math.Clamp((x - 1.5f) / 4f, 0, Width - 1);
        float v = Math.Clamp((y - 1.5f) / 4f, 0, Height - 1);
        int x0 = (int)u, y0 = (int)v;
        int x1 = Math.Min(x0 + 1, Width - 1), y1 = Math.Min(y0 + 1, Height - 1);
        float top = float.Lerp(Alpha(x0, y0), Alpha(x1, y0), u - x0);
        float bot = float.Lerp(Alpha(x0, y1), Alpha(x1, y1), u - x0);
        return (byte)MathF.Round(float.Lerp(top, bot, v - y0));
    }

    private byte Alpha(int x, int y) => Rgba[(y * Width + x) * 4 + 3];
}
