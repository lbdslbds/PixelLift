namespace PixelLift.Engine;

internal enum BatchState { Queued, Reading, Rendering, Saved, Failed, Cancelled }

internal readonly record struct BatchUpdate(int Index, BatchState State, int Percent = 0,
    string Device = "", string? Output = null, string? Error = null)
{
    public bool Finished => State is BatchState.Saved or BatchState.Failed;

    // Each image has equal weight. Failed files are settled, not successful.
    public double TotalPercent(int alreadySaved, int count) =>
        (100d * (alreadySaved + Index) + (Finished ? 100 : Percent)) / count;
}

internal static class BatchRunner
{
    public static async Task RunAsync(string[] paths, string outputDirectory, byte[] weights,
        Device[] devices, Action<BatchUpdate> publish, Action<string> log, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Directory.Exists(outputDirectory))
            throw new DirectoryNotFoundException("输出目录不可用，请重新选择。");

        using var engine = new Upscaler(weights, devices);
        var names = new OutputNames(outputDirectory);
        for (int index = 0; index < paths.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            publish(new(index, BatchState.Reading));
            try
            {
                // Decode only the current input. Never keep image buffers in the queue.
                var image = await Raster.ReadAsync(paths[index]).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                string destination = names.Next(paths[index]);
                int last = -1;
                Device selected = engine.RenderFile(image, destination, p =>
                {
                    // Limit progress traffic to a percentage change, not every tile.
                    if (p.Percent == last && p.Percent != 0) return;
                    last = p.Percent;
                    publish(new(index, BatchState.Rendering, last, p.Device));
                }, log, token);
                publish(new(index, BatchState.Saved, 100, selected.Name, destination));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                publish(new(index, BatchState.Cancelled));
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                log($"{paths[index]} · {ex.Message}");
                string reason = ex switch
                {
                    FileNotFoundException => "找不到原图",
                    UnauthorizedAccessException => "没有文件读写权限",
                    System.Runtime.InteropServices.COMException => "无法解码，请检查文件或图像编解码器",
                    _ => ex.Message
                };
                publish(new(index, BatchState.Failed, Error: reason));
            }
        }
    }
}
