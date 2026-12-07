using System.Globalization;
using System.Text.Json;
using Tpgc.Calibration.Series;
using Tpgc.Core.Color;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Sessions;

/// <summary>What an HCFR export wrote, and what it could not represent.</summary>
public sealed record HcfrExport(ChcDocument Document, IReadOnlyList<string> Sources, IReadOnlyList<string> Warnings);

/// <summary>Runs rebuilt from an HCFR document, the signal mode its preferences name, and what was read.</summary>
public sealed record HcfrImport(IReadOnlyList<SessionRecord> Records, SignalMode Signal, string? RgbRange, int Measurements);

/// <summary>
/// Maps TPGC runs to and from the measurement groups of an HCFR document, the way the PGenerator+
/// Session card does: greyscale on HCFR's evenly spaced ladder, near black and near white, the six
/// saturation sweeps, the ColorChecker Classic, SG and SG skin-tone slots, the primaries and
/// secondaries, and anything else as free measurements.
/// </summary>
public static class HcfrSessionMap
{
    /// <summary>The HCFR measurement groups an imported run is tagged with (<see cref="SessionRecord.HcfrGroup"/>).</summary>
    public const string GroupGrayscale = "grayscale", GroupNearBlack = "nearBlack", GroupNearWhite = "nearWhite",
        GroupSaturations = "saturations", GroupColorChecker = "colorChecker", GroupFree = "freeMeasurements";

    /// <summary>HCFR colour checker modes: Classic, SG skin tones and SG.</summary>
    public const int ModeClassic = 0, ModeSgSkin = 4, ModeSg = 6;

    /// <summary>The 24 ColorChecker Classic slots of an HCFR document (colour checker mode 0).</summary>
    public static readonly string[] ClassicSlots =
    [
        "Black", "Gray 35", "Gray 50", "Gray 65", "Gray 80", "White", "Dark Skin", "Light Skin", "Blue Sky", "Foliage", "Blue Flower", "Bluish Green",
        "Orange", "Purplish Blue", "Moderate Red", "Purple", "Yellow Green", "Orange Yellow", "Blue", "Green", "Red", "Yellow", "Magenta", "Cyan",
    ];

    /// <summary>The 96 ColorChecker SG slots of an HCFR document (colour checker mode 6).</summary>
    public static IReadOnlyList<string> SgSlots { get; } = ColorCheckerPatches.Sg.Select(p => p.Name).ToArray();

    /// <summary>The 19 SG skin-tone slots of an HCFR document (colour checker mode 4).</summary>
    public static IReadOnlyList<string> SgSkinSlots => ColorCheckerPatches.SgSkinNames;

    private static readonly (string Fixed, string Name, string Hue)[] FixedColours =
    [
        ("redPrimary", "100% Red", "red"), ("greenPrimary", "100% Green", "green"), ("bluePrimary", "100% Blue", "blue"),
        ("cyanSecondary", "100% Cyan", "cyan"), ("magentaSecondary", "100% Magenta", "magenta"), ("yellowSecondary", "100% Yellow", "yellow"),
    ];

    private static ChcColor Color(SessionReading r) => new(r.X, r.Y, r.Z);

    private static ChcColor Scaled(SessionReading r, double scale) => new(r.X * scale, r.Y * scale, r.Z * scale);

