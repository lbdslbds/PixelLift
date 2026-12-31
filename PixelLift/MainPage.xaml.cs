using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.Storage.Pickers;
using PixelLift.Engine;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.System;

namespace PixelLift;

public sealed partial class MainPage : Page
{
    private static readonly string DataPath = Path.Combine(AppContext.BaseDirectory, "Data");
    private static readonly string ThemePath = Path.Combine(DataPath, "theme.txt");
    private readonly ModelStore _model = new(DataPath);
    private MainWindow _window = null!;
    private Raster? _image;
    private string? _sourcePath;
    private string? _outputPath;
    private CancellationTokenSource? _work;
    private bool _settings, _busy, _closing, _rendering, _downloading;
    private int _deviceQuery;

    public MainPage() => InitializeComponent();

    internal void Initialize(MainWindow window)
    {
        _window = window;
        QueueView.ItemsSource = _rows;
        int index = 0;
        try
        {
            if (File.Exists(ThemePath)) int.TryParse(File.ReadAllText(ThemePath), out index);
        }
        catch (Exception ex) { Error(ex); }
        ThemeChoice.SelectedIndex = Math.Clamp(index, 0, 2);
        UpdateControls();

        var open = new Microsoft.UI.Xaml.Input.KeyboardAccelerator
            { Key = VirtualKey.O, Modifiers = VirtualKeyModifiers.Control };
        open.Invoked += (_, e) =>
        {
            if (!_settings && !_busy) ChooseImage(this, new RoutedEventArgs());
            e.Handled = true;
        };
        KeyboardAccelerators.Add(open);
        var args = Environment.GetCommandLineArgs();
        if (args.Length > 1)
            Loaded += OpenArguments;

        async void OpenArguments(object sender, RoutedEventArgs e)
        {
            Loaded -= OpenArguments;
            if (_busy) return;
            Begin();
            try { await ImportAsync(args[1..]); }
            catch (Exception ex) { Error(ex); }
            finally { End(); }
        }
    }

    private void ThemeChanged(object sender, SelectionChangedEventArgs args)
    {
        if (ThemeChoice.SelectedIndex < 0 || _window is null) return;
        _window.ApplyTheme(ThemeChoice.SelectedIndex switch
        {
            1 => ElementTheme.Light, 2 => ElementTheme.Dark, _ => ElementTheme.Default
        });
        if (args.RemovedItems.Count == 0) return;
        try
        {
            Directory.CreateDirectory(DataPath);
            File.WriteAllText(ThemePath, ThemeChoice.SelectedIndex.ToString());
        }
        catch (Exception ex) { Error(ex); }
    }

