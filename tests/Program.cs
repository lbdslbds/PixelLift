using Microsoft.ML.OnnxRuntime;
using PixelLift.Engine;
using Microsoft.Windows.AI.MachineLearning;

var model = new ModelStore(args.Length == 0 ? Path.Combine(AppContext.BaseDirectory, "Data") : args[0]);
if (!model.Installed)
{
    Console.WriteLine("Fetching the pinned SPANV2 checkpoint for integration tests only.");
    await model.DownloadAsync(new Progress<int>(), default);
}
byte[] weights = model.ReadVerified();
byte[] damaged = (byte[])weights.Clone();
damaged[42] ^= 1;
try
{
    SpanV2.CreateGraph(damaged, 5, 4);
    throw new Exception("Accepted corrupt checkpoint");
}
catch (InvalidDataException) { }

// Independent scalar convolution reference in double precision, with the
// checkpoint's original IOHW strides, per-channel guidance and PixelShuffle.
float[] reference = [
    -0.03382987f, -0.01598202f, 0.24141206f, 0.69310995f, 0.81382597f, 0.17964090f,
    0.23232534f, 0.26448630f, 0.47281029f, 0.64001901f, 0.35503235f, 0.55931964f,
    0.35894058f, 0.41224129f, 0.90278836f, 0.10234218f, 0.30285802f, 0.76506983f
];
using (var session = new InferenceSession(SpanV2.CreateGraph(weights, 5, 4)))
{
    var input = Enumerable.Range(0, 60).Select(j => ((j % 20 * 17 + j / 20 * 79) % 256) / 255f).ToArray();
    using var tensor = OrtValue.CreateTensorValueFromMemory(input, [1, 3, 4, 5]);
    using var options = new RunOptions();
    using var values = session.Run(options, new[] { "rgb" }, new[] { tensor }, new[] { "sr" });
    var output = values.First().GetTensorDataAsSpan<float>();
    int n = 0;
    for (int c = 0; c < 3; c++)
        foreach (int j in new[] { 0, 1, 19, 150, 171, 319 })
            if (!(Math.Abs(output[c * 320 + j] - reference[n++]) < 0.0001f))
                throw new Exception($"Wrong tensor value at channel {c}, offset {j}: {output[c * 320 + j]}");
}
Console.WriteLine("PASS SHA-256, 18 SPANV2 reference values and RGB shuffle.");
try
{
    var catalog = ExecutionProviderCatalog.GetDefault();
    if (args.Contains("--prepare"))
        Console.WriteLine($"Registered {await Devices.PrepareAsync()} certified providers.");
    Console.WriteLine($"Windows ML catalog: {catalog?.FindAllProviders().Length.ToString() ?? "unavailable"}");
    if (catalog is not null)
        foreach (var provider in catalog.FindAllProviders())
            Console.WriteLine($"{provider.Name} · {provider.ReadyState} · {provider.Certification}");
    foreach (var device in OrtEnv.Instance().GetHardwareDevices())
        Console.WriteLine($"{device.Type} {device.Vendor}");
}
catch (Exception ex) { Console.WriteLine(ex.Message); }
var devices = await Devices.DiscoverAsync(Console.WriteLine);
Console.WriteLine("Devices: " + string.Join(" -> ", devices.Select(d => d.Name)));
var simulated = Devices.Prioritize(new[] { Device.Cpu, new Device("gpu", OrtHardwareDeviceType.GPU),
    new Device("npu", OrtHardwareDeviceType.NPU) });
var attempts = new List<string>();
Devices.Run(simulated, d =>
{
    attempts.Add(d.Name);
    if (d != Device.Cpu) throw new NotSupportedException();
}, _ => { }, default);
if (string.Join(',', attempts) != "npu,gpu,CPU") throw new Exception("Fallback order is wrong.");
Console.WriteLine("PASS simulated NPU and GPU failures.");

