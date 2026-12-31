using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using PixelLift.Engine;

namespace PixelLift;

public sealed partial class MainPage
{
    private ObservableCollection<BatchRow> _rows = new();
    private bool _batch, _scanning;
    private string? _outputFolder;
    private string _singleDevice = "自动选择", _singleStatus = "";
    private string _batchDevice = "自动选择";

    internal void ToggleMode()
    {
        if (_busy || _settings) return;
        Notice.IsOpen = false;
        if (_batch)
        {
            _batch = false;
            Hardware.Text = _singleDevice;
            Status.Text = _singleStatus;
        }
        else
        {
            EnterBatch();
            if (_sourcePath is not null && _rows.Count == 0)
                _rows.Add(new BatchRow(_sourcePath));
        }
        UpdateControls();
    }

    private void EnterBatch()
    {
        if (_batch) return;
        _singleDevice = Hardware.Text;
        _singleStatus = Status.Text;
        _batch = true;
        Hardware.Text = _batchDevice;
    }

    private void UpdateBatchControls(bool ready)
    {
        int saved = _rows.Count(r => r.State == BatchState.Saved);
        int failed = _rows.Count(r => r.Failed);
        int remaining = _rows.Count - saved;

        AddFiles.IsEnabled = AddFolder.IsEnabled = Clear.IsEnabled = ChooseOutput.IsEnabled = !_busy;
        foreach (var row in _rows) row.AllowRemoval(!_busy);
        QueueCount.Text = $"队列  ·  {_rows.Count} 张";
        QueueFooter.Text = _rendering ? "正在准备批量处理…" : "可继续拖入图片或文件夹，自动包含子文件夹。";
        OutputFolderLabel.Text = _outputFolder ?? "开始前选择保存 PNG 的文件夹";
        ToolTipService.SetToolTip(OutputFolderLabel, _outputFolder);
        ChooseOutput.Content = _outputFolder is null ? "选择目录" : "更改目录";
        ShowOutput.Content = "打开输出目录";
        ShowOutput.Visibility = _outputFolder is not null && !_busy ? Visibility.Visible : Visibility.Collapsed;
        Start.IsEnabled = _rendering || _scanning || (!_busy && remaining > 0 && ready);
        StartLabel.Text = _scanning ? "取消导入" : _rendering ? "取消处理" :
            _rows.Count == 0 ? "开始批量超分" : remaining == 0 ? "全部完成" :
            remaining == failed ? $"重试失败项（{failed}）" :
            saved > 0 ? $"继续处理（{remaining}）" : $"开始批量超分（{remaining}）";
        StartIcon.Glyph = _rendering || _scanning ? "\uE711" : remaining == 0 && saved > 0 ? "\uE73E" : "\uE768";
        AutomationProperties.SetName(Start, StartLabel.Text);

        double percent = _rows.Count == 0 ? 0 : 100d * (saved + failed) / _rows.Count;
        ShowTotals(percent, saved, failed);
        Status.Text = _scanning ? "正在扫描图片和子文件夹…" :
            _rendering ? "正在检测推理设备…" :
            !ready ? "请在设置中下载 SPANV2 ×4 模型。" :
            _rows.Count == 0 ? "添加图片或文件夹后即可开始。" :
            remaining == 0 ? "所有图片已保存。" :
            failed == remaining ? "存在失败项。修复后可单独重试。" :
            _outputFolder is null ? "点击开始后选择输出目录。" :
            saved > 0 ? "继续处理时会跳过已完成的图片。" : "图片将按队列顺序逐张处理。";
    }

    private void ShowTotals(double percent, int saved, int failed)
    {
        OverallBar.Value = percent;
        TotalPercentage.Text = $"{(int)percent}%";
        Totals.Text = $"{saved + failed} / {_rows.Count} 张   ·   成功 {saved}   ·   失败 {failed}";
    }

    private async void ChooseFolder(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        Begin();
        try
        {
            var picker = new FolderPicker(_window.AppWindow.Id)
            {
                Title = "选择图片文件夹", SettingsIdentifier = "SourceFolder"
            };
            var folder = await picker.PickSingleFolderAsync();
            if (folder is not null) await ImportAsync([folder.Path], forceBatch: true);
        }
        catch (Exception ex) { Error(ex); }
        finally { End(); }
    }

