using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Tpgc.Meters;
using Tpgc.Meters.Corrections;

namespace Tpgc.App.Services;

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
            tools is null ? null : new ArgyllToolRunner(new ArgyllLocator(tools)),
            Path.Combine(AppPaths.InstallDirectory, "argyll", "ccss"));
    });

    private readonly object _gate = new();
    private IReadOnlyList<CorrectionFile> _files = [];
    private string? _pendingSelection;
    private string? _pendingMeter;

    /// <summary>Creates a catalogue.</summary>
    /// <param name="bundledDirectory">Folder of the shipped corrections, or null when the tools are missing.</param>
    /// <param name="userDirectory">Folder of the user's corrections.</param>
    /// <param name="tools">Runs ccxxmake and oeminst; null when the tools are missing.</param>
    /// <param name="extraDirectory">Additional display spectra bundled alongside the app.</param>
    public CorrectionCatalog(string? bundledDirectory, string userDirectory, IArgyllToolRunner? tools, string? extraDirectory = null)
    {
        BundledDirectory = bundledDirectory;
        UserDirectory = userDirectory;
        Tools = tools;
        Library = new CorrectionLibrary(bundledDirectory ?? Path.Combine(userDirectory, "no-bundled-corrections"), userDirectory, extraDirectory);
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

    /// <summary>Reads the folders again and tells the pages.</summary>
    public void Refresh() => Refresh(notify: true);

    /// <summary>
    /// The display types for the meter: the presets, then the user's corrections, then the
    /// shipped ones, each named with its format.
    /// </summary>
    public IReadOnlyList<DisplayTypeOption> DisplayTypeOptions() => DisplayTypeList.Build(Files);

    /// <summary>Asks the meter page to use a correction (a display type key) next time the meter connects.</summary>
    /// <param name="key">The display type key.</param>
    /// <param name="meterDevicePath">The meter the correction was made for (a CCMX's target colorimeter), selected with it; or null.</param>
    public void RequestUse(string key, string? meterDevicePath = null)
    {
        lock (_gate)
        {
            _pendingSelection = key;
            _pendingMeter = meterDevicePath;
        }

        Changed?.Invoke();
    }

    /// <summary>Puts back a request that could not be met yet (its CCMX belongs to another meter), without notifying.</summary>
    public void KeepPendingSelection(string key)
    {
        lock (_gate)
        {
            _pendingSelection ??= key;
        }
    }

    /// <summary>Takes the meter the pending correction asked for, once.</summary>
    public string? TakePendingMeter()
    {
        lock (_gate)
        {
            string? path = _pendingMeter;
            _pendingMeter = null;
            return path;
        }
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
