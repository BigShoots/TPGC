using System;
using Avalonia.Controls;
using Tpgc.App.ViewModels;
using Tpgc.App.Views;
using Tpgc.Core.Settings;

namespace Tpgc.App.Services;

/// <summary>Opens TPGC Companion, from inside TPGC or on its own (TPGC --companion).</summary>
public static class CompanionHostLauncher
{
    /// <summary>The argument that starts TPGC as TPGC Companion only.</summary>
    public const string Argument = "--companion";

    private static CompanionHostWindow? _open;

    private static string Version => typeof(CompanionHostLauncher).Assembly.GetName().Version?.ToString(3) ?? "";

    /// <summary>True while this TPGC's companion window is open.</summary>
    public static bool IsOpen => _open is not null;

    /// <summary>Opens (or brings forward) the companion window of this running TPGC, on <paramref name="port"/> if given.</summary>
    public static void Open(AppSettings settings, SettingsStore? store, int? port = null)
    {
        if (port is { } listen) settings.CompanionHostPort = listen;
        if (_open is { } window)
        {
            window.Activate();
            return;
        }
        _open = new CompanionHostWindow { DataContext = new CompanionHostViewModel(settings, () => store?.Save(settings), Version) };
        _open.Closed += (_, _) => _open = null;
        _open.Show();
    }

    /// <summary>
    /// The window for TPGC run as TPGC Companion only. Another TPGC may be running on this computer
    /// with the same settings file, so each save reads the file again and changes only the companion's settings.
    /// </summary>
    public static Window CreateStandalone()
    {
        var store = new SettingsStore(AppPaths.DataDirectory);
        var settings = store.Load();
        void Save()
        {
            var fresh = store.Load();
            fresh.CompanionHostPort = settings.CompanionHostPort;
            fresh.CompanionHostDisplay = settings.CompanionHostDisplay;
            fresh.CompanionHostPaired = settings.CompanionHostPaired;
            store.Save(fresh);
        }
        return new CompanionHostWindow { DataContext = new CompanionHostViewModel(settings, Save, Version) };
    }
}
