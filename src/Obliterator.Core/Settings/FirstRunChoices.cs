namespace Obliterator.Core.Settings;

/// <summary>
/// The answers from the first-run setup. They are applied in one go when the user finishes, so backing out
/// half-way (closing the window, or "Skip") never leaves a partly changed configuration behind.
/// </summary>
public sealed record FirstRunChoices(string MethodId, bool Verify, TrashMode TrashMode, int TrashAmount, TimeUnitKind TrashUnit)
{
    /// <summary>Choices that leave <paramref name="settings"/> exactly as they are.</summary>
    public static FirstRunChoices From(AppSettings settings) =>
        new(settings.Method.Id, settings.Verify, settings.TrashMode, settings.TrashAmount, settings.TrashUnit);

    public void ApplyTo(AppSettings settings, DateTime nowUtc)
    {
        settings.MethodId = WipeMethods.FromId(MethodId).Id;
        settings.Verify = Verify;
        // The age is only asked for with the grace-period mode. A schedule keeps the interval it was given on
        // the Trash autopilot page, and Off / Instant keep the stored age for the next time it is needed.
        if (TrashMode == TrashMode.OlderThan)
        {
            settings.TrashAmount = Math.Max(1, TrashAmount);
            settings.TrashUnit = TrashUnit;
        }
        settings.SetTrashMode(TrashMode, nowUtc);
    }
}
