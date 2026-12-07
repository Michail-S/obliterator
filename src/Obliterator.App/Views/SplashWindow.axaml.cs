using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Obliterator.App.Services;

namespace Obliterator.App.Views;

/// <summary>
/// Start-up screen: generated artwork that blends into a panel of its own tone, with the logo,
/// wordmark, the current start-up step and a progress line.
/// </summary>
public partial class SplashWindow : Window
{
    private const double ArtWidth = 750, ArtHeight = 500, TrackWidth = 280;
    private readonly DispatcherTimer _timer;
    private Func<double> _target = () => 0;
    private double _shown;

    public SplashWindow()
    {
        InitializeComponent();

        static IBrush Brush(string hex) => new SolidColorBrush(Color.Parse(hex));
        var panel = SplashArtwork.PanelTop;
        var accent = LogoRenderer.Accent;
        Background = new SolidColorBrush(Color.FromRgb(panel.Red, panel.Green, panel.Blue));
        Wordmark.Text = Brand.Name;
        Wordmark.Foreground = Brush("#16221D");
        Tagline.Text = Brand.Tagline;
        Tagline.Foreground = Brush("#6E7D73");
        StatusText.Foreground = Brush("#3A4740");
        Credit.Foreground = Brush("#8E9A90");
        Track.Background = Brush("#1F16221D");
        Fill.Background = new SolidColorBrush(Color.FromArgb(accent.Alpha, accent.Red, accent.Green, accent.Blue));
        Credit.Text = $"© {Brand.Year} {Brand.Name} · Artwork “{SplashArtwork.Title}”";

        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => Tick());
        Opened += OnOpened;
        Closed += (_, _) => _timer.Stop();
    }

    internal void Attach(StartupRunner runner)
    {
        _target = () => runner.Fraction;
        runner.StatusChanged += text => Dispatcher.UIThread.Post(() => StatusText.Text = text);
        _timer.Start();
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        if (OperatingSystem.IsWindows() && TryGetPlatformHandle()?.Handle is { } hwnd)
            Core.Native.WinNative.SetSquareCorners(hwnd); // Windows 11 rounds them otherwise

        double scale = RenderScaling;
        try
        {
            var bitmap = await Task.Run(() => SplashArtwork.Render(ArtWidth, ArtHeight, scale));
            Art.Source = bitmap;
            Art.Opacity = 1;
        }
        catch
        {
            // The plain panel colour still works as a splash.
        }
    }

    private void Tick()
    {
        double target = _target();
        _shown += (target - _shown) * 0.14;
        if (Math.Abs(target - _shown) < 0.002) _shown = target;
        Fill.Width = TrackWidth * _shown;
    }

    /// <summary>Fills the bar and holds it briefly; the caller then shows the main window and closes this one.</summary>
    public async Task CompleteAsync()
    {
        _target = () => 1;
        _timer.Start();
        var deadline = DateTime.UtcNow.AddMilliseconds(600);
        while (_shown < 0.995 && DateTime.UtcNow < deadline) await Task.Delay(16);
        _shown = 1;
        Tick();
        await Task.Delay(160);
    }
}
