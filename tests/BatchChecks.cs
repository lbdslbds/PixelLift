using PixelLift.Engine;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

internal static class BatchChecks
{
    public static async Task RunAsync(string scratch, byte[] weights)
    {
        string album = Directory.CreateDirectory(Path.Combine(scratch, "相册")).FullName;
        string nested = Directory.CreateDirectory(Path.Combine(album, "旅行")).FullName;
        string output = Directory.CreateDirectory(Path.Combine(album, "导出")).FullName;
        string a = Path.Combine(album, "sea.png");
        string b = Path.Combine(nested, "SEA.PNG");
        string c = Path.Combine(nested, "sun.png");
        string broken = Path.Combine(album, "bad.png");
        string existing = Path.Combine(output, "sea_4x.png");
        File.WriteAllText(existing, "keep");
        File.WriteAllText(broken, "invalid");
        File.WriteAllText(Path.Combine(album, "readme.txt"), "ignore");
        using (var stream = File.Create(a))
        using (var png = new PngWriter(stream, 200, 193))
        {
            byte[] row = new byte[200 * 4];
            for (int i = 0; i < row.Length; i += 4)
            {
                row[i] = 64;
                row[i + 1] = (byte)(i / 4);
                row[i + 2] = 128;
                row[i + 3] = 255;
            }
            for (int j = 0; j < 193; j++) png.WriteRow(row);
            png.Finish();
        }
        File.Copy(a, b);
        File.Copy(a, c);
        var files = BatchFiles.Scan([a, album, nested, b, album], output, default);
        if (files.Inaccessible != 0 || files.Paths.Length != 4 ||
            !new HashSet<string>(files.Paths).SetEquals(new[] { a, b, c, broken }))
            throw new Exception("Folder expansion, output exclusion or deduplication failed.");
        if (BatchFiles.Scan([a, c], null, default).Paths.Length != 2)
            throw new Exception("Multi-file selection lost a source.");
        Console.WriteLine("PASS multi-select, recursive import, extension filter, deduplication and output exclusion.");

        var drop = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        drop.SetStorageItems(new IStorageItem[]
        {
            await StorageFile.GetFileFromPathAsync(a),
            await StorageFile.GetFileFromPathAsync(b),
            await StorageFolder.GetFolderFromPathAsync(album)
        });
        var dropped = await BatchFiles.ReadDropAsync(drop.GetView());
        if (dropped.Length != 3 || !BatchFiles.Scan(dropped, output, default).Paths.SequenceEqual(files.Paths))
            throw new Exception("Windows drag data lost files or folders.");
        Console.WriteLine("PASS Windows drag data with two images plus a folder.");

        List<BatchUpdate> updates = new();
        await BatchRunner.RunAsync([a, broken, b, c], output, weights, [Device.Cpu], updates.Add, _ => { }, default);
        double total = 0;
        foreach (var step in updates)
        {
            double value = step.TotalPercent(0, 4);
            if (value < total || value > 100) throw new Exception("Unexpected total progress.");
            total = value;
        }
        if (total != 100 || !updates.Any(u => u.Index == 1 && u.State == BatchState.Failed && u.Error != null) ||
            updates.Count(u => u.State == BatchState.Saved) != 3 ||
            updates.Count(u => u.Finished) != 4) throw new Exception("Did not continue after a corrupt file.");
        foreach (int i in new[] { 0, 2, 3 })
        {
            var saved = updates.Single(u => u.Index == i && u.State == BatchState.Saved);
            if (!updates.Any(u => u.Index == i && u.Percent is > 0 and < 100) || saved.Percent != 100 ||
                saved.Output is null || !Path.GetDirectoryName(saved.Output)!.Equals(output))
                throw new Exception("Per-image progress or output location failed.");
            var result = await Raster.ReadAsync(saved.Output);
            if (result.Width != 800 || result.Height != 772) throw new Exception("Incorrect batch dimensions.");
        }
        if (File.ReadAllText(existing) != "keep" || !File.Exists(Path.Combine(output, "sea_4x (2).png")) ||
            !File.Exists(Path.Combine(output, "sea_4x (3).png"))) throw new Exception("Overwrote a previous result.");
        Console.WriteLine("PASS per-image and total progress, error isolation, safe names and PNG dimensions.");

        using var cancel = new CancellationTokenSource();
        updates.Clear();
        try
        {
            await BatchRunner.RunAsync([a, b, c], album, weights, [Device.Cpu], step =>
            {
                updates.Add(step);
                if (step.Index == 1 && step.Percent > 0) cancel.Cancel();
            }, _ => { }, cancel.Token);
            throw new Exception("Cancellation was ignored.");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        if (updates[^1].State != BatchState.Cancelled || updates[^1].Index != 1 ||
            updates.Count(u => u.State == BatchState.Saved) != 1 || updates.Any(u => u.Index > 1) ||
            Directory.GetFiles(album, "*.part").Length != 0 || !File.Exists(Path.Combine(album, "sea_4x.png")))
            throw new Exception("Cancellation damaged a successful result or processed a pending image.");
        if (new BatchUpdate(0, BatchState.Rendering, 50).TotalPercent(1, 3) != 50)
            throw new Exception("Resume progress failed.");
        Console.WriteLine("PASS cancellation retains completed files, drops partial output and stops the queue.");
    }
}
