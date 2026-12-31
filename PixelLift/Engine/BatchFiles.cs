using Windows.ApplicationModel.DataTransfer;

namespace PixelLift.Engine;

internal sealed record BatchFiles(string[] Paths, int Inaccessible)
{
    public static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".bmp", ".webp"];

    public static bool Supported(string path) =>
        Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static async Task<string[]> ReadDropAsync(DataPackageView data)
    {
        var items = await data.GetStorageItemsAsync();
        return items.Select(item => item.Path).ToArray();
    }

    // Take a snapshot before writing any output. Do not descend into junctions,
    // directory symlinks or the selected output folder nested under a source.
    public static BatchFiles Scan(string[] inputs, string? outputFolder, CancellationToken token)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<string>();
        int inaccessible = 0;
        string? exclude = outputFolder is null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputFolder));

        void Add(string path)
        {
            if (Supported(path) && seen.Add(path)) files.Add(path);
        }

        foreach (string input in inputs)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(input)) { inaccessible++; continue; }
            var root = Path.GetFullPath(input);
            if (!Directory.Exists(root))
            {
                if (File.Exists(root)) Add(root);
                else inaccessible++;
                continue;
            }

            var pending = new Stack<DirectoryInfo>();
            pending.Push(new DirectoryInfo(root));
            while (pending.TryPop(out var folder))
            {
                token.ThrowIfCancellationRequested();
                if (!visited.Add(Path.TrimEndingDirectorySeparator(folder.FullName))) continue;
                try
                {
                    foreach (var entry in folder.EnumerateFileSystemInfos())
                    {
                        token.ThrowIfCancellationRequested();
                        if (entry is DirectoryInfo child)
                        {
                            if ((child.Attributes & FileAttributes.ReparsePoint) == 0 &&
                                !string.Equals(child.FullName, exclude, StringComparison.OrdinalIgnoreCase))
                                pending.Push(child);
                        }
                        else Add(entry.FullName);
                    }
                }
                catch (Exception e) when (e is UnauthorizedAccessException or IOException)
                {
                    inaccessible++;
                }
            }
        }
        files.Sort(StringComparer.OrdinalIgnoreCase);
        return new BatchFiles(files.ToArray(), inaccessible);
    }
}

// No pre-existing file is replaced, including when the input and output
// directories coincide. RenderFile's non-overwriting move also guards races.
internal sealed class OutputNames(string folder)
{
    private readonly Dictionary<string, int> _next = new(StringComparer.OrdinalIgnoreCase);

    public string Next(string input)
    {
        string stem = Path.GetFileNameWithoutExtension(input);
        if (stem.Length > 230) stem = stem[..(char.IsHighSurrogate(stem[229]) ? 229 : 230)];
        int index = _next.GetValueOrDefault(stem, 1);
        string candidate;
        do
        {
            string suffix = index == 1 ? "" : $" ({index})";
            candidate = Path.Combine(folder, $"{stem}_4x{suffix}.png");
            index++;
        } while (Path.Exists(candidate));
        _next[stem] = index;
        return candidate;
    }
}
