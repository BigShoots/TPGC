using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Tpgc.App.Services;
using Tpgc.Core.Settings;

namespace Tpgc.App.ViewModels;

/// <summary>
/// "Patches from" for a run (the WebUI's patch provider radio): the built-in patch generator on
/// this computer, the PGenerator or madTPG at their saved addresses, or the generator already
/// running when it is none of those (the LG TV's own patches). <see cref="EnsureAsync"/> starts
/// the chosen generator when it is not the one running.
/// </summary>
public sealed partial class PatchSourceChooser : ObservableObject
{
    private readonly GeneratorService _generators;
    private readonly AppSettings _settings;

    public PatchSourceChooser(GeneratorService generators, AppSettings settings)
    {
        _generators = generators;
        _settings = settings;
    }

    [ObservableProperty] public partial bool FromCurrent { get; set; }
    [ObservableProperty] public partial bool FromBuiltIn { get; set; }
    [ObservableProperty] public partial bool FromPGenerator { get; set; }
    [ObservableProperty] public partial bool FromMadTpg { get; set; }
    [ObservableProperty] public partial bool ShowCurrent { get; set; }
    [ObservableProperty] public partial string CurrentLabel { get; set; } = "";

    /// <summary>The built-in generator covers the whole display (borderless) instead of a resizable window.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Windowed))]
    public partial bool Fullscreen { get; set; }

    /// <summary>The inverse of <see cref="Fullscreen"/>, for a radio pair.</summary>
    public bool Windowed
    {
        get => !Fullscreen;
        set => Fullscreen = !value;
    }

    /// <summary>The heading: what is running now.</summary>
    public string Heading => "Patches from (now: " + (_generators.Current?.Info.DisplayName ?? "no generator") + ")";

    public string BuiltInLabel => "TPGC Pattern Generator";

    public string PGeneratorLabel => PGeneratorConfigured
        ? $"PGenerator at {_settings.PGeneratorAddress}"
        : "PGenerator (set its address in the Pattern Generator window first)";

    public string MadTpgLabel => MadTpgConfigured
        ? $"madTPG on {_settings.MadTpgAddress}, madVR 3D LUT bypassed"
        : "madTPG (set its address in the Pattern Generator window first)";

    public bool PGeneratorConfigured => _settings.PGeneratorAddress is { Length: > 0 };

    public bool MadTpgConfigured => _settings.MadTpgAddress is { Length: > 0 };

    /// <summary>The kind of the running generator: builtin, pgenerator, madtpg, other, or none.</summary>
    public string CurrentKind => _generators.Current switch
    {
        null => "none",
        Tpgc.PatchGenerator.BuiltInPatchGenerator { IsRemote: true } => "other",
        Tpgc.PatchGenerator.BuiltInPatchGenerator => "builtin",
        Tpgc.Generators.PGenerator.PGeneratorRemoteGenerator => "pgenerator",
        Tpgc.Generators.MadTpg.MadTpgGenerator => "madtpg",
        _ => "other",
    };

    /// <summary>The kind the radios ask for.</summary>
    public string WantedKind => FromCurrent ? CurrentKind : FromPGenerator ? "pgenerator" : FromMadTpg ? "madtpg" : "builtin";

    /// <summary>Selects the running generator (or the last one used) before the dialog opens.</summary>
    public void Prepare()
    {
        var kind = CurrentKind;
        ShowCurrent = kind == "other";
        CurrentLabel = "Keep " + (_generators.Current?.Info.DisplayName ?? "the current generator");
        FromCurrent = kind == "other";
        FromPGenerator = kind == "pgenerator" || (kind == "none" && _settings.Generator == "pgenerator" && PGeneratorConfigured);
        FromMadTpg = kind == "madtpg" || (kind == "none" && _settings.Generator == "madtpg" && MadTpgConfigured);
        FromBuiltIn = !FromCurrent && !FromPGenerator && !FromMadTpg;
        Fullscreen = _settings.BuiltInFullscreen;
        OnPropertyChanged(nameof(Heading));
        OnPropertyChanged(nameof(PGeneratorLabel));
        OnPropertyChanged(nameof(MadTpgLabel));
        OnPropertyChanged(nameof(PGeneratorConfigured));
        OnPropertyChanged(nameof(MadTpgConfigured));
    }

    /// <summary>Updates the heading after a generator started or stopped elsewhere.</summary>
    public void RefreshHeading() => OnPropertyChanged(nameof(Heading));

    /// <summary>
    /// Starts the chosen generator when it is not the one running, or switches the running built-in one
    /// to the chosen display mode. Returns an error, or null.
    /// </summary>
    public async Task<string?> EnsureAsync()
    {
        var wanted = WantedKind;
        if (wanted == "builtin" && _generators.Current is Tpgc.PatchGenerator.BuiltInPatchGenerator { IsRemote: false } running)
        {
            // The running window switches mode in place.
            _settings.BuiltInFullscreen = Fullscreen;
            running.SetFullscreen(Fullscreen);
            return null;
        }
        if (wanted == CurrentKind) return null;
        try
        {
            switch (wanted)
            {
                case "pgenerator":
                    await _generators.StartPGeneratorAsync(_settings.PGeneratorAddress!);
                    break;
                case "madtpg":
                    await _generators.StartMadTpgAsync(_settings.MadTpgAddress!);
                    break;
                default:
                    _settings.BuiltInFullscreen = Fullscreen;
                    await _generators.StartBuiltInAsync(_settings.BuiltInDisplay, Fullscreen);
                    break;
            }
            // Remembered with the rest of the settings the next time they are saved.
            _settings.Generator = wanted;
            return null;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return "The patch generator could not be started: " + error.Message;
        }
    }
}
