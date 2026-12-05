using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Tpgc.Meters;
using Tpgc.Meters.Corrections;

namespace Tpgc.App.Services;

/// <summary>A display type the meter can be set up for: a technology preset or a correction file.</summary>
/// <param name="Label">Name to show.</param>
/// <param name="Key">A technology key, "ccss_" or "custom_" and a file name, or empty for no correction.</param>
public sealed record DisplayTypeOption(string Label, string Key);

/// <summary>
/// The colorimeter corrections: the files shipped with the ArgyllCMS tools and the ones the user
/// imported or made (in the "corrections" folder of the data folder). The Meter Profiling page
/// changes them; the Calibration page lists them as display types. Both use <see cref="Shared"/>.
/// </summary>
public sealed class CorrectionCatalog
{
    private static readonly Lazy<CorrectionCatalog> SharedCatalog = new(() =>
    {
        string? tools = AppPaths.ArgyllDirectory;
        return new CorrectionCatalog(
            tools is null ? null : Path.Combine(tools, "ccss"),
            Path.Combine(AppPaths.DataDirectory, "corrections"),
            tools is null ? null : new ArgyllToolRunner(new ArgyllLocator(tools)));
    });

    private readonly object _gate = new();
    private IReadOnlyList<CorrectionFile> _files = [];
    private string? _pendingSelection;

    /// <summary>Creates a catalogue.</summary>
    /// <param name="bundledDirectory">Folder of the shipped corrections, or null when the tools are missing.</param>
    /// <param name="userDirectory">Folder of the user's corrections.</param>
    /// <param name="tools">Runs ccxxmake and oeminst; null when the tools are missing.</param>
    public CorrectionCatalog(string? bundledDirectory, string userDirectory, IArgyllToolRunner? tools)
    {
        BundledDirectory = bundledDirectory;
        UserDirectory = userDirectory;
        Tools = tools;
        Library = new CorrectionLibrary(bundledDirectory ?? Path.Combine(userDirectory, "no-bundled-corrections"), userDirectory);
        Store = new CorrectionStore(userDirectory, tools);
        Refresh(notify: false);
    }

    /// <summary>The catalogue every page shares.</summary>
    public static CorrectionCatalog Shared => SharedCatalog.Value;

    public string? BundledDirectory { get; }
    public string UserDirectory { get; }
    public IArgyllToolRunner? Tools { get; }

    /// <summary>Resolves display type keys to correction files.</summary>
    public CorrectionLibrary Library { get; }

    /// <summary>Imports, renames and deletes the user's files.</summary>
    public CorrectionStore Store { get; }

    /// <summary>Every correction: shipped files first, then the user's.</summary>
    public IReadOnlyList<CorrectionFile> Files
    {
        get
        {
            lock (_gate)
            {
                return _files;
            }
        }
    }

    /// <summary>Raised after the files change or a correction is chosen for the meter.</summary>
    public event Action? Changed;

    /// <summary>The display types that are not a file: no correction and the technology presets.</summary>
    public static IReadOnlyList<DisplayTypeOption> Presets { get; } =
    [
        new("No correction (meter default)", ""),
        new("LG WRGB OLED", "oled_generic"),
        new("QD-OLED", "qdoled"),
        new("LCD, white LED backlight", "lcd_wled"),
        new("LCD, RGB LED backlight", "lcd_rgbled"),
        new("LCD, KSF phosphor backlight", "lcd_pfsphosphor"),
        new("Projector", "projector"),
    ];

    /// <summary>Reads the folders again and tells the pages.</summary>
    public void Refresh() => Refresh(notify: true);

    /// <summary>
    /// The display types for the meter: the presets, then the user's corrections, then the
    /// shipped ones, each named with its format.
    /// </summary>
    public IReadOnlyList<DisplayTypeOption> DisplayTypeOptions()
    {
        var options = new List<DisplayTypeOption>(Presets);
        IReadOnlyList<CorrectionFile> files = Files;
        foreach (CorrectionFile file in files.Where(f => f.Source == CorrectionSource.User).OrderBy(CorrectionLabels.For, StringComparer.OrdinalIgnoreCase))
        {
            options.Add(new DisplayTypeOption("Custom " + FormatTag(file) + ": " + CorrectionLabels.For(file), file.Token));
        }

        foreach (CorrectionFile file in files.Where(f => f.Source == CorrectionSource.Bundled).OrderBy(CorrectionLabels.For, StringComparer.OrdinalIgnoreCase))
        {
            options.Add(new DisplayTypeOption(FormatTag(file) + ": " + CorrectionLabels.For(file), file.Token));
        }

        return options;
    }

    /// <summary>Asks the meter page to use a correction (a display type key) next time the meter connects.</summary>
    public void RequestUse(string key)
    {
        lock (_gate)
        {
            _pendingSelection = key;
        }

        Changed?.Invoke();
    }

    /// <summary>Takes the correction a page asked for, once.</summary>
    public string? TakePendingSelection()
    {
        lock (_gate)
        {
            string? key = _pendingSelection;
            _pendingSelection = null;
            return key;
        }
    }

    private static string FormatTag(CorrectionFile file) => file.Format == CorrectionFormat.Ccmx ? "CCMX" : "CCSS";

    private void Refresh(bool notify)
    {
        IReadOnlyList<CorrectionFile> files;
        try
        {
            files = Library.List();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            files = [];
        }

        lock (_gate)
        {
            _files = files;
        }

        if (notify)
        {
            Changed?.Invoke();
        }
    }
}
