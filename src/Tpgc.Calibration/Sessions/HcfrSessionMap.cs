using System.Globalization;
using Tpgc.Calibration.Series;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Sessions;

/// <summary>What an HCFR export wrote, and what it could not represent.</summary>
public sealed record HcfrExport(ChcDocument Document, IReadOnlyList<string> Sources, IReadOnlyList<string> Warnings);

/// <summary>Runs rebuilt from an HCFR document, the signal mode its preferences name, and what was read.</summary>
public sealed record HcfrImport(IReadOnlyList<SessionRecord> Records, SignalMode Signal, string? RgbRange, int Measurements);

/// <summary>
/// Maps TPGC runs to and from the measurement groups of an HCFR document, the way the PGenerator+
/// Session card does: greyscale on HCFR's evenly spaced ladder, the six saturation sweeps, the
/// ColorChecker Classic slots, the primaries and secondaries, and anything else as free measurements.
/// </summary>
public static class HcfrSessionMap
{
    /// <summary>The 24 ColorChecker Classic slots of an HCFR document (colour checker mode 0).</summary>
    public static readonly string[] ClassicSlots =
    [
        "Black", "Gray 35", "Gray 50", "Gray 65", "Gray 80", "White", "Dark Skin", "Light Skin", "Blue Sky", "Foliage", "Blue Flower", "Bluish Green",
        "Orange", "Purplish Blue", "Moderate Red", "Purple", "Yellow Green", "Orange Yellow", "Blue", "Green", "Red", "Yellow", "Magenta", "Cyan",
    ];

    private static readonly (string Fixed, string Name, string Hue)[] FixedColours =
    [
        ("redPrimary", "100% Red", "red"), ("greenPrimary", "100% Green", "green"), ("bluePrimary", "100% Blue", "blue"),
        ("cyanSecondary", "100% Cyan", "cyan"), ("magentaSecondary", "100% Magenta", "magenta"), ("yellowSecondary", "100% Yellow", "yellow"),
    ];

    private static ChcColor Color(SessionReading r) => new(r.X, r.Y, r.Z);

