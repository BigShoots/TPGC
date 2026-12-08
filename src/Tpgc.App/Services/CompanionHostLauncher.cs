using System;
using Avalonia.Controls;
using Tpgc.App.ViewModels;
using Tpgc.App.Views;
using Tpgc.Core.Settings;

namespace Tpgc.App.Services;

/// <summary>Runs TPGC as TPGC Companion only (TPGC --companion, the TPGC Companion shortcut).</summary>
public static class CompanionHostLauncher
{
    /// <summary>The argument that starts TPGC as TPGC Companion only.</summary>
    public const string Argument = "--companion";

    private static string Version => typeof(CompanionHostLauncher).Assembly.GetName().Version?.ToString(3) ?? "";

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
