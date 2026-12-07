using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Obliterator.App.Views;

/// <summary>Small modal dialogs: a confirmation with Cancel / confirm buttons, or a message with OK.</summary>
public static class ConfirmDialog
{
    /// <summary>Asks for confirmation; returns true when the user clicks <paramref name="confirmText"/>.</summary>
    public static Task<bool> ShowAsync(Window owner, string title, string body, string confirmText, bool danger = true) =>
        ShowCoreAsync(owner, title, body, confirmText, danger);

    /// <summary>Shows a message with a single OK button.</summary>
    public static Task ShowInfoAsync(Window owner, string title, string body) =>
        ShowCoreAsync(owner, title, body, confirmText: null, danger: false);

    private static async Task<bool> ShowCoreAsync(Window owner, string title, string body, string? confirmText, bool danger)
    {
        bool result = false;
        var dialog = new Window
        {
            Title = title,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SystemDecorations = SystemDecorations.BorderOnly,
            Background = (Application.Current?.FindResource(Application.Current.ActualThemeVariant, "Surface") as IBrush) ?? Brushes.White,
        };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button
        {
            Content = confirmText is null ? "OK" : "Cancel",
            IsCancel = true,
            IsDefault = confirmText is null,
            MinWidth = 96,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        cancel.Click += (_, _) => dialog.Close();
        buttons.Children.Add(cancel);
        if (confirmText is not null)
        {
            var confirm = new Button { Content = confirmText, IsDefault = true, MinWidth = 110, HorizontalContentAlignment = HorizontalAlignment.Center };
            confirm.Classes.Add(danger ? "danger" : "primary");
            confirm.Click += (_, _) => { result = true; dialog.Close(); };
            buttons.Children.Add(confirm);
        }

        var titleBlock = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap };
        titleBlock.Classes.Add("title");
        var bodyBlock = new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap };
        bodyBlock.Classes.Add("lead");

        dialog.Content = new Border
        {
            Padding = new Thickness(28, 26, 28, 22),
            Child = new StackPanel
            {
                Spacing = 12,
                Children = { titleBlock, bodyBlock, new Border { Height = 8 }, buttons },
            },
        };
        dialog.KeyDown += (_, e) => { if (e.Key == Key.Escape) dialog.Close(); };
        // The window has no title bar, so let it be dragged by its body.
        dialog.PointerPressed += (_, e) => { if (e.GetCurrentPoint(dialog).Properties.IsLeftButtonPressed) dialog.BeginMoveDrag(e); };

        await dialog.ShowDialog(owner);
        return result;
    }
}