    /// <summary>Builds a document from the newest greyscale, saturation and colour runs of a signal mode.</summary>
    /// <param name="records">Runs to choose from, any order.</param>
    /// <param name="rgbRange">"limited" or "full": the generator range HCFR records.</param>
    public static HcfrExport Export(IEnumerable<SessionRecord> records, SignalMode signal, string rgbRange, DateTimeOffset now)
    {
        var mine = records.Where(r => r.Signal == signal && r.Readings.Count > 0).OrderByDescending(r => r.Started).ToList();
        var grey = mine.FirstOrDefault(r => r.Type == "greyscale");
        var sat = mine.FirstOrDefault(r => r.Type == "saturations");
        var colors = mine.FirstOrDefault(r => r.Type == "colors");
        if (grey is null && sat is null && colors is null) throw new InvalidOperationException("No greyscale, saturation or colour runs match this signal mode.");
        var doc = new ChcDocument { GeneratorRange = rgbRange };
        var warnings = new List<string>();
        var sources = new[] { grey, sat, colors }.Where(r => r is not null).Select(r => r!.Title).ToList();

        // Greyscale on an evenly spaced ladder; slots without a reading stay blank.
        var greys = (grey?.Readings ?? []).Where(r => r.Kind == SeriesStepKind.Greyscale && r.StimulusPercent is not null)
            .GroupBy(r => Math.Round(r.StimulusPercent!.Value, 3)).Select(g => g.Last()).OrderBy(r => r.StimulusPercent).ToList();
        SessionReading? black = greys.FirstOrDefault(r => Math.Abs(r.StimulusPercent!.Value) < 0.05);
        SessionReading? white = greys.LastOrDefault(r => r.StimulusPercent >= 99);
        if (greys.Count > 0)
        {
            int slots = Ladder(greys.Select(r => r.StimulusPercent!.Value).ToList());
            if (slots > 0)
            {
                doc.Grayscale = Enumerable.Repeat(ChcColor.Invalid, slots).ToList();
                foreach (var r in greys) doc.Grayscale[(int)Math.Round(r.StimulusPercent!.Value * (slots - 1) / 100.0)] = Color(r);
                if (slots != greys.Count) warnings.Add($"Grayscale has {greys.Count} of {slots} readings; empty stimulus slots are preserved and will appear blank in HCFR.");
            }
            else
            {
                doc.Free.AddRange(greys.Select(Color));
                warnings.Add("The greyscale steps are not evenly spaced, so they were exported as HCFR free measurements.");
            }
        }

        // Saturation sweeps: 0..100 % in five steps; a 25..100 % sweep gets a blank 0 %.
        foreach (var hue in ChcDocument.SaturationNames)
        {
            var list = (sat?.Readings ?? []).Where(r => r.Kind == SeriesStepKind.Saturation && r.Name.StartsWith(hue, StringComparison.OrdinalIgnoreCase))
                .OrderBy(r => r.SaturationPercent ?? 0).Select(Color).ToList();
            if (list.Count == 4) list.Insert(0, ChcColor.Invalid);
            doc.Saturations[hue] = list;
        }
        if (sat is not null && !sat.Title.Contains("constant", StringComparison.OrdinalIgnoreCase) && !sat.Title.Contains("HCFR", StringComparison.OrdinalIgnoreCase))
            warnings.Add("This saturation sweep uses variable luminance; use the constant-luminance (HCFR) sweep for directly comparable intermediate Delta E values.");

        // ColorChecker Classic slots.
        var colorReadings = (colors?.Readings ?? []).Where(r => r.Kind == SeriesStepKind.ColorChecker).ToList();
        var byName = colorReadings.GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);
        bool classic = ClassicSlots.Count(byName.ContainsKey) >= 20;
        if (classic)
        {
            // Native SDR neutral chips use other stimuli than HCFR's fixed GCD greys; HDR and the GCD set match.
            bool greysFit = signal != SignalMode.Sdr || (colors?.Title.Contains("GCD", StringComparison.OrdinalIgnoreCase) ?? false);
            for (int i = 0; i < ClassicSlots.Length; i++)
            {
                if (!byName.TryGetValue(ClassicSlots[i], out var r)) continue;
                if (i is >= 1 and <= 4 && !greysFit) doc.Free.Add(Color(r));
                else doc.ColorChecker.Add(new ChcIndexedColor(i, Color(r)));
            }
            if (!greysFit) warnings.Add("The SDR neutral chips (Gray 35 to 80) use other stimuli than HCFR's fixed GCD greys and were kept as free measurements.");
        }
        else if (colorReadings.Count > 0)
        {
            doc.Free.AddRange(colorReadings.Select(Color));
            warnings.Add("This colour set has no HCFR Classic slots, so its readings were exported as HCFR free measurements.");
        }
        doc.ColorCheckerMaster = doc.ColorChecker.Select(c => c with { }).ToList();

