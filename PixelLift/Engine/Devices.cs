using Microsoft.ML.OnnxRuntime;
using Microsoft.Windows.AI.MachineLearning;

namespace PixelLift.Engine;

internal sealed record Device(string Name, OrtHardwareDeviceType Kind, OrtEpDevice? Ep = null)
{
    public static readonly Device Cpu = new("CPU", OrtHardwareDeviceType.CPU);

    public InferenceSession Open(byte[] graph)
    {
        using var options = new SessionOptions
        {
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 8),
            EnableMemoryPattern = Kind == OrtHardwareDeviceType.CPU
        };
        if (Kind != OrtHardwareDeviceType.CPU)
        {
            // Reject incomplete placement. Otherwise ORT could silently run the
            // whole graph on CPU and a working GPU would never be attempted.
            options.AddSessionConfigEntry("session.disable_cpu_ep_fallback", "1");
            if (Ep is not null)
                options.AppendExecutionProvider(OrtEnv.Instance(), new[] { Ep }, new Dictionary<string, string>());
            else if (Kind == OrtHardwareDeviceType.GPU)
                options.AppendExecutionProvider_DML(0);
            else
                throw new InvalidOperationException("未找到 NPU 执行提供程序。");
        }
        return new InferenceSession(graph, options);
    }
}

internal static class Devices
{
    private static readonly SemaphoreSlim CatalogGate = new(1);

    // Provider installation is explicit and separate from the SPANV2 download.
    public static async Task<int> PrepareAsync()
    {
        await CatalogGate.WaitAsync();
        try
        {
            var catalog = ExecutionProviderCatalog.GetDefault()
                ?? throw new NotSupportedException("此系统不支持 Windows ML 组件目录。");
            var providers = await catalog.EnsureAndRegisterCertifiedAsync();
            return providers.Count;
        }
        finally { CatalogGate.Release(); }
    }

    public static async Task<Device[]> DiscoverAsync(Action<string> report)
    {
        await CatalogGate.WaitAsync();
        try { return await ListRegisteredAsync(report); }
        finally { CatalogGate.Release(); }
    }

    private static async Task<Device[]> ListRegisteredAsync(Action<string> report)
    {
        try
        {
            var catalog = ExecutionProviderCatalog.GetDefault();
            if (catalog is not null) await catalog.RegisterCertifiedAsync();
        }
        catch (Exception e) { report($"Windows ML · {e.Message}"); }

        var devices = new List<Device>();
        try
        {
            foreach (var ep in OrtEnv.Instance().GetEpDevices())
            {
                // Composite AUTO providers can pick a different device behind our back.
                if (ep.EpName.EndsWith(".AUTO", StringComparison.OrdinalIgnoreCase)) continue;
                var hardware = ep.HardwareDevice;
                if (hardware.Type is not (OrtHardwareDeviceType.NPU or OrtHardwareDeviceType.GPU)) continue;
                var provider = ep.EpName.Replace("ExecutionProvider", "");
                if (provider == "Dml") provider = "DirectML";
                devices.Add(new Device($"{hardware.Type} · {provider}", hardware.Type, ep));
            }
        }
        catch (Exception e) { report($"设备枚举失败 · {e.Message}"); }

        // DirectML is also available via the built-in legacy ORT entry point
        // on Windows versions/drivers without EpDevice enumeration.
        if (!devices.Any(d => d.Ep?.EpName == "DmlExecutionProvider"))
            devices.Add(new Device("GPU · DirectML", OrtHardwareDeviceType.GPU));
        devices.Add(Device.Cpu);
        return Prioritize(devices);
    }

    internal static Device[] Prioritize(IEnumerable<Device> devices) =>
        devices.OrderBy(d => d.Kind switch
        {
            OrtHardwareDeviceType.NPU => 0,
            OrtHardwareDeviceType.GPU => 1,
            _ => 2
        }).ToArray();

    internal static Device Run(Device[] devices, Action<Device> execute, Action<string> report, CancellationToken token)
    {
        foreach (var device in devices)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                execute(device);
                return device;
            }
            catch (Exception ex) when (device.Kind != OrtHardwareDeviceType.CPU &&
                ex is not (OperationCanceledException or IOException or UnauthorizedAccessException or OutOfMemoryException))
            {
                report($"{device.Name} · {ex.Message}");
            }
        }
        throw new InvalidOperationException("没有可用的推理设备。");
    }
}
