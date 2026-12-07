using Avalonia;
using Avalonia.Controls;
using Obliterator.App.ViewModels;

namespace Obliterator.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        if (OperatingSystem.IsWindows())
        {
            // The app bar doubles as the title bar; the system caption buttons sit on its right.
            ExtendClientAreaToDecorationsHint = true;
            ExtendClientAreaChromeHints = Avalonia.Platform.ExtendClientAreaChromeHints.PreferSystemChrome;
            ExtendClientAreaTitleBarHeightHint = AppBarHeight;
            AppBarRight.Margin = new Thickness(0, 0, 150, 0);
        }
        else
        {
            AppBarRight.Margin = new Thickness(0, 0, 14, 0);
        }

        PositionChanged += (_, _) => UpdateMaximizedPadding();

        DataContextChanged += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
            {
                vm.Shred.ConfirmAsync = (t, b) => ConfirmDialog.ShowAsync(this, t, b, "Shred");
                vm.Shred.InfoAsync = (t, b) => ConfirmDialog.ShowInfoAsync(this, t, b);
                vm.Autopilot.ConfirmAsync = (t, b) => ConfirmDialog.ShowAsync(this, t, b, "Shred");
                vm.FreeSpace.ConfirmAsync = (t, b) => ConfirmDialog.ShowAsync(this, t, b, "Wipe free space", danger: false);
            }
        };
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty || change.Property == OffScreenMarginProperty || change.Property == ClientSizeProperty)
            UpdateMaximizedPadding();
    }

    /// <summary>
    /// With a custom title bar, Windows places a maximized window ~8 px past every edge of the screen.
    /// Pad the content by exactly that overhang so nothing is cut off (app bar, caption buttons,
    /// scroll bars, the sidebar card).
    /// </summary>
    private void UpdateMaximizedPadding()
    {
        if (WindowState != WindowState.Maximized)
        {
            Padding = default;
            if (OperatingSystem.IsWindows()) ExtendClientAreaTitleBarHeightHint = AppBarHeight;
            return;
        }
        var m = OffScreenMargin;
        double left = m.Left, top = m.Top, right = m.Right, bottom = m.Bottom;
        if (Screens.ScreenFromWindow(this) is { } screen)
        {
            double s = screen.Scaling;
            var wa = screen.WorkingArea;
            double x = Position.X, y = Position.Y, w = ClientSize.Width * s, h = ClientSize.Height * s;
            left = Math.Max(left, (wa.X - x) / s);
            top = Math.Max(top, (wa.Y - y) / s);
            right = Math.Max(right, (x + w - wa.Right) / s);
            bottom = Math.Max(bottom, (y + h - wa.Bottom) / s);
        }
        Padding = new Thickness(Math.Max(0, left), Math.Max(0, top), Math.Max(0, right), Math.Max(0, bottom));
        // The draggable caption ends at WindowDecorationMargin.Top, which is the hint minus the
        // off-screen margin; size the hint so the caption still covers the whole visible app bar.
        if (OperatingSystem.IsWindows()) ExtendClientAreaTitleBarHeightHint = AppBarHeight + Padding.Top + OffScreenMargin.Top;
    }

    private const double AppBarHeight = 44;
}
