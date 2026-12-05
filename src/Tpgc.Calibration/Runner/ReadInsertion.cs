using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Runner;

/// <summary>
/// Pattern insertion before single reads that are not part of a series (LG Auto Cal passes such as the
/// Dolby Vision profile and the Shadow Fix), on the reference worker's schedule: a time insertion when
/// none has run yet or its interval has passed, and a patch insertion every N reads. Each insertion is a
/// full-field grey for its duration, then black for half a second; after any insertion the panel gets
/// another 0.4 s before the measurement patch.
/// </summary>
public sealed class ReadInsertion
{
    private readonly PatchInsertion? _byTime;
    private readonly PatchInsertion? _byPatch;
    private readonly Func<DateTime> _clock;
    private DateTime? _lastTime;
    private int _reads;

    public ReadInsertion(PatchInsertion? byTime, PatchInsertion? byPatch, Func<DateTime>? clock = null)
    {
        _byTime = byTime;
        _byPatch = byPatch;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    /// <summary>The insertions due before the next read, in the order they are shown. Advances the schedule.</summary>
    public IReadOnlyList<PatchInsertion> Due()
    {
        var due = new List<PatchInsertion>(2);
        var now = _clock();
        if (_byTime is { } byTime && (_lastTime is null || now - _lastTime.Value >= byTime.Every))
        {
            due.Add(byTime);
            _lastTime = now;
        }
        if (_byPatch is { EveryPatches: > 0 } byPatch)
        {
            _reads++;
            if (_reads % byPatch.EveryPatches == 0) due.Add(byPatch);
        }
        return due;
    }

    /// <summary>Shows the insertions due before a read of <paramref name="like"/>. Returns true when any were shown.</summary>
    public async Task<bool> RunAsync(Func<PatchRequest, CancellationToken, Task> show, PatchRequest like, CancellationToken cancellationToken,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(show);
        ArgumentNullException.ThrowIfNull(like);
        delay ??= Task.Delay;
        var due = Due();
        if (due.Count == 0) return false;
        var field = like with { WindowPercent = 100, AplPercent = null };
        foreach (var insert in due)
        {
            await show(SeriesRunner.Grey(field, insert.LevelPercent) with { Name = "Insert" }, cancellationToken).ConfigureAwait(false);
            if (insert.Duration > TimeSpan.Zero) await delay(insert.Duration, cancellationToken).ConfigureAwait(false);
            await show(SeriesRunner.InsertionBlackPatch(field), cancellationToken).ConfigureAwait(false);
            await delay(SeriesRunner.InsertionBlack, cancellationToken).ConfigureAwait(false);
        }
        await delay(SeriesRunner.AfterInsertion, cancellationToken).ConfigureAwait(false);
        return true;
    }
}
