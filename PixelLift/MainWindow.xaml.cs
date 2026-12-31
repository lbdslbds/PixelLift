using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace PixelLift;

public sealed partial class MainWindow : Window
{
    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitle);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        double dpi = GetDpiForWindow(Win32Interop.GetWindowFromWindowId(AppWindow.Id)) / 96d;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int w = Math.Min((int)(1080 * dpi), area.Width - 32);
        int h = Math.Min((int)(704 * dpi), area.Height - 32);
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = Math.Min(w, (int)(780 * dpi));
            presenter.PreferredMinimumHeight = Math.Min(h, (int)(530 * dpi));
        }
        Root.ActualThemeChanged += (_, _) => MatchCaption();
        Editor.Initialize(this);
        MatchCaption();
        AppWindow.Closing += (_, e) => e.Cancel = Editor.RequestClose();
    }

    public void ApplyTheme(ElementTheme theme)
    {
        Root.RequestedTheme = theme;
        MatchCaption();
    }

    private void MatchCaption() => AppWindow.TitleBar.PreferredTheme =
        Root.ActualTheme == ElementTheme.Dark ? TitleBarTheme.Dark : TitleBarTheme.Light;

    private void ToggleSettings(object sender, RoutedEventArgs e) => Editor.ToggleSettings();
    private void ToggleMode(object sender, RoutedEventArgs e) => Editor.ToggleMode();

    internal void UpdateNavigation(bool settings, bool busy, bool batch)
    {
        ModeButton.Visibility = settings ? Visibility.Collapsed : Visibility.Visible;
        ModeButton.IsEnabled = !busy;
        ModeIcon.Glyph = batch ? "\uEB9F" : "\uE8FD";
        ModeLabel.Text = batch ? "单图处理" : "批量处理";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ModeButton, ModeLabel.Text);
        SettingsButton.IsEnabled = !busy;
        NavLabel.Text = settings ? "返回" : "设置";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(SettingsButton, NavLabel.Text);
        NavIcon.Glyph = settings ? "\uE72B" : "\uE713";
    }
}
