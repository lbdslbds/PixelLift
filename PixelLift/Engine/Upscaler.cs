using Microsoft.ML.OnnxRuntime;

namespace PixelLift.Engine;

internal readonly record struct RenderProgress(string Device, int Percent);

internal sealed partial class Upscaler(byte[] weights, Device[] devices) : IDisposable
{
    // 15 spatial convolutions plus one depthwise convolution. A 16-pixel
    // context on each internal edge keeps every retained pixel fully covered.
    private const int Context = 16;
    private const int Tile = 192;
    private const int Stride = Tile - Context * 2;
    private InferenceSession? _session;
    private (Device Device, int Width, int Height) _key;

    // A batch owns at most one live session. Most images use the same 192 x 192
    // input, so the NPU only needs to compile the network once for those images.
    private InferenceSession SessionFor(Device device, int width, int height)
    {
        if (_session is not null && _key == (device, width, height)) return _session;
        Dispose();
        _session = device.Open(SpanV2.CreateGraph(weights, width, height));
        _key = (device, width, height);
        return _session;
    }

    public void Dispose()
    {
        _session?.Dispose();
        _session = null;
    }

    public static Device Render(Raster source, byte[] weights, Device[] devices, string destination,
        IProgress<RenderProgress> progress, Action<string> report, CancellationToken token)
    {
        using var engine = new Upscaler(weights, devices);
        return engine.RenderFile(source, destination, progress.Report, report, token, overwrite: true);
    }

    public Device RenderFile(Raster source, string destination, Action<RenderProgress> progress,
        Action<string> report, CancellationToken token, bool overwrite = false)
    {
        token.ThrowIfCancellationRequested();
        int tw = Math.Min(source.Width, Tile), th = Math.Min(source.Height, Tile);
        string temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination))!,
            $".pixellift-{Guid.NewGuid():N}.part");
        try
        {
            var selected = Devices.Run(devices, device =>
            {
                progress(new(device.Name, 0));
                var session = SessionFor(device, tw, th);
                token.ThrowIfCancellationRequested();
                using var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None);
                using var png = new PngWriter(file, source.Width * 4, source.Height * 4);
                RenderTiles(source, session, png, tw, th, p => progress(new(device.Name, p)), token);
                png.Finish();
            }, report, token);
            token.ThrowIfCancellationRequested();
            File.Move(temp, destination, overwrite);
            return selected;
        }
        catch
        {
            Dispose();
            throw;
        }
        finally { File.Delete(temp); }
    }

    private static void RenderTiles(Raster image, InferenceSession session, PngWriter png,
        int tw, int th, Action<int> report, CancellationToken token)
    {
        int stepX = image.Width == tw ? tw : Stride;
        int stepY = image.Height == th ? th : Stride;
        int columns = (image.Width + stepX - 1) / stepX;
        int total = columns * ((image.Height + stepY - 1) / stepY);
        int completed = 0;
        int rowBytes = image.Width * 4 * 4;
        byte[] stripe = new byte[rowBytes * stepY * 4];
        float[] rgb = new float[tw * th * 3];
        float[] sr = new float[tw * th * 48];
        using var input = OrtValue.CreateTensorValueFromMemory(rgb, [1, 3, th, tw]);
        using var output = OrtValue.CreateTensorValueFromMemory(sr, [1, 3, th * 4, tw * 4]);
        using var run = new RunOptions();
        string[] inputs = ["rgb"], outputs = ["sr"];
        OrtValue[] inputValues = [input], outputValues = [output];

        for (int y = 0; y < image.Height; y += stepY)
        {
            int top = Math.Clamp(y - Context, 0, image.Height - th);
            int rows = Math.Min(stepY, image.Height - y) * 4;
            for (int x = 0; x < image.Width; x += stepX)
            {
                token.ThrowIfCancellationRequested();
                int left = Math.Clamp(x - Context, 0, image.Width - tw);
                int cols = Math.Min(stepX, image.Width - x) * 4;
                Pack(image, rgb, tw, th, left, top);
                session.Run(run, inputs, inputValues, outputs, outputValues);
                int plane = tw * th * 16;
                for (int dy = 0; dy < rows; dy++)
                {
                    int src = (4 * (y - top) + dy) * tw * 4 + 4 * (x - left);
                    int dst = dy * rowBytes + x * 16;
                    for (int dx = 0; dx < cols; dx++, src++)
                    {
                        stripe[dst++] = Quantize(sr[src]);
                        stripe[dst++] = Quantize(sr[src + plane]);
                        stripe[dst++] = Quantize(sr[src + 2 * plane]);
                        stripe[dst++] = image.AlphaAt4x(x * 4 + dx, y * 4 + dy);
                    }
                }
                report(++completed * 99 / total);
            }
            for (int i = 0; i < rows; i++)
            {
                token.ThrowIfCancellationRequested();
                png.WriteRow(stripe.AsSpan(i * rowBytes, rowBytes));
            }
        }
    }

    private static void Pack(Raster image, float[] rgb, int width, int height, int left, int top)
    {
        int plane = width * height;
        for (int row = 0; row < height; row++)
        {
            int src = ((top + row) * image.Width + left) * 4;
            int dst = row * width;
            for (int col = 0; col < width; col++, src += 4, dst++)
            {
                rgb[dst] = image.Rgba[src] / 255f;
                rgb[dst + plane] = image.Rgba[src + 1] / 255f;
                rgb[dst + plane * 2] = image.Rgba[src + 2] / 255f;
            }
        }
    }

    private static byte Quantize(float value)
    {
        if (!float.IsFinite(value)) throw new ArithmeticException("模型返回无效像素。");
        return (byte)Math.Clamp((int)(value * 255f + 0.5f), 0, 255);
    }
}
