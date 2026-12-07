using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Obliterator.App.Services;
using Obliterator.Core.Settings;

namespace Obliterator.App.ViewModels;

/// <summary>
/// The first-run setup: why shredding matters, how it works and what it can't reach, then three questions and
/// a summary. The explanations come first so the questions make sense. Answers are applied together when the
/// last question is answered; until then only the theme changes, because it previews live.
/// </summary>
public sealed partial class OnboardingViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly OnboardingStep[] _steps;
    private readonly bool _isReplay;

    public WelcomeStep Welcome { get; } = new();
    public WhyStep Why { get; } = new();
    public HowStep How { get; } = new();
    public LimitsStep Limits { get; }
    public LevelStep Level { get; }
    public BinStep Bin { get; }
    public SetupStep Setup { get; }
    public DoneStep Done { get; } = new();

    public IReadOnlyList<ProgressSegment> Segments { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoBack), nameof(CanSkip), nameof(ShowProgress))]
    private OnboardingStep _current;

    /// <summary>The answers are applied on the way into the summary, so there is no going back from it.</summary>
    public bool CanGoBack => Index > 0 && Current is not DoneStep;
    public bool CanSkip => Current is not DoneStep;
    public bool ShowProgress => Current.ProgressLabel is not null;

    /// <summary>When replayed from Preferences everything is already set up, so leaving early just closes it.</summary>
    public string SkipText => _isReplay ? "Close" : "Skip setup";

    /// <summary>Raised when the user leaves the setup, finished or not.</summary>
    public event Action? Closed;

    internal OnboardingViewModel(AppServices services)
    {
        _services = services;
        _isReplay = services.Store.Settings.OnboardingDone;
        Limits = new LimitsStep(services);
        Level = new LevelStep(services);
        Bin = new BinStep(services);
        Setup = new SetupStep(services, firstRun: !_isReplay);
        _steps = [Welcome, Why, How, Limits, Level, Bin, Setup, Done];
        Segments = _steps.Where(s => s.ProgressLabel is not null).Select(s => new ProgressSegment(s.ProgressLabel!)).ToList();
        _current = Welcome;
        UpdateSegments();
    }

    private int Index => Array.IndexOf(_steps, Current);

    [RelayCommand]
    private void Next()
    {
        if (Current is DoneStep)
        {
            Closed?.Invoke();
            return;
        }
        if (Current is SetupStep) Apply();
        GoTo(Index + 1);
    }

    [RelayCommand]
    private void Back()
    {
        if (CanGoBack) GoTo(Index - 1);
    }

    [RelayCommand]
    private void Skip()
    {
        // Leaving early keeps the current settings: the recommended defaults on a first run. It still counts
        // as seen, so the setup doesn't come back on every launch; Preferences can replay it.
        if (!_services.Store.Settings.OnboardingDone) _services.Store.Update(s => s.OnboardingDone = true);
        Closed?.Invoke();
    }

    private void GoTo(int index)
    {
        var step = _steps[Math.Clamp(index, 0, _steps.Length - 1)];
        if (step is SetupStep setup) setup.SuggestStartAtLogin(Bin.Mode != TrashMode.Off);
        Current = step;
        step.OnShown();
        UpdateSegments();
    }

    private void UpdateSegments()
    {
        int current = Index, segment = 0;
        for (int i = 0; i < _steps.Length; i++)
        {
            if (_steps[i].ProgressLabel is null) continue;
            Segments[segment].IsDone = i < current;
            Segments[segment].IsCurrent = i == current;
            segment++;
        }
    }

    /// <summary>Saves the answers, installs or removes the shortcuts, and fills in the summary with what actually happened.</summary>
    private void Apply()
    {
        var choices = new FirstRunChoices(Level.Method.Id, Level.Verify, Bin.Mode, Bin.Grace.Amount, Bin.Grace.Unit);
        _services.Store.Update(s =>
        {
            choices.ApplyTo(s, DateTime.UtcNow);
            s.OnboardingDone = true;
        });
        _services.Autopilot.Reconfigure();

        var problems = new List<string>();
        var integration = _services.Integration;
        string target = _services.IntegrationTarget;
        bool contextMenu = Setup.ContextMenu, startAtLogin = Setup.StartAtLogin;
        TrySet(problems, "the right-click menu", contextMenu, integration.IsContextMenuEnabled,
            on => integration.SetContextMenu(on, target), s => s.ContextMenu = contextMenu);
        TrySet(problems, "starting with your computer", startAtLogin, integration.IsStartAtLoginEnabled,
            on => integration.SetStartAtLogin(on, target), s => s.StartAtLogin = startAtLogin);

        // Report what is in place now, not what was asked for, in case a change above failed.
        bool menuOn = SetupStep.SafeGet(integration.IsContextMenuEnabled);
        bool loginOn = SetupStep.SafeGet(integration.IsStartAtLoginEnabled);
        var method = Level.Method;
        SummaryRow[] summary =
        [
            new("Security level", $"Level {method.Level} · {method.LevelName}, {method.Name}{(Level.Verify ? ", verified" : "")}"),
            new(OsTerms.Bin, Bin.Mode switch
            {
                TrashMode.Instant => "Shredded as soon as you delete something",
                TrashMode.OlderThan => $"Shredded after {Bin.Grace.Label}",
                TrashMode.Interval => "Shredded on your schedule",
                _ => "Works as usual. Shred it by hand any time",
            }),
            new("Right-click menu", menuOn ? "“Shred permanently” added" : "Off"),
            new("Start with my computer", loginOn ? "On, in the tray" : "Off"),
            new("Appearance", Setup.ThemeName),
        ];
        Done.Show(summary, problems, menuOn);
    }

    private void TrySet(List<string> problems, string what, bool want, Func<bool> isOn, Action<bool> set, Action<AppSettings> remember)
    {
        try
        {
            // Only touch the system when the answer differs from what is installed, so replaying the setup
            // doesn't rewrite registry keys or desktop files for nothing.
            if (isOn() != want) set(want);
            _services.Store.Update(remember);
        }
        catch (Exception ex)
        {
            problems.Add($"Couldn't turn {(want ? "on" : "off")} {what} ({ex.Message.TrimEnd('.')}). You can try again under Integrations.");
        }
    }
}