    private async Task ImportAsync(string[] inputs, bool forceBatch = false)
    {
        if (!forceBatch && !_batch && inputs.Length == 1 && !Directory.Exists(inputs[0]))
        {
            await LoadCoreAsync(inputs[0]);
            return;
        }

        EnterBatch();
        _scanning = true;
        var scan = _work = new();
        UpdateControls();
        try
        {
            var result = await Task.Run(() => BatchFiles.Scan(inputs, _outputFolder, scan.Token));
            scan.Token.ThrowIfCancellationRequested();
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in _rows)
            {
                known.Add(row.Source);
                if (row.Output is not null) known.Add(row.Output);
            }
            var added = result.Paths.Where(known.Add).Select(p => new BatchRow(p)).ToArray();
            if (added.Length > 0)
            {
                // Replace the item source once instead of notifying WinUI for every file.
                _rows = new ObservableCollection<BatchRow>(_rows.Concat(added));
                QueueView.ItemsSource = _rows;
            }
            int duplicate = result.Paths.Length - added.Length;
            if (added.Length == 0 || result.Inaccessible > 0 || duplicate > 0)
            {
                Notice.Severity = result.Inaccessible > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Informational;
                Notice.Message = result.Paths.Length == 0 ? "未找到可用的 PNG、JPEG、BMP 或 WebP 图片。" :
                    $"已添加 {added.Length} 张图片。" + (duplicate > 0 ? $" 已跳过 {duplicate} 个重复项。" : "");
                if (result.Inaccessible > 0) Notice.Message += $" 无法访问 {result.Inaccessible} 个路径。";
                Notice.IsOpen = true;
            }
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested) { }
    }

    private async void ChooseOutputClicked(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        Begin();
        try { await ChooseOutputAsync(); }
        catch (Exception ex) { Error(ex); }
        finally { End(); }
    }

    private async Task<bool> ChooseOutputAsync()
    {
        var picker = new FolderPicker(_window.AppWindow.Id)
        {
            Title = "选择输出目录", SettingsIdentifier = "OutputFolder"
        };
        if (_outputFolder is not null) picker.SuggestedStartFolder = _outputFolder;
        var picked = await picker.PickSingleFolderAsync();
        if (picked is null) return false;
        if (!Directory.Exists(picked.Path)) throw new IOException("请选择可访问的本地或网络文件夹。");
        _outputFolder = picked.Path;
        return true;
    }

    private void RemoveRow(object sender, RoutedEventArgs e)
    {
        if (_busy || sender is not Button { DataContext: BatchRow row }) return;
        _rows.Remove(row);
        if (_rows.Count == 0) Hardware.Text = _batchDevice = "自动选择";
        Notice.IsOpen = false;
        UpdateControls();
    }

    private async void ClearQueue(object sender, RoutedEventArgs e)
    {
        if (_busy || _rows.Count == 0) return;
        var confirm = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
            Title = $"清空队列中的 {_rows.Count} 张图片？",
            Content = "只移除任务，原图和已保存的 PNG 都会保留。",
            PrimaryButtonText = "清空队列", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close
        };
        try
        {
            if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
            _rows.Clear();
            Hardware.Text = _batchDevice = "自动选择";
            Notice.IsOpen = false;
            UpdateControls();
        }
        catch (Exception ex) { Error(ex); }
    }

    private async Task StartBatchAsync()
    {
        var pending = _rows.Where(row => row.State != BatchState.Saved).ToArray();
        if (pending.Length == 0) return;
        Begin();
        bool cancelled = false;
        try
        {
            if (_outputFolder is null && !await ChooseOutputAsync()) return;
            string folder = _outputFolder!;
            string[] paths = pending.Select(row => row.Source).ToArray();
            int previous = _rows.Count - pending.Length;
            int saved = previous, failed = 0;
            var current = _work = new();
            foreach (var row in pending) row.Set(default);
            _rendering = true;
            UpdateControls();

            var progress = new Progress<BatchUpdate>(update =>
            {
                if (_work != current) return;
                var row = pending[update.Index];
                row.Set(update);
                if (update.State == BatchState.Saved) saved++;
                if (update.State == BatchState.Failed) failed++;
                if (update.State == BatchState.Reading)
                {
                    QueueView.ScrollIntoView(row);
                    QueueFooter.Text = $"第 {previous + update.Index + 1} / {_rows.Count} 张  ·  {row.Name}";
                }
                if (!string.IsNullOrEmpty(update.Device)) Hardware.Text = _batchDevice = update.Device;
                ShowTotals(update.TotalPercent(previous, _rows.Count), saved, failed);
                if (!current.IsCancellationRequested)
                    Status.Text = update.State == BatchState.Rendering ? $"当前图片  ·  {update.Percent}%" : row.Label;
            });
            var sink = (IProgress<BatchUpdate>)progress;
            await Task.Run(async () =>
            {
                var weights = _model.ReadVerified();
                var devices = await Devices.DiscoverAsync(Log);
                await BatchRunner.RunAsync(paths, folder, weights, devices, sink.Report, Log, current.Token);
            });
        }
        catch (OperationCanceledException) when (_work?.IsCancellationRequested == true) { cancelled = true; }
        catch (Exception ex) { Error(ex); }
        finally
        {
            End();
            if (cancelled && !_closing) Status.Text = "已取消。保留已完成的图片，可继续处理。";
        }
    }
}
