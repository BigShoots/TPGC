using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Tpgc.App.Services;
using Tpgc.Calibration.Sessions;
using Tpgc.Core.Settings;

namespace Tpgc.App.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    public MainViewModel() : this(new GeneratorService(), new SettingsStore(AppPaths.DataDirectory)) { }

    public MainViewModel(GeneratorService generators, SettingsStore store)
    {
        Generators = generators;
        Store = store;
        Settings = store.Load();
        Meters = new MeterService(generators);
        Lg = new LgService(AppPaths.DataDirectory);
        Sessions = new SessionStore(System.IO.Path.Combine(AppPaths.DataDirectory, "sessions"));
        var sessionPage = new SessionPageViewModel(Sessions);
        Pages =
        [
            new GeneratorPageViewModel(generators, store, Settings, Lg),
            new OutputPageViewModel(generators),
            new PatternsPageViewModel(generators, Settings, Lg),
            new CalibrationPageViewModel(generators, Meters, Settings, Sessions, sessionPage.Refresh, store, Lg),
            new PlaceholderPageViewModel("3D LUT", Icons.Cube, "Import, build and export 3D LUTs."),
            new PlaceholderPageViewModel("Display Profiler", Icons.Document, "ICC profiles for computer displays."),
            new PlaceholderPageViewModel("Meter Profiler", Icons.Probe, "Spectral corrections for colorimeters."),
            new LgPageViewModel(Lg, store, Settings),
            sessionPage,
            new SettingsPageViewModel(store, Settings),
        ];
        // A development run can open on another page: TPGC_START_PAGE names its title.
        var start = System.Environment.GetEnvironmentVariable("TPGC_START_PAGE");
        SelectedPage = System.Linq.Enumerable.FirstOrDefault(Pages, page => page.Title == start) ?? Pages[0];
    }

    public GeneratorService Generators { get; }

    public SettingsStore Store { get; }

    public AppSettings Settings { get; }

    public MeterService Meters { get; }

    public LgService Lg { get; }

    public SessionStore Sessions { get; }

    public ObservableCollection<PageViewModel> Pages { get; }

    [ObservableProperty]
    public partial PageViewModel SelectedPage { get; set; }

    public string Version => typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "";
}

internal static class Icons
{
    public const string Monitor = "M3 4h18v12H3z M8 20h8 M12 16v4";
    public const string Grid = "M4 4h7v7H4z M13 4h7v7h-7z M4 13h7v7H4z M13 13h7v7h-7z";
    public const string Target = "M12 3a9 9 0 1 0 0 18a9 9 0 0 0 0-18z M12 8a4 4 0 1 0 0 8a4 4 0 0 0 0-8z M12 1v4 M12 19v4 M1 12h4 M19 12h4";
    public const string Cube = "M12 2l9 5v10l-9 5l-9-5V7z M12 12l9-5 M12 12v10 M12 12L3 7";
    public const string Document = "M6 2h9l5 5v15H6z M15 2v5h5 M9 13h8 M9 17h8";
    public const string Probe = "M9 2h6v8a3 3 0 0 1-6 0z M12 13v5 M8 22h8 M12 18v4";
    public const string Tv = "M2 5h20v12H2z M8 21h8 M7 9h6 M7 12h4";
    public const string Folder = "M3 6h7l2 2h9v11H3z";
    public const string Gear = "M12 8a4 4 0 1 0 0 8a4 4 0 0 0 0-8z M12 2v3 M12 19v3 M2 12h3 M19 12h3 M4.9 4.9l2.1 2.1 M17 17l2.1 2.1 M4.9 19.1L7 17 M17 7l2.1-2.1";
}