        // Primaries and secondaries: the colour run's full patches, else the 100 % saturation step.
        foreach (var (key, name, hue) in FixedColours)
        {
            var r = colors?.Readings.LastOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && x.Kind is SeriesStepKind.Primary or SeriesStepKind.Secondary)
                ?? sat?.Readings.LastOrDefault(x => x.Kind == SeriesStepKind.Saturation && x.Name.StartsWith(hue, StringComparison.OrdinalIgnoreCase) && x.SaturationPercent >= 99.5);
            if (r is not null) doc.Fixed[key] = Color(r);
        }
        if (black is not null) doc.Fixed["onOffBlack"] = Color(black);
        if (white is not null) doc.Fixed["onOffWhite"] = Color(white);
        var prime = sat?.Readings.FirstOrDefault(r => r.Kind == SeriesStepKind.Reference && r.Name.StartsWith("White", StringComparison.OrdinalIgnoreCase)) ?? white;
        if (prime is not null) doc.Fixed["primeWhite"] = Color(prime);

        bool pq = signal is SignalMode.Hdr10 or SignalMode.DolbyVision;
        var p = doc.Preferences;
        p.ColorStandard = signal == SignalMode.Sdr ? 2 : 7;
        p.GammaOffsetType = pq ? 5 : signal == SignalMode.Hlg ? 7 : 4;
        p.MasterMaxLuminance = pq ? 1000 : 100;
        p.TargetMaxLuminance = white?.Y > 0 ? white.Y : p.MasterMaxLuminance;
        p.TargetMinLuminance = black?.Y ?? 0;
        p.ContentMaxLuminance = p.MasterMaxLuminance;
        if (black is not null) p.UserBlack = Color(black);
        if (signal == SignalMode.DolbyVision) warnings.Add("Dolby Vision transport is not representable in CHC; analyse this session as PQ.");
        if (doc.Free.Count > 0) warnings.Add($"{doc.Free.Count} HCFR free measurements written; stimulus RGB is not retained by CHC.");
        doc.Notes = "Calibration by: \r\nDisplay: \r\nNote: Exported from TPGC " + now.ToString("s", CultureInfo.InvariantCulture) + "; "
            + SignalLabel(signal) + "; RGB " + rgbRange + "." + (warnings.Count > 0 ? " " + string.Join(" ", warnings) : "") + "\r\n";
        return new HcfrExport(doc, sources, warnings);
    }

    /// <summary>The number of evenly spaced slots (0..100 %) every stimulus falls on, or 0.</summary>
    public static int Ladder(IReadOnlyList<double> stimuli)
    {
        if (stimuli.Count == 0) return 0;
        for (int n = Math.Max(2, stimuli.Count); n <= 101; n++)
        {
            double step = 100.0 / (n - 1);
            if (stimuli.All(s => Math.Abs(s / step - Math.Round(s / step)) * step < 0.05)) return n;
        }
        return 0;
    }

    private static string SignalLabel(SignalMode signal) => signal switch
    {
        SignalMode.Hdr10 => "HDR10",
        SignalMode.Hlg => "HLG",
        SignalMode.DolbyVision => "DV",
        _ => "SDR",
    };

    /// <summary>The signal mode an HCFR document was analysed in (from its gamma type).</summary>
    public static SignalMode SignalOf(ChcDocument doc) => doc.Preferences.GammaOffsetType switch
    {
        5 => SignalMode.Hdr10,
        7 => SignalMode.Hlg,
        8 or 9 => SignalMode.DolbyVision,
        _ => SignalMode.Sdr,
    };

    private static SessionReading FromStep(SeriesStep step, ChcColor c, DateTimeOffset time) => new()
    {
        Name = step.Name,
        Kind = step.Kind,
        StimulusPercent = step.StimulusPercent,
        SaturationPercent = step.SaturationPercent,
        R = step.Patch.R,
        G = step.Patch.G,
        B = step.Patch.B,
        InputMax = step.Patch.InputMax,
        WindowPercent = step.Patch.WindowPercent,
        X = c.X,
        Y = c.Y,
        Z = c.Z,
        TargetX = step.TargetChromaticity?.X,
        TargetY = step.TargetChromaticity?.Y,
        TargetRelativeLuminance = step.TargetRelativeLuminance,
        TargetLuminance = step.TargetLuminance,
        Time = time,
    };

    private static SessionReading Grey(string name, double stimulus, ChcColor c, SignalMode signal, DateTimeOffset time)
    {
        int max = signal == SignalMode.Sdr ? 255 : 1023;
        double code = Math.Round(stimulus / 100.0 * max, 3);
        return new SessionReading { Name = name, Kind = SeriesStepKind.Greyscale, StimulusPercent = stimulus, R = code, G = code, B = code, InputMax = max, X = c.X, Y = c.Y, Z = c.Z, Time = time };
    }

    /// <summary>Turns a document into TPGC runs: greyscale (and near black/white), saturations, colours and free measurements.</summary>
    public static HcfrImport Import(ChcDocument doc, string label, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var signal = SignalOf(doc);
        var records = new List<SessionRecord>();
        int count = 0;
        SessionRecord Run(string type, string title, List<SessionReading> readings, int offset) => new()
        {
            Title = title,
            Type = type,
            Signal = signal,
            Started = now.AddMilliseconds(offset),
            Completed = true,
            Generator = "HCFR import",
            Meter = label,
            Notes = "Imported from " + label + (doc.GeneratorRange is { } range ? " (generator RGB " + range + ")" : ""),
            Readings = readings,
        };

        var grey = new List<SessionReading>();
        for (int i = 0; i < doc.Grayscale.Count; i++)
        {
            if (!doc.Grayscale[i].Valid) continue;
            double s = doc.Grayscale.Count > 1 ? i * 100.0 / (doc.Grayscale.Count - 1) : 0;
            grey.Add(Grey(s.ToString("0.#", CultureInfo.InvariantCulture) + "%", s, doc.Grayscale[i], signal, now));
        }
        if (grey.Count > 0) records.Add(Run("greyscale", "HCFR " + label + " greyscale", grey, 0));

        var nearBlack = doc.NearBlack.Select((c, i) => (c, i)).Where(t => t.c.Valid).Select(t => Grey("Near black " + (t.i + 1) + "%", t.i + 1, t.c, signal, now)).ToList();
        if (nearBlack.Count > 0) records.Add(Run("greyscale", "HCFR " + label + " near black", nearBlack, 1));
        var nearWhite = doc.NearWhite.Select((c, i) => (c, i)).Where(t => t.c.Valid)
            .Select(t => Grey("Near white " + (101 - doc.NearWhite.Count + t.i) + "%", 101 - doc.NearWhite.Count + t.i, t.c, signal, now)).ToList();
        if (nearWhite.Count > 0) records.Add(Run("greyscale", "HCFR " + label + " near white", nearWhite, 2));

        // Saturations and colours take their patches and targets from the HCFR series of the signal.
        var satSeries = SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Saturations, Saturations = SaturationSet.ConstantLuminance, Signal = signal });
        var sat = new List<SessionReading>();
        foreach (var hue in ChcDocument.SaturationNames)
        {
            var list = doc.Saturations.TryGetValue(hue, out var l) ? l : [];
            for (int i = 0; i < list.Count; i++)
            {
                if (!list[i].Valid) continue;
                double pct = list.Count > 1 ? i * 100.0 / (list.Count - 1) : 0;
                var step = satSeries.Steps.FirstOrDefault(s => s.Kind == SeriesStepKind.Saturation && s.Name.StartsWith(hue, StringComparison.OrdinalIgnoreCase)
                    && Math.Abs((s.SaturationPercent ?? -1) - pct) < 0.5);
                sat.Add(step is not null ? FromStep(step, list[i], now)
                    : new SessionReading { Name = char.ToUpperInvariant(hue[0]) + hue[1..] + " " + pct.ToString("0", CultureInfo.InvariantCulture) + "%", Kind = SeriesStepKind.Saturation, SaturationPercent = pct, X = list[i].X, Y = list[i].Y, Z = list[i].Z, Time = now });
            }
        }
        if (sat.Count > 0) records.Add(Run("saturations", "HCFR " + label + " saturations", sat, 3));

        var colorSeries = SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Colors, Colors = ColorSet.HcfrGcdClassic, ColorPrimaries = true, Signal = signal });
        var steps = colorSeries.Steps.GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var colors = new List<SessionReading>();
        if (doc.Preferences.ColorCheckerMode == 0)
        {
            foreach (var item in doc.ColorChecker.Where(c => c.Color.Valid && c.Index < ClassicSlots.Length))
                if (steps.TryGetValue(ClassicSlots[item.Index], out var step)) colors.Add(FromStep(step, item.Color, now));
        }
        foreach (var (key, name, _) in FixedColours)
            if (doc.Fixed.TryGetValue(key, out var c) && c.Valid && steps.TryGetValue(name, out var step)) colors.Add(FromStep(step, c, now));
        if (colors.Count > 0) records.Add(Run("colors", "HCFR " + label + " ColorChecker", colors, 4));

        var free = doc.Free.Where(c => c.Valid).Select((c, i) => new SessionReading { Name = "HCFR Free " + (i + 1), Kind = SeriesStepKind.Custom, X = c.X, Y = c.Y, Z = c.Z, Time = now }).ToList();
        if (doc.Preferences.ColorCheckerMode != 0)
            free.AddRange(doc.ColorChecker.Where(c => c.Color.Valid).Select(c => new SessionReading { Name = "HCFR patch " + (c.Index + 1), Kind = SeriesStepKind.Custom, X = c.Color.X, Y = c.Color.Y, Z = c.Color.Z, Time = now }));
        if (free.Count > 0) records.Add(Run("colors", "HCFR " + label + " free measurements", free, 5));

        count = records.Sum(r => r.Readings.Count);
        return new HcfrImport(records, signal, doc.GeneratorRange, count);
    }
}