var dir = Directory.CreateTempSubdirectory("PixelLift-");
try
{
    var path = Path.Combine(dir.FullName, "test.png");
    const int w = 209, h = 197;
    var pixels = new byte[w * h * 4];
    for (int i = 0; i < pixels.Length; i += 4)
    {
        int x = i / 4 % w, y = i / 4 / w;
        pixels[i] = (byte)(x + y);
        pixels[i + 1] = (byte)(255 - x);
        pixels[i + 2] = (byte)(y * 3);
        pixels[i + 3] = (byte)(x < 10 ? 0 : x < 60 ? 128 : 255);
    }
    var image = new Raster(w, h, pixels);
    var progress = new Progress<RenderProgress>();
    Upscaler.Render(image, weights, [Device.Cpu], path, progress, Console.WriteLine, default);
    var cpu = await Raster.ReadAsync(path);
    if (cpu.Width != w * 4 || cpu.Height != h * 4 || cpu.Rgba[3] != 0 ||
        cpu.Rgba[4 * 160 + 3] != 128 || cpu.Rgba[^1] != 255) throw new Exception("Unexpected PNG size/alpha.");
    Console.WriteLine("PASS CPU tiled RGBA PNG round-trip.");
    // Compare against a single full-frame pass on both sides of the tile
    // boundaries, including the partial tiles on the bottom and right.
    using (var full = new InferenceSession(SpanV2.CreateGraph(weights, w, h)))
    {
        float[] rgb = new float[w * h * 3];
        for (int c = 0; c < 3; c++)
            for (int j = 0; j < w * h; j++) rgb[c * w * h + j] = pixels[j * 4 + c] / 255f;
        using var input = OrtValue.CreateTensorValueFromMemory(rgb, [1, 3, h, w]);
        using var options = new RunOptions();
        using var values = full.Run(options, new[] { "rgb" }, new[] { input }, new[] { "sr" });
        var expected = values.First().GetTensorDataAsSpan<float>();
        foreach (int y in new[] { 0, 638, 639, 640, 641, h * 4 - 1 })
        foreach (int x in new[] { 320, 638, 639, 640, 641, w * 4 - 1 })
        for (int c = 0; c < 3; c++)
        {
            int pos = y * w * 4 + x;
            float sample = Math.Clamp(expected[c * w * h * 16 + pos] * 255, 0, 255);
            if (Math.Abs(sample - cpu.Rgba[pos * 4 + c]) > 1)
                throw new Exception($"Tiling seam at {x},{y}, channel {c}.");
        }
    }
    Console.WriteLine("PASS full-frame comparison at 108 tile edge samples.");
    var selected = Upscaler.Render(image, weights, devices, path, progress, Console.WriteLine, default);
    var actual = await Raster.ReadAsync(path);
    var delta = actual.Rgba.Zip(cpu.Rgba, (a,b) => Math.Abs(a - b)).Average();
    Console.WriteLine($"Auto: {selected.Name}. Mean difference from CPU in byte levels: {delta:F4}");
    if (delta > 3) throw new Exception("Accelerator output diverged from CPU.");
    var saved = File.ReadAllBytes(path);
    using var cts = new CancellationTokenSource();
    try
    {
        Upscaler.Render(image, weights, [Device.Cpu], path, new CancelAfterTile(cts), Console.WriteLine, cts.Token);
        throw new Exception("Ignored cancellation.");
    }
    catch (OperationCanceledException) { }
    if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(saved) || Directory.GetFiles(dir.FullName).Length != 1)
        throw new Exception("Cancelled render changed the destination or left temporary files.");
    Console.WriteLine("PASS mid-render cancellation preserves existing output.");
    await BatchChecks.RunAsync(dir.FullName, weights);
}
finally { dir.Delete(recursive: true); }

internal sealed partial class CancelAfterTile(CancellationTokenSource cancel) : IProgress<RenderProgress>
{
    public void Report(RenderProgress value)
    {
        if (value.Percent > 0) cancel.Cancel();
    }
}
