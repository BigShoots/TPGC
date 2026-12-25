using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.Calibration.Automation;
using Tpgc.Lg.Display;

namespace Tpgc.App.ViewModels;

/// <summary>A job in the queue, or a saved recipe.</summary>
public sealed record AutomationJobRow(AutomationJob Job, int Number, string ModeLabel, IReadOnlyList<string> Drift, string DriftSource, bool FromRecipe, bool Locked)
{
    public string Name => Job.Name;
    public string Subtitle => $"{Job.SignalLabel} · {ModeLabel}";
    public string Steps => Job.Steps();
    public bool HasDrift => Drift.Count > 0;
    public string DriftBadge => $"Differs from {(FromRecipe ? "recipe" : "reference")} · {Drift.Count} field{(Drift.Count == 1 ? "" : "s")}";
    public string DriftTip => $"Compared with {DriftSource}:\n" + string.Join("\n", Drift);
    public string Targets => AutomationText.Targets(Job);
    public string Setup => AutomationText.Setup(Job);
    public bool Unlocked => !Locked;
}

/// <summary>Descriptions of a job shared by the queue, the recipes and the results.</summary>
internal static class AutomationText
{
    public static string Targets(AutomationJob job)
    {
        var parts = new List<string>();
        if (job.AutoCal) parts.Add(Inv($"1D LUT ΔE {job.TargetDeltaE:0.##} (ΔE ITP)"));
        parts.Add(job.Gamma switch { "bt1886" => "BT.1886", "2.2" => "Gamma 2.2", "2.4" => "Gamma 2.4", "srgb" => "sRGB", "st2084" => "ST 2084", "hlg" => "HLG", var g => g });
        parts.Add(job.Gamut switch { "bt709" => "BT.709", "p3d65" => "P3-D65", "bt2020" => "BT.2020", var g => g });
        parts.Add(job.White == "custom" ? Inv($"white x {job.WhiteX:0.0000} y {job.WhiteY:0.0000}") : job.White.ToUpperInvariant());
        if (job.PanelToTarget) parts.Add(Inv($"100% white {job.PanelTarget:0.#} cd/m²"));
        if (job.Quality.Enabled) parts.Add(job.Quality.Enforce ? "quality limits enforced" : "quality limits checked");
        return string.Join(" · ", parts);
    }

    public static string Setup(AutomationJob job)
    {
        var parts = job.Settings.Select(s => $"{LgDisplayControls.Items.FirstOrDefault(i => i.Key == s.Key)?.Label ?? s.Key} {s.Value}").ToList();
        if (!job.PanelToTarget) parts.Add($"Panel light {job.PanelValue}");
        parts.Add($"{job.ColorFormat switch { "rgb" => "RGB", "ycc422" => "YCbCr 4:2:2", _ => "YCbCr 4:4:4" }} {(job.FullRange ? "Full" : "Limited")}, {job.BitDepth}-bit");
        parts.Add($"{job.PatchWindow}% window");
        if (job.PanelProtectionOff) parts.Add("panel protection off");
        return string.Join(" · ", parts);
    }

    internal static string Inv(FormattableString text) => FormattableString.Invariant(text);
}

/// <summary>One line of the activity log.</summary>
public sealed record AutomationLogRow(string Time, string Text, AutomationCheckLevel Level)
{
    public bool IsError => Level == AutomationCheckLevel.Error;
    public bool IsWarning => Level == AutomationCheckLevel.Warning;
    public bool IsOk => Level == AutomationCheckLevel.Ok;
}

/// <summary>A figure in the progress box.</summary>
public sealed record AutomationReadout(string Value, string Label);

/// <summary>One job of a run, in the list beside its results.</summary>
public sealed record AutomationRunJobRow(AutomationRun Run, int Index, bool IsCurrent)
{
    public AutomationRunJob Record => Run.Jobs[Index];
    public string Name => $"{Index + 1}. {Record.Job.Name}";
    public string Status => Record.Status.Replace('-', ' ') + (IsCurrent ? " · Current job" : "");
    public string Figure => Record.GreyDeltaE is { } de ? AutomationText.Inv($"ΔE {de:0.00}") : "";
    public string Failure => Record.Failure ?? "";
    public bool HasFailure => Failure.Length > 0;
}

/// <summary>A run in the history list.</summary>
public sealed partial class AutomationHistoryRow(AutomationRun run, bool isOpen) : ObservableObject
{
    public AutomationRun Run { get; } = run;
    public bool IsOpen { get; } = isOpen;
    public string Title => Run.Title();
    public string Subtitle => $"{Run.QueueName} · {Run.Id}";
    public string Note => Run.CheckOnly ? "Readiness check · no calibration performed"
        : Run.Status == AutomationStatus.CompleteWithWarnings ? "Completed with warnings. Open the run for details." : "";
    public bool HasNote => Note.Length > 0;
    public string Failure => Run.Failure ?? "";
    public bool HasFailure => Failure.Length > 0;
    public IReadOnlyList<string> Details => [.. Run.Jobs.Select(j => string.Join("\n",
        j.Job.Name, $"{j.Job.SignalLabel} · {j.Job.PictureMode}", "Outcome: " + j.Status.Replace('-', ' '),
        "Greyscale: " + (j.GreyDeltaE is { } de ? AutomationText.Inv($"ΔE ITP {de:0.00}") : "no result") + $" · 1D LUT uploaded: {(j.Lut1d ? "yes" : "no")}",
        $"3D LUT uploaded: {(j.Lut3d ? "yes" : "no")}" + (j.Peak is { } peak ? AutomationText.Inv($" · Peak {peak:0} cd/m²") : ""),
        "After readings: " + (j.Results.Count(r => !r.Before) is > 0 and var n ? $"{n} saved" : "none")))];
}

