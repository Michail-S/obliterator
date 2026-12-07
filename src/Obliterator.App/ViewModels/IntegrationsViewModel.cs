using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Obliterator.App.Services;

namespace Obliterator.App.ViewModels;

public sealed partial class IntegrationsViewModel : ObservableObject
{
    private readonly AppServices _services;
    private bool _loading;

    public bool IsWindows { get; } = OperatingSystem.IsWindows();
    public string ContextMenuTargets => _services.Integration.ContextMenuTargets;
    public string ContextMenuHint => IsWindows
        ? "Adds “Shred permanently” when you right-click files and folders. On Windows 11 it's under “Show more options” (or Shift + right-click)."
        : "Adds “Shred permanently” to the right-click menu of " + ContextMenuTargets + ". Restart your file manager once after enabling.";
    public string LoginHint => IsWindows
        ? "Starts quietly in the tray so the Recycle Bin autopilot keeps working."
        : "Starts quietly in the tray so the Trash autopilot keeps working.";

    [ObservableProperty] private bool _contextMenu;
    [ObservableProperty] private bool _startAtLogin;
    [ObservableProperty] private bool _runInBackground;
    [ObservableProperty] private bool _isInstalled;
    [ObservableProperty] private bool _runningFromInstall;
    [ObservableProperty] private string _installPath = "";
    [ObservableProperty] private string _message = "";

    public bool ShowInstallCard => !RunningFromInstall;

    internal IntegrationsViewModel(AppServices services)
    {
        _services = services;
        Load();
    }

    public void Load()
    {
        _loading = true;
        var i = _services.Integration;
        ContextMenu = SafeGet(i.IsContextMenuEnabled);
        StartAtLogin = SafeGet(i.IsStartAtLoginEnabled);
        RunInBackground = _services.Store.Settings.RunInBackground;
        IsInstalled = i.IsInstalled;
        RunningFromInstall = i.IsRunningFromInstallLocation;
        InstallPath = i.InstallPath;
        OnPropertyChanged(nameof(ShowInstallCard));
        _loading = false;
    }

    private static bool SafeGet(Func<bool> f) { try { return f(); } catch { return false; } }

    partial void OnContextMenuChanged(bool value)
    {
        if (_loading) return;
        Run(() =>
        {
            _services.Integration.SetContextMenu(value, _services.IntegrationTarget);
            _services.Store.Update(s => s.ContextMenu = value);
        }, value ? "Context menu added." : "Context menu removed.");
    }

    partial void OnStartAtLoginChanged(bool value)
    {
        if (_loading) return;
        Run(() =>
        {
            _services.Integration.SetStartAtLogin(value, _services.IntegrationTarget);
            _services.Store.Update(s => s.StartAtLogin = value);
        }, value ? "Obliterator will start with your session." : "Won't start automatically anymore.");
    }

    partial void OnRunInBackgroundChanged(bool value)
    {
        if (_loading) return;
        _services.Store.Update(s => s.RunInBackground = value);
        App.Current?.UpdateTray();
    }

    [RelayCommand]
    private void Install()
    {
        Run(() =>
        {
            _services.Integration.Install(App.LoadIconPng());
            // Re-point existing integrations at the installed copy.
            if (ContextMenu) _services.Integration.SetContextMenu(true, _services.Integration.InstallPath);
            if (StartAtLogin) _services.Integration.SetStartAtLogin(true, _services.Integration.InstallPath);
        }, "Installed. You can delete the downloaded file; menus and autostart now use the installed copy.");
        Load();
    }

    private void Run(Action action, string success)
    {
        try { action(); Message = success; }
        catch (Exception ex)
        {
            Message = "Couldn't change that: " + ex.Message;
            Load();
        }
    }
}
