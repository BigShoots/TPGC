using Tpgc.Calibration.Series;

namespace Tpgc.Calibration.Runner;

/// <summary>
/// The rules of a read made by hand (Read Once and Continuous) against the patch selected in the
/// strip: how long the panel still has to settle, whether the white has to be read first, where
/// the reading sits in the readings table and whether a finished sample still belongs to the
/// selection.
/// </summary>
public static class ManualRead
{
    /// <summary>
    /// The settle time still owed before a read: the full <paramref name="settle"/> counted from the
    /// moment the screen last changed, nothing once that has passed or when nothing was shown.
    /// </summary>
    public static TimeSpan SettleRemaining(TimeSpan settle, DateTime? screenChangedAt, DateTime now)
    {
        if (screenChangedAt is not { } changed || settle <= TimeSpan.Zero) return TimeSpan.Zero;
        var elapsed = now - changed;
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        return elapsed >= settle ? TimeSpan.Zero : settle - elapsed;
    }

    /// <summary>True for the step that later steps take as the white of the display.</summary>
    public static bool IsWhite(SeriesStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return step.IsWhiteReference
            || (step.Kind == SeriesStepKind.Greyscale && step.StimulusPercent is >= 100);
    }

    /// <summary>
    /// The white of <paramref name="seriesSteps"/> to read ahead of <paramref name="step"/>, as
    /// a series selection does, when no white has been measured yet and the step is not the white
    /// itself; otherwise null.
    /// </summary>
    public static SeriesStep? WhiteFirst(SeriesStep step, IEnumerable<SeriesStep> seriesSteps, bool haveWhite)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(seriesSteps);
        if (haveWhite || IsWhite(step)) return null;
        var steps = seriesSteps.ToList();
        return steps.FirstOrDefault(s => s.IsWhiteReference)
            ?? steps.Where(s => s.Kind == SeriesStepKind.Greyscale && s.StimulusPercent is >= 100)
                .OrderByDescending(s => s.StimulusPercent).FirstOrDefault();
    }

    /// <summary>
    /// The sort key of a step's row in the readings table, as a series run orders it: greys by
    /// stimulus (dark to bright), every other patch after them in series order.
    /// </summary>
    public static double RowKey(SeriesStep step, IReadOnlyList<SeriesStep> seriesSteps)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(seriesSteps);
        if (step.Kind == SeriesStepKind.Greyscale && step.StimulusPercent is { } level) return level;
        var position = -1;
        for (var i = 0; i < seriesSteps.Count; i++)
        {
            if (seriesSteps[i].Name != step.Name) continue;
            position = i;
            break;
        }
        return 1000.0 + (position >= 0 ? position : seriesSteps.Count);
    }

    /// <summary>
    /// True when a sample read for <paramref name="requested"/> may be kept: the same step is
    /// still selected and the selection was not touched while the meter read
    /// (<paramref name="selectionVersionAtStart"/> equals <paramref name="selectionVersionNow"/>).
    /// A patch picked or re-shown mid-read means the meter saw a mix of two patches.
    /// </summary>
    public static bool StillCurrent(SeriesStep? requested, SeriesStep? current, int selectionVersionAtStart, int selectionVersionNow) =>
        selectionVersionAtStart == selectionVersionNow && requested?.Name == current?.Name;
}
