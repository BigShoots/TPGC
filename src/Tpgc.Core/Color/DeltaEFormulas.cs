namespace Tpgc.Core.Color;

/// <summary>The colour difference formulas a reading can be judged with.</summary>
public enum DeltaEFormula
{
    /// <summary>ΔE ITP (ITU-R BT.2124) on absolute luminance.</summary>
    Itp,

    /// <summary>CIE 1976 L*u*v*, in the variant colorimetry software has long used.</summary>
    Luv76,

    /// <summary>CIEDE2000.</summary>
    De2000,

    /// <summary>CIE94, graphic arts weights.</summary>
    De94,

    /// <summary>CIE 1976 L*a*b*.</summary>
    Lab76,

    /// <summary>CMC(1:1).</summary>
    Cmc,

    /// <summary>CIEDE2000 with a lightness weight from the just-noticeable step at the luminance.</summary>
    De2000Jnd,
}

/// <summary>How a greyscale reading is compared with its target.</summary>
public enum GreyReference
{
    /// <summary>Each patch is normalised to its own luminance: only its chromaticity is judged.</summary>
    RelativeY,

    /// <summary>The target luminance of the EOTF is included, so gamma errors count.</summary>
    AbsoluteWithGamma,

    /// <summary>The target is moved to the measured luminance, so gamma errors are left out.</summary>
    AbsoluteWithoutGamma,
}

/// <summary>Names, keys and evaluation of <see cref="DeltaEFormula"/>.</summary>
public static class DeltaEFormulas
{
    /// <summary>The greyscale formulas in the order they are offered.</summary>
    public static IReadOnlyList<DeltaEFormula> GreyscaleOrder { get; } =
        [DeltaEFormula.Itp, DeltaEFormula.Luv76, DeltaEFormula.De2000, DeltaEFormula.De94, DeltaEFormula.Lab76, DeltaEFormula.Cmc, DeltaEFormula.De2000Jnd];

    /// <summary>The colour formulas in the order they are offered.</summary>
    public static IReadOnlyList<DeltaEFormula> ColorOrder { get; } =
        [DeltaEFormula.De2000, DeltaEFormula.De94, DeltaEFormula.Lab76, DeltaEFormula.Luv76, DeltaEFormula.Cmc, DeltaEFormula.De2000Jnd, DeltaEFormula.Itp];

    /// <summary>The label shown for a formula.</summary>
    public static string Name(DeltaEFormula formula) => formula switch
    {
        DeltaEFormula.Itp => "ΔE ITP",
        DeltaEFormula.Luv76 => "ΔE 76 (Luv)",
        DeltaEFormula.De2000 => "ΔE 2000",
        DeltaEFormula.De94 => "ΔE 94",
        DeltaEFormula.Lab76 => "ΔE 76 (Lab)",
        DeltaEFormula.Cmc => "ΔE CMC(1:1)",
        DeltaEFormula.De2000Jnd => "ΔE 2000 JND",
        _ => "ΔE",
    };

    /// <summary>The key a formula is saved under.</summary>
    public static string Key(DeltaEFormula formula) => formula switch
    {
        DeltaEFormula.Itp => "deitp",
        DeltaEFormula.Luv76 => "deluv76",
        DeltaEFormula.De2000 => "de2000",
        DeltaEFormula.De94 => "de94",
        DeltaEFormula.Lab76 => "de76lab",
        DeltaEFormula.Cmc => "decmc",
        DeltaEFormula.De2000Jnd => "de2000_jnd",
        _ => "de2000",
    };

    /// <summary>The formula saved under a key, or <paramref name="fallback"/>.</summary>
    public static DeltaEFormula Parse(string? key, DeltaEFormula fallback)
    {
        foreach (var formula in GreyscaleOrder)
            if (Key(formula) == key) return formula;
        return fallback;
    }

    /// <summary>The label shown for a greyscale reference.</summary>
    public static string Name(GreyReference reference) => reference switch
    {
        GreyReference.RelativeY => "Relative Y",
        GreyReference.AbsoluteWithGamma => "Absolute Y w/gamma",
        _ => "Absolute Y w/o gamma",
    };

    /// <summary>The key a greyscale reference is saved under (the keys of the PGenerator+ page).</summary>
    public static string Key(GreyReference reference) => reference switch
    {
        GreyReference.RelativeY => "absolute",
        GreyReference.AbsoluteWithGamma => "eotf",
        _ => "relative",
    };

    /// <summary>The greyscale reference saved under a key; the default is Absolute Y w/o gamma.</summary>
    public static GreyReference ParseGreyReference(string? key) => key switch
    {
        "absolute" => GreyReference.RelativeY,
        "eotf" => GreyReference.AbsoluteWithGamma,
        _ => GreyReference.AbsoluteWithoutGamma,
    };

    /// <summary>
    /// The difference between a measured colour and its target. Both go to L*a*b* against
    /// <paramref name="labWhite"/>; L*u*v* takes its u′v′ origin from <paramref name="targetWhite"/>,
    /// and ΔE ITP works on the absolute values.
    /// </summary>
    public static double Compute(DeltaEFormula formula, CieXyz measured, CieXyz target, CieXyz labWhite, Chromaticity targetWhite)
    {
        if (formula == DeltaEFormula.Itp) return ColorDifference.DeltaEItp(measured, target);
        if (formula == DeltaEFormula.Luv76) return ColorDifference.DeltaELuvLegacy(measured, labWhite.Y, target, labWhite.Y, targetWhite);
        var labM = measured.ToLab(labWhite);
        var labT = target.ToLab(labWhite);
        return formula switch
        {
            DeltaEFormula.Lab76 => ColorDifference.DeltaE76(labM, labT),
            DeltaEFormula.De94 => ColorDifference.DeltaE94(labM, labT),
            DeltaEFormula.Cmc => ColorDifference.DeltaECmc(labM, labT),
            DeltaEFormula.De2000Jnd => ColorDifference.DeltaE2000Jnd(labM, labT, measured.Y, target.Y),
            _ => ColorDifference.DeltaE2000(labM, labT),
        };
    }
}