    /// <summary>
    /// The runs that are exported together with <paramref name="selected"/>: every run of its
    /// calibration session (or HCFR import) in its signal mode. A run without a session (older
    /// files) is exported alone.
    /// </summary>
    public static IReadOnlyList<SessionRecord> SessionRuns(IEnumerable<SessionRecord> records, SessionRecord selected)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(selected);
        if (selected.Session.Length == 0) return [selected];
        bool Same(SessionRecord r) => ReferenceEquals(r, selected) || (r.Id.Length > 0 && r.Id == selected.Id);
        var runs = records.Where(r => !Same(r) && r.Session == selected.Session && r.Signal == selected.Signal).ToList();
        runs.Add(selected);
        return runs;
    }

    /// <summary>
    /// The colour set of a colour run: its series key, else the HCFR mode it was imported with,
    /// else what its title and patch names suggest (older files).
    /// </summary>
    public static string ColorSetKey(SessionRecord run)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (!string.IsNullOrEmpty(run.SeriesKey)) return run.SeriesKey;
        if (run.HcfrGroup == GroupColorChecker)
            return run.HcfrPreferences?.ColorCheckerMode switch { ModeSg => "sg96", ModeSgSkin => "sgskin", _ => "hcfr" };
        var title = run.Title;
        if (title.Contains("skin", StringComparison.OrdinalIgnoreCase)) return "sgskin";
        if (title.Contains("ColorChecker SG", StringComparison.OrdinalIgnoreCase) || title.Contains(" SG ", StringComparison.OrdinalIgnoreCase)) return "sg96";
        if (title.Contains("GCD", StringComparison.OrdinalIgnoreCase)) return "hcfr";
        if (title.Contains("MacLeod", StringComparison.OrdinalIgnoreCase)) return "mb";
        // SG patches carry chart coordinates ("2B" .. "9M") that no other set uses.
        var sgOnly = run.Readings.Where(r => r.Kind == SeriesStepKind.ColorChecker && r.Name is not ("White" or "Black") && SgSlots.Contains(r.Name)).ToList();
        if (sgOnly.Count > 0) return sgOnly.All(r => SgSkinSlots.Contains(r.Name)) ? "sgskin" : "sg96";
        return "classic";
    }

    /// <summary>The saturation set of a saturation run ("satcl" or "sat"), with the title as the fallback for older files.</summary>
    public static string SaturationSetKey(SessionRecord run)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (!string.IsNullOrEmpty(run.SeriesKey)) return run.SeriesKey;
        if (run.HcfrGroup == GroupSaturations) return "satcl";
        return run.Title.Contains("constant", StringComparison.OrdinalIgnoreCase) || run.Title.Contains("HCFR", StringComparison.OrdinalIgnoreCase) ? "satcl" : "sat";
    }

    /// <summary>
    /// Builds a document from the runs given: an imported HCFR group goes back to its own group;
    /// otherwise the newest greyscale, saturation and colour runs of the signal mode are used.
    /// </summary>
    /// <param name="records">Runs to choose from, any order: normally <see cref="SessionRuns"/> of the selected run.</param>
    /// <param name="rgbRange">"limited" or "full": the generator range HCFR records when the runs do not say.</param>
    public static HcfrExport Export(IEnumerable<SessionRecord> records, SignalMode signal, string rgbRange, DateTimeOffset now)
    {
        var mine = records.Where(r => r.Signal == signal && r.Readings.Count > 0).OrderByDescending(r => r.Started).ToList();
        SessionRecord? Group(string group) => mine.FirstOrDefault(r => r.HcfrGroup == group);
        // Near black and near white are separate imported runs; they never stand in for the greyscale.
        var grey = Group(GroupGrayscale) ?? mine.FirstOrDefault(r => r.Type == "greyscale" && r.HcfrGroup is not (GroupNearBlack or GroupNearWhite));
        var nearBlackRun = Group(GroupNearBlack);
        var nearWhiteRun = Group(GroupNearWhite);
        var sat = Group(GroupSaturations) ?? mine.FirstOrDefault(r => r.Type == "saturations");
        var colors = Group(GroupColorChecker) ?? mine.FirstOrDefault(r => r.Type == "colors" && r.HcfrGroup != GroupFree);
        var freeRuns = mine.Where(r => r.HcfrGroup == GroupFree).ToList();
        if (grey is null && sat is null && colors is null && nearBlackRun is null && nearWhiteRun is null && freeRuns.Count == 0)
            throw new InvalidOperationException("No greyscale, saturation or colour runs match this signal mode.");
        // Runs that recorded their range decide; only older runs (Full saved as no range) fall back to rgbRange.
        var range = mine.Select(r => r.HcfrRange).FirstOrDefault(r => r is "limited" or "full")
            ?? (mine.Any(r => r.Readings.Any(x => x.Range == SignalRange.Limited)) ? "limited"
                : mine.Any(r => r.Readings.Any(x => x.Range == SignalRange.Full)) ? "full" : rgbRange);
        var doc = new ChcDocument { GeneratorRange = range };
        var warnings = new List<string>();
        var sources = new[] { grey, nearBlackRun, nearWhiteRun, sat, colors }.Concat(freeRuns).Where(r => r is not null).Select(r => r!.Title).ToList();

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

        // Near black (1..5 %) and near white (96..100 %): five slots each.
        doc.NearBlack = Near(nearBlackRun, 1);
        doc.NearWhite = Near(nearWhiteRun, 96);

        // Saturation sweeps: 0..100 % in five steps; a 25..100 % sweep gets a blank 0 %.
        foreach (var hue in ChcDocument.SaturationNames)
        {
            var list = (sat?.Readings ?? []).Where(r => r.Kind == SeriesStepKind.Saturation && r.Name.StartsWith(hue, StringComparison.OrdinalIgnoreCase))
                .OrderBy(r => r.SaturationPercent ?? 0).ToList();
            if (list.Count > 0 && list.All(r => r.SaturationPercent is { } s && Math.Abs(s / 25 - Math.Round(s / 25)) < 0.02 && s is >= 0 and <= 100))
            {
                var slots = Enumerable.Repeat(ChcColor.Invalid, 5).ToList();
                foreach (var r in list) slots[(int)Math.Round(r.SaturationPercent!.Value / 25)] = Color(r);
                doc.Saturations[hue] = slots;
            }
            else doc.Saturations[hue] = list.Select(Color).ToList();
        }
        bool constantSat = sat is not null && SaturationSetKey(sat) == "satcl";
        if (sat is not null && !constantSat)
            warnings.Add("This saturation sweep uses variable luminance; use the constant-luminance (HCFR) sweep for directly comparable intermediate Delta E values.");

        // ColorChecker: Classic slots, SG (mode 6) or SG skin tones (mode 4).
        var colorReadings = (colors?.Readings ?? []).Where(r => r.Kind == SeriesStepKind.ColorChecker).ToList();
        var byName = colorReadings.GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);
        var colorKey = colors is null ? "" : ColorSetKey(colors);
        int colorMode = ModeClassic;
        if (colorKey is "sg96" or "sgskin")
        {
            colorMode = colorKey == "sg96" ? ModeSg : ModeSgSkin;
            var slots = colorMode == ModeSg ? SgSlots : SgSkinSlots;
            for (int i = 0; i < slots.Count; i++)
                if (byName.TryGetValue(slots[i], out var r)) doc.ColorChecker.Add(new ChcIndexedColor(i, Color(r)));
            var unplaced = colorReadings.Where(r => !slots.Contains(r.Name, StringComparer.OrdinalIgnoreCase)).ToList();
            if (unplaced.Count > 0)
            {
                doc.Free.AddRange(unplaced.Select(Color));
                warnings.Add($"{unplaced.Count} colour readings have no {(colorMode == ModeSg ? "SG" : "SG skin-tone")} slot and were kept as free measurements.");
            }
        }
        else if (ClassicSlots.Count(byName.ContainsKey) >= 20)
        {
            // Native SDR neutral chips use other stimuli than HCFR's fixed GCD greys; HDR and the GCD set match.
            bool greysFit = signal != SignalMode.Sdr || colorKey is "hcfr" or "hcfr24";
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
            warnings.Add("This colour set has no HCFR Classic or SG slots, so its readings were exported as HCFR free measurements.");
        }
        doc.ColorCheckerMaster = doc.ColorChecker.Select(c => c with { }).ToList();
        foreach (var run in freeRuns) doc.Free.AddRange(run.Readings.Select(Color));

        // Primaries and secondaries: the colour run's full patches, else the 100 % saturation step.
        foreach (var (key, name, hue) in FixedColours)
        {
            var r = colors?.Readings.LastOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && x.Kind is SeriesStepKind.Primary or SeriesStepKind.Secondary)
                ?? sat?.Readings.LastOrDefault(x => x.Kind == SeriesStepKind.Saturation && x.Name.StartsWith(hue, StringComparison.OrdinalIgnoreCase) && x.SaturationPercent >= 99.5);
            if (r is not null) doc.Fixed[key] = Color(r);
        }
        if (black is not null) doc.Fixed["onOffBlack"] = Color(black);
        if (white is not null) doc.Fixed["onOffWhite"] = Color(white);

        // HCFR grades primary and saturation luminance against primeWhite: white at the signal level
        // of the chroma patches, not the full-scale white.
        var prime = sat?.Readings.FirstOrDefault(r => r.Kind == SeriesStepKind.Reference && r.Name.StartsWith("White", StringComparison.OrdinalIgnoreCase)) ?? white;
        if (prime is not null) doc.Fixed["primeWhite"] = Scaled(prime, PrimeWhiteScale(signal, constantSat, prime, sat));

        doc.Preferences = Preferences(new[] { grey, sat, colors }, signal, white, black);
        doc.Preferences.ColorCheckerMode = colorMode;
        if (signal == SignalMode.DolbyVision) warnings.Add("Dolby Vision transport is not representable in CHC; analyse this session as PQ.");
        if (doc.Free.Count > 0) warnings.Add($"{doc.Free.Count} HCFR free measurements written; stimulus RGB is not retained by CHC.");
        doc.Notes = "Calibration by: \r\nDisplay: \r\nNote: Exported from TPGC " + now.ToString("s", CultureInfo.InvariantCulture) + "; "
            + SignalLabel(signal) + "; RGB " + range + "." + (warnings.Count > 0 ? " " + string.Join(" ", warnings) : "") + "\r\n";
        return new HcfrExport(doc, sources, warnings);
    }

    // Five near-black or near-white slots placed by stimulus (first .. first + 4 %), else in reading order.
    private static List<ChcColor> Near(SessionRecord? run, int first)
    {
        var readings = (run?.Readings ?? []).Where(r => r.Kind == SeriesStepKind.Greyscale).ToList();
        if (readings.Count == 0) return [];
        var slots = Enumerable.Repeat(ChcColor.Invalid, 5).ToList();
        if (readings.All(r => r.StimulusPercent is { } s && Math.Abs(s - Math.Round(s)) < 0.01 && s >= first && s <= first + 4))
            foreach (var r in readings) slots[(int)Math.Round(r.StimulusPercent!.Value) - first] = Color(r);
        else
            for (int i = 0; i < Math.Min(5, readings.Count); i++) slots[i] = Color(readings[i]);
        return slots;
    }

    // The factor that brings a full white reading to the chroma signal level: the HCFR constant-luminance
    // level (unit white, 94.37844 cd/m2 in HDR10) or the drive level of the native sweep (75 % signal).
    private static double PrimeWhiteScale(SignalMode signal, bool constant, SessionReading prime, SessionRecord? sat)
    {
        if (sat is null) return 1;
        double level;
        try
        {
            var limited = sat.Readings.Any(r => r.Range == SignalRange.Limited) || (sat.Readings.All(r => r.Range is null) && signal != SignalMode.Sdr);
            level = SeriesBuilder.SaturationWhiteLevel(new SeriesOptions
            {
                Type = SeriesType.Saturations,
                Saturations = constant ? SaturationSet.ConstantLuminance : SaturationSet.Sweep,
                Signal = signal,
                Range = limited ? SignalRange.Limited : SignalRange.Full,
                BitDepth = signal == SignalMode.Sdr ? 8 : 10,
                Gamma = signal is SignalMode.Hdr10 or SignalMode.DolbyVision ? TargetGamma.St2084 : TargetGamma.Bt1886,
            });
        }
        catch (ArgumentException)
        {
            return 1;
        }
        if (signal == SignalMode.Hdr10) level = prime.Y > 0 ? level * 10000 / prime.Y : 1;
        return double.IsFinite(level) && level > 0 ? level : 1;
    }

    private static ChcPreferences Copy(ChcPreferences p) => JsonSerializer.Deserialize<ChcPreferences>(JsonSerializer.Serialize(p))!;

    // The analysis preferences of an export: those of an imported HCFR run when there is one,
    // otherwise built from what the runs carry (signal, target gamut and white, mastering peak).
    private static ChcPreferences Preferences(IEnumerable<SessionRecord?> runs, SignalMode signal, SessionReading? white, SessionReading? black)
    {
        var list = runs.Where(r => r is not null).Select(r => r!).ToList();
        if (list.FirstOrDefault(r => r.HcfrPreferences is not null)?.HcfrPreferences is { } imported) return Copy(imported);

        bool pq = signal is SignalMode.Hdr10 or SignalMode.DolbyVision;
        var readings = list.SelectMany(r => r.Readings).ToList();
        var gamut = TargetGamut(readings);
        var whitePoint = TargetWhite(readings);
        if (gamut == RgbColorSpace.P3D65 && whitePoint is { } wp && Near(wp, Illuminants.Dci, 0.002)) gamut = RgbColorSpace.P3Dci;
        var p = new ChcPreferences();
        p.ColorStandard = gamut?.Key switch
        {
            "bt709" => 2,
            "bt2020" => 7,
            // HCFR separates P3 targets in a BT.2020 signal (8) from a native P3 signal; TPGC sends HDR in BT.2020.
            "p3d65" or "p3dci" => signal == SignalMode.Sdr ? 2 : 8,
            _ => signal switch { SignalMode.Sdr => 2, SignalMode.Hlg => 7, _ => 8 },
        };
        var primaries = gamut ?? (p.ColorStandard switch { 7 => RgbColorSpace.Bt2020, 8 => RgbColorSpace.P3D65, _ => RgbColorSpace.Bt709 });
        p.ManualRedX = primaries.Red.X;
        p.ManualRedY = primaries.Red.Y;
        p.ManualGreenX = primaries.Green.X;
        p.ManualGreenY = primaries.Green.Y;
        p.ManualBlueX = primaries.Blue.X;
        p.ManualBlueY = primaries.Blue.Y;
        if (gamut == RgbColorSpace.P3Dci) p.WhiteTarget = 9;
        else if (whitePoint is { } custom && !Near(custom, Illuminants.D65, 0.0015))
        {
            p.WhiteTarget = 10;
            p.ManualWhiteX = Math.Round(custom.X, 4);
            p.ManualWhiteY = Math.Round(custom.Y, 4);
        }
        p.GammaOffsetType = pq ? 5 : signal == SignalMode.Hlg ? 7 : 4;
        double? peak = signal == SignalMode.Sdr ? null : readings.Select(r => r.MaxLuminance).FirstOrDefault(m => m is >= 100 and <= 10000);
        p.MasterMaxLuminance = peak ?? (pq ? 1000 : 100);
        p.TargetMaxLuminance = white?.Y > 0 ? white.Y : p.MasterMaxLuminance;
        p.TargetMinLuminance = black?.Y ?? 0;
        p.ContentMaxLuminance = p.MasterMaxLuminance;
        if (black is not null) p.UserBlack = Color(black);
        return p;
    }

    private static bool Near(Chromaticity a, Chromaticity b, double tolerance) => Math.Abs(a.X - b.X) <= tolerance && Math.Abs(a.Y - b.Y) <= tolerance;

    // The target gamut a run was scored against, from the target of its full red patch.
    private static RgbColorSpace? TargetGamut(IReadOnlyList<SessionReading> readings)
    {
        var red = readings.FirstOrDefault(r => r.TargetX is not null && r.TargetY is not null
            && (r.Name.Equals("100% Red", StringComparison.OrdinalIgnoreCase) || (r.Kind == SeriesStepKind.Saturation && r.Name.StartsWith("Red", StringComparison.OrdinalIgnoreCase) && r.SaturationPercent >= 99.5)));
        if (red is null) return null;
        var target = new Chromaticity(red.TargetX!.Value, red.TargetY!.Value);
        return new[] { RgbColorSpace.Bt709, RgbColorSpace.P3D65, RgbColorSpace.Bt2020 }.FirstOrDefault(s => Near(target, s.Red, 0.005));
    }

    // The target white of the runs, from their white reference or full-white greyscale step.
    private static Chromaticity? TargetWhite(IReadOnlyList<SessionReading> readings)
    {
        var w = readings.FirstOrDefault(r => r.IsWhiteReference && r.TargetX is not null && r.TargetY is not null)
            ?? readings.FirstOrDefault(r => r.Kind == SeriesStepKind.Greyscale && r.StimulusPercent >= 99 && r.TargetX is not null && r.TargetY is not null);
        return w is null ? null : new Chromaticity(w.TargetX!.Value, w.TargetY!.Value);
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

    /// <summary>
    /// The series settings an HCFR document's preferences describe: its signal, generator range,
    /// colour standard and white target, and mastering peak. Imported targets are built with them.
    /// </summary>
    public static SeriesOptions OptionsOf(ChcDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var signal = SignalOf(doc);
        var p = doc.Preferences;
        var range = doc.GeneratorRange switch
        {
            "limited" => SignalRange.Limited,
            "full" => SignalRange.Full,
            _ => signal == SignalMode.Sdr ? SignalRange.Full : SignalRange.Limited,
        };
        string? gamut = p.WhiteTarget == 9 ? "p3dci" : p.ColorStandard switch
        {
            2 or 3 or 9 => "bt709",
            6 or 8 => "p3d65",
            7 => "bt2020",
            _ => null,
        };
        var gamma = signal is SignalMode.Hdr10 or SignalMode.DolbyVision ? TargetGamma.St2084
            : signal == SignalMode.Hlg || p.GammaOffsetType == 4 ? TargetGamma.Bt1886
            : Math.Abs(p.GammaReference - 2.2) < 0.05 ? TargetGamma.Gamma22
            : Math.Abs(p.GammaReference - 2.4) < 0.05 ? TargetGamma.Gamma24 : TargetGamma.Bt1886;
        Chromaticity? white = p.WhiteTarget == 10 && p.ManualWhiteX is > 0 and < 1 && p.ManualWhiteY is > 0 and < 1
            ? new Chromaticity(p.ManualWhiteX, p.ManualWhiteY) : null;
        return new SeriesOptions
        {
            Signal = signal,
            Range = range,
            BitDepth = signal == SignalMode.Sdr ? 8 : 10,
            Gamma = gamma,
            MaxLuminance = signal != SignalMode.Sdr && p.MasterMaxLuminance is >= 100 and <= 10000 ? p.MasterMaxLuminance : 1000,
            TargetGamut = gamut,
            CustomWhite = white,
        };
    }

    private static SessionReading FromStep(SeriesStep step, ChcColor c, DateTimeOffset time) => new()
    {
        Name = step.Name,
        Kind = step.Kind,
        StimulusPercent = step.StimulusPercent,
        SaturationPercent = step.SaturationPercent,
        SignalPercent = step.SignalPercent,
        NominalPercent = step.NominalPercent,
        Range = step.Patch.Range,
        MaxLuminance = step.Patch.Signal == SignalMode.Sdr ? null : step.Patch.MaxLuminance,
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
        IsWhiteReference = step.IsWhiteReference,
        IsBlackReference = step.IsBlackReference,
        Time = time,
    };

    // A greyscale reading with codes in the generator range of the document.
    private static SessionReading Grey(string name, double stimulus, ChcColor c, SeriesOptions options, DateTimeOffset time)
    {
        bool sdr = options.Signal == SignalMode.Sdr;
        int max = sdr ? 255 : 1023;
        bool limited = options.Range == SignalRange.Limited;
        double lo = limited ? (sdr ? 16 : 64) : 0, hi = limited ? (sdr ? 235 : 940) : max;
        double code = Math.Round(lo + stimulus / 100.0 * (hi - lo), 3);
        return new SessionReading
        {
            Name = name, Kind = SeriesStepKind.Greyscale, StimulusPercent = stimulus, R = code, G = code, B = code, InputMax = max,
            Range = limited ? SignalRange.Limited : SignalRange.Full, MaxLuminance = sdr ? null : options.MaxLuminance,
            X = c.X, Y = c.Y, Z = c.Z, Time = time,
        };
    }

    /// <summary>
    /// Turns a document into TPGC runs: greyscale, near black, near white, saturations, colours and
    /// free measurements. The runs share one session, carry their HCFR group and the document's
    /// preferences, and take their targets from the colour space and white those preferences name.
    /// </summary>
    public static HcfrImport Import(ChcDocument doc, string label, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var options = OptionsOf(doc);
        var signal = options.Signal;
        var session = "hcfr-" + now.UtcDateTime.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        int colorMode = doc.Preferences.ColorCheckerMode;
        var records = new List<SessionRecord>();
        SessionRecord Run(string type, string title, List<SessionReading> readings, int offset, string group, string? key = null) => new()
        {
            Title = title,
            Session = session,
            Type = type,
            SeriesKey = key,
            HcfrGroup = group,
            HcfrPreferences = Copy(doc.Preferences),
            HcfrRange = doc.GeneratorRange,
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
            grey.Add(Grey(s.ToString("0.#", CultureInfo.InvariantCulture) + "%", s, doc.Grayscale[i], options, now));
        }
        if (grey.Count > 0) records.Add(Run("greyscale", "HCFR " + label + " greyscale", grey, 0, GroupGrayscale));

        var nearBlack = doc.NearBlack.Select((c, i) => (c, i)).Where(t => t.c.Valid).Select(t => Grey("Near black " + (t.i + 1) + "%", t.i + 1, t.c, options, now)).ToList();
        if (nearBlack.Count > 0) records.Add(Run("greyscale", "HCFR " + label + " near black", nearBlack, 1, GroupNearBlack));
        var nearWhite = doc.NearWhite.Select((c, i) => (c, i)).Where(t => t.c.Valid)
            .Select(t => Grey("Near white " + (101 - doc.NearWhite.Count + t.i) + "%", 101 - doc.NearWhite.Count + t.i, t.c, options, now)).ToList();
        if (nearWhite.Count > 0) records.Add(Run("greyscale", "HCFR " + label + " near white", nearWhite, 2, GroupNearWhite));

        // Saturations and colours take their patches and targets from the HCFR series of the signal.
        var satSeries = SeriesBuilder.Build(options with { Type = SeriesType.Saturations, Saturations = SaturationSet.ConstantLuminance });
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
        if (sat.Count > 0) records.Add(Run("saturations", "HCFR " + label + " saturations", sat, 3, GroupSaturations, "satcl"));

        // The colour checker slots follow the document's mode: Classic, SG or SG skin tones. The
        // fixed primaries and secondaries come from the GCD set, which carries the six corners.
        var gcd = SeriesBuilder.Build(options with { Type = SeriesType.Colors, Colors = ColorSet.HcfrGcdClassic, ColorPrimaries = true });
        var gcdSteps = gcd.Steps.GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var steps = gcdSteps;
        IReadOnlyList<string>? slots = colorMode switch { ModeClassic => ClassicSlots, ModeSg => SgSlots, ModeSgSkin => SgSkinSlots, _ => null };
        if (colorMode is ModeSg or ModeSgSkin)
            steps = SeriesBuilder.Build(options with { Type = SeriesType.Colors, Colors = colorMode == ModeSg ? ColorSet.ColorCheckerSg : ColorSet.ColorCheckerSgSkin })
                .Steps.GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var colors = new List<SessionReading>();
        if (slots is not null)
        {
            foreach (var item in doc.ColorChecker.Where(c => c.Color.Valid && c.Index >= 0 && c.Index < slots.Count))
            {
                var name = slots[item.Index];
                // An SG reference outside the target gamut has no step; its reading is kept without a target.
                colors.Add(steps.TryGetValue(name, out var step) ? FromStep(step, item.Color, now)
                    : new SessionReading { Name = name, Kind = SeriesStepKind.ColorChecker, X = item.Color.X, Y = item.Color.Y, Z = item.Color.Z, Time = now });
            }
        }
        foreach (var (key, name, _) in FixedColours)
            if (doc.Fixed.TryGetValue(key, out var c) && c.Valid && gcdSteps.TryGetValue(name, out var step)) colors.Add(FromStep(step, c, now));
        var colorKey = colorMode switch { ModeSg => "sg96", ModeSgSkin => "sgskin", _ => "hcfr" };
        if (colors.Count > 0) records.Add(Run("colors", "HCFR " + label + " ColorChecker", colors, 4, GroupColorChecker, colorKey));

        var free = doc.Free.Where(c => c.Valid).Select((c, i) => new SessionReading { Name = "HCFR Free " + (i + 1), Kind = SeriesStepKind.Custom, X = c.X, Y = c.Y, Z = c.Z, Time = now }).ToList();
        if (slots is null)
            free.AddRange(doc.ColorChecker.Where(c => c.Color.Valid).Select(c => new SessionReading { Name = "HCFR patch " + (c.Index + 1), Kind = SeriesStepKind.Custom, X = c.Color.X, Y = c.Color.Y, Z = c.Color.Z, Time = now }));
        if (free.Count > 0) records.Add(Run("colors", "HCFR " + label + " free measurements", free, 5, GroupFree));

        return new HcfrImport(records, signal, doc.GeneratorRange, records.Sum(r => r.Readings.Count));
    }
}
