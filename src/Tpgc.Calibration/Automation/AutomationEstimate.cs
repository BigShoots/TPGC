using Tpgc.Calibration.Lut;

namespace Tpgc.Calibration.Automation;

/// <summary>Time left, from the durations earlier runs of the same kind of step took.</summary>
public static class AutomationEstimate
{
    /// <summary>Seconds left for the current job and the whole batch, as low and high.</summary>
    public sealed record Left((double Low, double High) Job, (double Low, double High) Batch, bool FromHistory);

    // What the duration of a step depends on.
    private static string Kind(AutomationJob job, AutomationStage stage) => stage switch
    {
        AutomationStage.Calibrate => $"{stage}|{job.Signal}|{job.Plan}|{job.DarkDetail}|{job.RunsShadowFix}|{(job.Lut == "lattice" ? job.Lattice : "")}",
        AutomationStage.Before => $"Sweeps|{job.Mode != Tpgc.Core.Patterns.SignalMode.Sdr}|{string.Join(",", job.BeforeSeries.Order())}",
        AutomationStage.After => $"Sweeps|{job.Mode != Tpgc.Core.Patterns.SignalMode.Sdr}|{string.Join(",", job.AfterSeries.Order())}",
        AutomationStage.PanelLight => $"{stage}|{job.PanelToTarget}",
        _ => stage.ToString(),
    };

    /// <summary>A starting figure in seconds for a step that has not been timed on this TV yet.</summary>
    public static double Typical(AutomationJob job, AutomationStage stage)
    {
        bool hdr = job.Signal != "sdr";
        double Sweeps(List<string> keys) => keys.Sum(k => k switch { "21" => hdr ? 200 : 130, "classic" => hdr ? 250 : 160, _ => hdr ? 200 : 130 });
        switch (stage)
        {
            case AutomationStage.Select: return 30;
            case AutomationStage.Settings: return 25;
            case AutomationStage.Before: return Sweeps(job.BeforeSeries);
            case AutomationStage.After: return Sweeps(job.AfterSeries) + (job.AutoCal ? CalibrationLevels.RestSeconds(hdr) + 25 : 0);
            case AutomationStage.Reset: return 60;
            case AutomationStage.PanelLight: return job.PanelToTarget ? 60 : 20;
            case AutomationStage.ApplyAll: return 20;
            case AutomationStage.Save: return 3;
        }
        double minutes = (hdr ? 18 : 15) + (job.DarkDetail ? 20 : 0);
        if (job.Signal == "dv") return (minutes + 2 + (job.RunsShadowFix ? 8 : 0)) * 60;
        var plan = job.Plan;
        minutes += plan.Method switch { "skeleton" => 5, "hybrid3" => 7, "hybrid5" => 17, "hybrid9" => 80, "lattice" => job.Lattice switch { "cube3" => 4, "cube9" => 75, _ => 14 }, _ => 1 };
        if (job is { Signal: "hdr10", ShadowFix: true }) minutes += 5;
        if (plan.Tune) minutes += plan.IsThorough ? hdr ? 40 : 34 : hdr ? 15 : 6;
        return minutes * 60;
    }

    /// <summary>What is left of a running batch, or null when nothing is running.</summary>
    public static Left? For(AutomationRun run, IEnumerable<AutomationRun> history, DateTimeOffset now, double stageFraction = 0)
    {
        if (run.Status != AutomationStatus.Running || run.ActiveJob is not { } active) return null;
        var known = history.Append(run).SelectMany(r => r.Jobs)
            .SelectMany(j => j.StageSeconds.Where(s => Enum.TryParse<AutomationStage>(s.Key, out _)).Select(s => (Key: Kind(j.Job, Enum.Parse<AutomationStage>(s.Key)), s.Value)))
            .GroupBy(s => s.Key).ToDictionary(g => g.Key, g => Median([.. g.Select(s => s.Value)]));
        bool learned = false;
        (double Low, double High) Of(AutomationRunJob job, AutomationStage stage)
        {
            double low, high;
            if (known.TryGetValue(Kind(job.Job, stage), out var seconds)) (low, high, learned) = (seconds * .85, seconds * 1.2, true);
            else (low, high) = (Typical(job.Job, stage) * .75, Typical(job.Job, stage) * 1.5);
            if (job != run.Jobs[active] || stage != run.Stage || run.StageStarted is not { } started) return (low, high);
            double elapsed = Math.Max(0, (now - started).TotalSeconds);
            // Measured progress is better than any earlier figure once enough of the step is done.
            if (stageFraction is > .15 and < 1)
            {
                double left = elapsed / stageFraction * (1 - stageFraction);
                return (left * .8, left * 1.3);
            }
            return (Math.Max(0, low - elapsed), Math.Max(low * .1, high - elapsed));
        }
        (double Low, double High) Sum(IEnumerable<AutomationRunJob> jobs) => jobs
            .SelectMany(j => AutomationStages.For(j.Job).Except(j.Done).Select(s => Of(j, s)))
            .Aggregate((Low: 0d, High: 0d), (a, b) => (a.Low + b.Low, a.High + b.High));
        var current = Sum([run.Jobs[active]]);
        var rest = Sum(run.Jobs.Skip(active + 1).Where(j => !j.IsComplete));
        return new(current, (current.Low + rest.Low, current.High + rest.High), learned);
    }

    private static double Median(List<double> values)
    {
        values.Sort();
        return values.Count % 2 == 1 ? values[values.Count / 2] : (values[values.Count / 2 - 1] + values[values.Count / 2]) / 2;
    }

    /// <summary>"5–10 min" or "1–1.5 h", rounded outwards so the text stays calm.</summary>
    public static string Range((double Low, double High) seconds)
    {
        static double Minutes(double value, bool up)
        {
            double m = Math.Max(1, up ? Math.Ceiling(value / 60) : Math.Floor((value + 1) / 60));
            double step = m >= 60 ? 30 : m >= 10 ? 5 : 1;
            return Math.Max(1, (up ? Math.Ceiling(m / step) : Math.Floor(m / step)) * step);
        }
        static string Unit(double m) => m < 60 ? $"{m:0} min" : FormattableString.Invariant($"{m / 60:0.#} h");
        double low = Minutes(seconds.Low, false), high = Math.Max(Minutes(seconds.High, true), low);
        if (Unit(low) == Unit(high)) return Unit(low);
        if (high < 60) return $"{low:0}–{high:0} min";
        return low >= 60 ? $"{Unit(low)[..^2]}–{Unit(high)}" : $"{Unit(low)}–{Unit(high)}";
    }

    /// <summary>Whole minutes: "7m" or "1h 05m".</summary>
    public static string Clock(TimeSpan time) => time.TotalHours >= 1 ? $"{(int)time.TotalHours}h {time.Minutes:00}m" : $"{Math.Max(0, (int)time.TotalMinutes)}m";
}