    private void UpdateControls()
    {
        bool ready = _model.Installed;
        _window.UpdateNavigation(_settings, _busy, _batch);
        Pick.IsEnabled = PickFolder.IsEnabled = Replace.IsEnabled = ModelButton.IsEnabled = !_busy;
        Download.IsEnabled = !_busy || _downloading;
        Download.Content = _downloading ? "取消下载" : ready ? "重新下载" : "下载模型";
        Prepare.IsEnabled = RemoveModel.IsEnabled = !_busy;
        RemoveModel.Visibility = ready && !_downloading ? Visibility.Visible : Visibility.Collapsed;
        ModelButton.Content = ready ? "已就绪" : "去下载";
        if (!_downloading)
            ModelState.Text = ready ? "已安装  ·  SHA-256 校验通过" :
                File.Exists(_model.FilePath) ? "校验失败，请重新下载" : "未下载  ·  552 KiB";
        StudioTitle.Text = _batch ? "批量超分" : "图像超分";
        Empty.Visibility = (_batch ? _rows.Count == 0 : _image is null) ? Visibility.Visible : Visibility.Collapsed;
        Viewer.Visibility = !_batch && _image is not null ? Visibility.Visible : Visibility.Collapsed;
        BatchPane.Visibility = _batch && _rows.Count != 0 ? Visibility.Visible : Visibility.Collapsed;
        Overall.Visibility = BatchOutput.Visibility = _batch ? Visibility.Visible : Visibility.Collapsed;
        ImageInfo.Visibility = _batch ? Visibility.Collapsed : Visibility.Visible;
        if (_batch)
        {
            UpdateBatchControls(ready);
            return;
        }
        ShowOutput.Content = "在文件夹中显示";
        Start.IsEnabled = _rendering || (!_busy && _image is not null && ready);
        StartLabel.Text = _rendering ? "取消处理" : _outputPath is null ? "开始超分" : "另存一份";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Start, StartLabel.Text);
        StartIcon.Glyph = _rendering ? "\uE711" : _outputPath is null ? "\uE768" : "\uE792";
        ShowOutput.Visibility = _outputPath is null || _busy ? Visibility.Collapsed : Visibility.Visible;
        if (!_busy && _outputPath is null)
            Status.Text = !ready ? "首次使用，请在设置中下载模型。" :
                _image is null ? "选择图片后即可在本机处理。" : "开始后选择 PNG 保存位置。";
    }

    private void Begin()
    {
        _busy = true;
        Notice.IsOpen = false;
        UpdateControls();
    }

    private void End()
    {
        _busy = _rendering = _downloading = _scanning = false;
        Progress.Visibility = Transfer.Visibility = Visibility.Collapsed;
        _work?.Dispose();
        _work = null;
        UpdateControls();
        if (_closing) _window.Close();
    }

    internal bool RequestClose()
    {
        if (!_busy || _work is null) return false;
        _closing = true;
        _work.Cancel();
        return true;
    }

    private void Error(Exception ex)
    {
        Notice.Severity = InfoBarSeverity.Error;
        Notice.Message = ex switch
        {
            UnauthorizedAccessException => "没有写入权限，请把程序解压到可写文件夹，并检查保存位置。",
            HttpRequestException => "无法下载模型，请检查网络和 GitHub 连接后重试。",
            OperationCanceledException => "连接超时，请稍后重试。",
            _ => ex.Message
        };
        Notice.IsOpen = true;
    }

    internal void ToggleSettings()
    {
        if (_busy) return;
        _settings = !_settings;
        Studio.Visibility = _settings ? Visibility.Collapsed : Visibility.Visible;
        SettingsView.Visibility = _settings ? Visibility.Visible : Visibility.Collapsed;
        Notice.IsOpen = false;
        UpdateControls();
        if (_settings) _ = RefreshDevicesAsync();
    }

    private void ManageModel(object sender, RoutedEventArgs e) => ToggleSettings();

    private async Task RefreshDevicesAsync()
    {
        int request = ++_deviceQuery;
        DeviceInfo.Text = "正在检测可用设备…";
        try
        {
            var devices = await Task.Run(() => Devices.DiscoverAsync(Log));
            if (request == _deviceQuery)
                DeviceInfo.Text = "可选后端  ·  " + string.Join("，", devices.Select(d => d.Name).Distinct());
        }
        catch (Exception ex) { if (request == _deviceQuery) DeviceInfo.Text = ex.Message; }
    }

    private static void Log(string text) => Debug.WriteLine(text);

    private async void PrepareClicked(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        Begin();
        ++_deviceQuery;
        Prepare.Content = "正在配置…";
        DeviceInfo.Text = "正在获取 Windows ML 认证组件，请稍候。";
        try
        {
            int count = await Task.Run(Devices.PrepareAsync);
            await RefreshDevicesAsync();
            if (count == 0) DeviceInfo.Text += "。未找到可配置的认证组件，请检查系统版本、驱动和网络。";
        }
        catch (Exception ex) { Error(ex); }
        finally { Prepare.Content = "配置加速"; End(); }
    }

    private async void DownloadClicked(object sender, RoutedEventArgs e)
    {
        if (_downloading) { _work?.Cancel(); return; }
        if (_busy) return;
        _downloading = true;
        Begin();
        Transfer.Value = 0;
        Transfer.Visibility = Visibility.Visible;
        ModelState.Text = "正在连接 GitHub…";
        var current = _work = new();
        try
        {
            var progress = new Progress<int>(p =>
            {
                if (_work != current) return;
                Transfer.Value = p;
                ModelState.Text = $"正在下载  ·  {p}%";
            });
            await _model.DownloadAsync(progress, current.Token);
        }
        catch (OperationCanceledException) when (current.IsCancellationRequested) { }
        catch (Exception ex) { Error(ex); }
        finally { End(); }
    }

    private async void DeleteClicked(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = "删除 SPANV2 ×4？",
            Content = "再次超分前需要重新下载模型。已保存的图片不会受到影响。",
            PrimaryButtonText = "删除", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close
        };
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary) File.Delete(_model.FilePath);
            UpdateControls();
        }
        catch (Exception ex) { Error(ex); }
    }

    private async void ChooseImage(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        Begin();
        try
        {
            var picker = new FileOpenPicker(_window.AppWindow.Id) { Title = "选择图片" };
            foreach (string extension in BatchFiles.Extensions) picker.FileTypeFilter.Add(extension);
            var items = await picker.PickMultipleFilesAsync();
            if (items is { Count: > 0 }) await ImportAsync(items.Select(item => item.Path).ToArray());
        }
        catch (Exception ex) { Error(ex); }
        finally { End(); }
    }

    private void DragOverCanvas(object sender, DragEventArgs e)
    {
        e.AcceptedOperation = !_busy && e.DataView.Contains(StandardDataFormats.StorageItems)
            ? DataPackageOperation.Copy : DataPackageOperation.None;
        e.Handled = true;
    }

    private async void DropImage(object sender, DragEventArgs e)
    {
        if (_busy || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var deferral = e.GetDeferral();
        e.Handled = true;
        Begin();
        try
        {
            string[] paths;
            try { paths = await BatchFiles.ReadDropAsync(e.DataView); }
            finally { deferral.Complete(); }
            await ImportAsync(paths);
        }
        catch (Exception ex) { Error(ex); }
        finally { End(); }
    }

    private async Task LoadCoreAsync(string path)
    {
        if (!BatchFiles.Supported(path))
            throw new InvalidDataException("请选择 PNG、JPEG、BMP 或 WebP 图片。");
        Status.Text = "正在读取图片…";
        var raster = await Task.Run(() => Raster.ReadAsync(path));
        var preview = await PreviewAsync(path);
        _sourcePath = Path.GetFullPath(path);
        _image = raster;
        _outputPath = null;
        Original.Source = preview;
        Result.Source = null;
        FileLabel.Text = Path.GetFileName(path);
        ToolTipService.SetToolTip(FileLabel, path);
        Hardware.Text = "自动选择";
        SizeIn.Text = $"{raster.Width} × {raster.Height}";
        SizeOut.Text = $"{raster.Width * 4} × {raster.Height * 4}";
        Modes.SelectedItem = Before;
        Modes.Visibility = Empty.Visibility = Visibility.Collapsed;
        Viewer.Visibility = Visibility.Visible;
        Viewport.ChangeView(0, 0, 1, true);
        PositionPreview();
    }

    private async void StartClicked(object sender, RoutedEventArgs e)
    {
        if (_rendering || _scanning) { _work?.Cancel(); Start.IsEnabled = false; Status.Text = "正在取消…"; return; }
        if (_busy) return;
        if (_batch) { await StartBatchAsync(); return; }
        if (_image is null || _sourcePath is null) return;
        Begin();
        try
        {
            var picker = new FileSavePicker(_window.AppWindow.Id)
            {
                Title = "保存超分图片", SuggestedFileName = Path.GetFileNameWithoutExtension(_sourcePath) + "_4x",
                DefaultFileExtension = ".png", ShowOverwritePrompt = true
            };
            picker.FileTypeChoices.Add("PNG 图片", new List<string> { ".png" });
            var file = await picker.PickSaveFileAsync();
            if (file is null) return;
            string output = Path.GetFullPath(file.Path);
            if (!Path.GetExtension(output).Equals(".png", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请使用 .png 扩展名。");
            if (output.Equals(_sourcePath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请选择其他文件名，以免覆盖原图。");
            await RenderAsync(_image, output);
        }
        catch (OperationCanceledException) { Status.Text = "处理已取消。"; }
        catch (Exception ex) { Error(ex); }
        finally { End(); }
    }

    private async Task RenderAsync(Raster image, string output)
    {
        var current = _work = new();
        _rendering = true;
        UpdateControls();
        Progress.Visibility = Visibility.Visible;
        Progress.IsIndeterminate = true;
        Status.Text = "正在检测推理设备…";
        var timer = Stopwatch.StartNew();
        var progress = new Progress<RenderProgress>(p =>
        {
            if (_work != current || current.IsCancellationRequested) return;
            Progress.IsIndeterminate = p.Percent == 0;
            Progress.Value = p.Percent;
            Hardware.Text = p.Device;
            Status.Text = p.Percent == 0 ? "正在初始化模型…" : $"正在超分  ·  {p.Percent}%";
        });
        var selected = await Task.Run(async () =>
        {
            var weights = _model.ReadVerified();
            var devices = await Devices.DiscoverAsync(Log);
            return Upscaler.Render(image, weights, devices, output, progress, Log, current.Token);
        });
        timer.Stop();
        _outputPath = output;
        Hardware.Text = selected.Name;
        Status.Text = $"已保存 PNG  ·  耗时 {timer.Elapsed.TotalSeconds:0.0} 秒";
        ToolTipService.SetToolTip(ShowOutput, output);
        try
        {
            Result.Source = await PreviewAsync(output);
            Modes.Visibility = Visibility.Visible;
            Split.Value = 50;
            Modes.SelectedItem = Compare;
            UpdateSplit();
        }
        catch (Exception)
        {
            Modes.SelectedItem = Before;
            Modes.Visibility = Visibility.Collapsed;
            Status.Text = "图片已保存，无法载入结果预览。";
        }
    }

    private async void ShowFile(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_batch)
            {
                if (_outputFolder is null) return;
                if (!await Launcher.LaunchFolderAsync(await StorageFolder.GetFolderFromPathAsync(_outputFolder)))
                    throw new IOException("无法打开输出目录。");
                return;
            }
            if (_outputPath is null) return;
            var file = await StorageFile.GetFileFromPathAsync(_outputPath);
            var options = new FolderLauncherOptions();
            options.ItemsToSelect.Add(file);
            if (!await Launcher.LaunchFolderAsync(await file.GetParentAsync(), options))
                throw new IOException("无法打开输出文件夹。");
        }
        catch (Exception ex) { Error(ex); }
    }

    private static async Task<SoftwareBitmapSource> PreviewAsync(string path)
    {
        await using var file = File.OpenRead(path);
        using var stream = file.AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        double scale = Math.Min(1, 4096d / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        var transform = new BitmapTransform
        {
            ScaledWidth = (uint)Math.Max(1, Math.Round(decoder.PixelWidth * scale)),
            ScaledHeight = (uint)Math.Max(1, Math.Round(decoder.PixelHeight * scale))
        };
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
        var preview = new SoftwareBitmapSource();
        await preview.SetBitmapAsync(bitmap);
        return preview;
    }

    private void PositionPreview()
    {
        if (_image is null || Viewport.ActualWidth <= 0 || Viewport.ActualHeight <= 0) return;
        double scale = Math.Min(Viewport.ActualWidth / _image.Width, Viewport.ActualHeight / _image.Height);
        Picture.Width = _image.Width * scale;
        Picture.Height = _image.Height * scale;
        UpdateSplit();
    }

    private void UpdateSplit()
    {
        if (_image is null || double.IsNaN(Picture.Width)) return;
        bool both = Modes.SelectedItem == Compare;
        double cut = Picture.Width * (both ? Split.Value / 100 : Modes.SelectedItem == After ? 0 : 1);
        Reveal.Rect = new Rect(0, 0, cut, Picture.Height);
        RightReveal.Rect = new Rect(cut, 0, Picture.Width - cut, Picture.Height);
        Divider.Margin = new Thickness(Math.Max(0, cut - 1), 0, 0, 0);
        Split.Visibility = Divider.Visibility = both ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ViewportChanged(object sender, SizeChangedEventArgs e) => PositionPreview();
    private void SplitChanged(object sender, RangeBaseValueChangedEventArgs e) => UpdateSplit();
    private void ModeChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs e) => UpdateSplit();
    private void Fit(object sender, RoutedEventArgs e) => Viewport.ChangeView(0, 0, 1);
    private void ZoomIn(object sender, RoutedEventArgs e) => ZoomBy(1.5f);
    private void ZoomOut(object sender, RoutedEventArgs e) => ZoomBy(1 / 1.5f);

    private void ZoomBy(float factor)
    {
        float zoom = Math.Clamp(Viewport.ZoomFactor * factor, 1, 12);
        double relative = zoom / Viewport.ZoomFactor;
        double x = (Viewport.HorizontalOffset + Viewport.ViewportWidth / 2) * relative - Viewport.ViewportWidth / 2;
        double y = (Viewport.VerticalOffset + Viewport.ViewportHeight / 2) * relative - Viewport.ViewportHeight / 2;
        Viewport.ChangeView(Math.Max(x, 0), Math.Max(y, 0), zoom);
    }

    private void ZoomChanged(object sender, ScrollViewerViewChangedEventArgs e) =>
        FitButton.Content = Viewport.ZoomFactor > 1.01 ? $"{Viewport.ZoomFactor:0.0}×" : "适应窗口";
}