/// <summary>A before and after figure of one sweep.</summary>
public sealed record AutomationCompareRow(string Label, string Formula, string BeforeAverage, string BeforeMaximum, string AfterAverage, string AfterMaximum, string Worst, bool Improved);

/// <summary>A chart picture with its title.</summary>
public sealed record AutomationChartRow(string Title, Bitmap Image);

/// <summary>A measured sweep with its charts.</summary>
public sealed record AutomationSectionRow(string Title, string Figure, bool Before, IReadOnlyList<AutomationChartRow> Charts);

/// <summary>Everything a run recorded about one job.</summary>
public sealed partial class AutomationJobDetailViewModel : ObservableObject
{
    private readonly string _folder;

    public AutomationJobDetailViewModel(AutomationRun run, int index, string folder, string modeLabel)
    {
        (Run, Index, _folder) = (run, index, folder);
        var record = Record = run.Jobs[index];
        var job = record.Job;
        Title = job.Name;
        Status = record.Status.Replace('-', ' ') + (record.Finished is { } at ? $" · Results saved {at.ToLocalTime():t}" : "");
        Subtitle = $"{job.SignalLabel} · {modeLabel}";
        Steps = job.Steps();
        Targets = AutomationText.Targets(job);
        Setup = AutomationText.Setup(job);
        Failure = record.Failure is { } failure ? (record.FailedAt is { } stage ? AutomationStages.Label(stage) + ": " : "") + failure : "";
        Warnings = [.. record.Warnings];
        Summary = record.Summary;
        Checks = [.. run.Checks.Where(c => c.Job == index).Concat(record.Checks)];
        Flagged = Checks.Count(c => c.Level is AutomationCheckLevel.Warning or AutomationCheckLevel.Error);
        ChecksTitle = Checks.Count == 0 ? "Checks · none recorded" : Flagged == 0 ? $"Checks · {Checks.Count}" : $"Checks · {Checks.Count}, {Flagged} not verified";
        ManualChecks = [.. job.ManualChecks];
        Compare = [.. record.Results.GroupBy(r => r.Key).Select(g => Comparison(g.LastOrDefault(r => r.Before), g.LastOrDefault(r => !r.Before)))];
        Sections = [.. record.Results.OrderBy(r => r.Before ? 0 : 1).Select(Section)];
        NoReadings = record.IsComplete && record.Results.Count == 0;
        HasReport = record.Report is { } report && File.Exists(Path.Combine(folder, report));
        Signature = SignatureOf(run, index);
    }

    public AutomationRun Run { get; }
    public int Index { get; }
    public AutomationRunJob Record { get; }
    public string Title { get; }
    public string Status { get; }
    public string Subtitle { get; }
    public string Steps { get; }
    public string Targets { get; }
    public string Setup { get; }
    public string Failure { get; }
    public bool HasFailure => Failure.Length > 0;
    public IReadOnlyList<string> Warnings { get; }
    public bool HasWarnings => Warnings.Count > 0;
    public string Summary { get; }
    public bool HasSummary => Summary.Length > 0;
    public IReadOnlyList<AutomationCheck> Checks { get; }
    public int Flagged { get; }
    public string ChecksTitle { get; }
    public IReadOnlyList<string> ManualChecks { get; }
    public IReadOnlyList<AutomationCompareRow> Compare { get; }
    public bool HasCompare => Compare.Count > 0;
    public IReadOnlyList<AutomationSectionRow> Sections { get; }
    public bool NoReadings { get; }
    public bool HasReport { get; }

    /// <summary>Changes when there is something new to show, so an open detail is not rebuilt on every reading.</summary>
    public string Signature { get; }

    internal static string SignatureOf(AutomationRun run, int index)
    {
        var r = run.Jobs[index];
        return $"{run.Id}|{index}|{r.Status}|{r.Results.Count}|{r.Checks.Count}|{r.Warnings.Count}|{r.Failure}|{r.Summary.Length}|{r.Report}|{run.Checks.Count}";
    }

    [RelayCommand]
    private void OpenReport()
    {
        if (Record.Report is { } report) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(_folder, report)) { UseShellExecute = true });
    }

    private static string Text(double? value) => value?.ToString("0.00", CultureInfo.InvariantCulture) ?? "--";

    private static AutomationCompareRow Comparison(AutomationSeriesResult? before, AutomationSeriesResult? after)
    {
        var any = (after ?? before)!;
        return new(any.Label, any.Formula, Text(before?.Average), Text(before?.Maximum), Text(after?.Average), Text(after?.Maximum), any.Worst ?? "",
            before?.Average is { } was && after?.Average is { } now && now < was);
    }

    private AutomationSectionRow Section(AutomationSeriesResult result)
    {
        var charts = new List<AutomationChartRow>();
        foreach (var chart in result.Charts ?? [])
        {
            try
            {
                charts.Add(new(chart.Title, new Bitmap(Path.Combine(_folder, Path.GetFileName(chart.File)))));
            }
            catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException)
            {
                // The picture was removed; the figures still show.
            }
        }
        return new($"{(result.Before ? "Before" : "After")} · {result.Label}", $"{result.Formula} average {Text(result.Average)}, highest {Text(result.Maximum)}"
            + (result.Worst is { } worst ? $" ({worst})" : "") + (result.Peak is { } peak ? AutomationText.Inv($" · peak {peak:0.0} cd/m²") : ""), result.Before, charts);
    }
}
