using System.ComponentModel;
using PixelLift.Engine;

namespace PixelLift;

// Keep only text and progress in the virtualized list. Bitmaps live in the
// worker for the duration of a single image, never in the view models.
public sealed partial class BatchRow : INotifyPropertyChanged
{
    private BatchUpdate _update;
    internal BatchState State => _update.State;
    internal string Source { get; }
    internal string? Output => _update.Output;
    public string Name { get; }
    public string Format { get; }
    private string Folder { get; }
    public string RemoveLabel => $"移除 {Name}";
    public bool CanRemove { get; private set; } = true;
    public bool Failed => State == BatchState.Failed;
    public double Percent => _update.Percent;
    public string Percentage => Failed ? "—" : $"{_update.Percent}%";
    public string Label => State switch
    {
        BatchState.Reading => "读取中",
        BatchState.Rendering => Percent == 0 ? "准备中" : "处理中",
        BatchState.Saved => "已完成",
        BatchState.Failed => "失败",
        BatchState.Cancelled => "已取消",
        _ => "等待中"
    };
    public string Detail => State switch
    {
        BatchState.Rendering => _update.Device,
        BatchState.Saved => $"{Path.GetFileName(Output)}  ·  {_update.Device}",
        BatchState.Failed => _update.Error ?? "处理失败",
        _ => Folder
    };
    public string Description => $"{Source}\n{Output ?? _update.Error ?? Label}";

    internal BatchRow(string path)
    {
        Source = path;
        Name = Path.GetFileName(path);
        Format = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        // Show the owning folders first in a narrow queue. The tooltip has the full path.
        string parent = Path.GetDirectoryName(path) ?? path;
        string? ancestor = Path.GetDirectoryName(parent);
        Folder = parent.Length > 38 && !string.IsNullOrEmpty(ancestor) && !Path.EndsInDirectorySeparator(ancestor)
            ? Path.Combine("…", Path.GetFileName(ancestor), Path.GetFileName(parent))
            : parent;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Set(BatchUpdate update)
    {
        _update = update;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    internal void AllowRemoval(bool enabled)
    {
        if (CanRemove == enabled) return;
        CanRemove = enabled;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanRemove)));
    }
}
