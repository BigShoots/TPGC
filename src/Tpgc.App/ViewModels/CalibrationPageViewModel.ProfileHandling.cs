using System;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Tpgc.PatchGenerator;

namespace Tpgc.App.ViewModels;

/// <summary>One entry of the Profile handling list.</summary>
public sealed record ProfileHandlingChoice(ProfileCorrection Value, string Key, string Label)
{
    public override string ToString() => Label;
}

public partial class CalibrationPageViewModel
{
    private bool _loadingProfileHandling;
    private ProfileHandlingChoice? _appliedProfileHandling;
    private string _profileHandlingPlatform = "";

    /// <summary>System, None, cLUT and Matrix, with the system entry named for the generator's platform.</summary>
    public ObservableCollection<ProfileHandlingChoice> ProfileHandlingChoices { get; } = [];

    [ObservableProperty]
    public partial ProfileHandlingChoice? SelectedProfileHandling { get; set; }

    [ObservableProperty]
    public partial string ProfileHandlingNote { get; set; } = "";

    /// <summary>True when the running generator is the TPGC Pattern Generator or Companion, the ones that take the setting.</summary>
    [ObservableProperty]
    public partial bool ProfileHandlingAvailable { get; set; }

    /// <summary>The settings key for a handling.</summary>
    public static string ProfileHandlingKey(ProfileCorrection value) => BuiltInPatchGenerator.WireName(value);

    /// <summary>The handling stored under <paramref name="key"/>; anything unknown is System.</summary>
    public static ProfileCorrection ParseProfileHandling(string? key) => key switch
    {
        "none" => ProfileCorrection.None,
        "clut" => ProfileCorrection.Clut,
        "matrix" => ProfileCorrection.Matrix,
        _ => ProfileCorrection.System,
    };

    /// <summary>The operating system the patch window runs on: the Companion's report, else this computer.</summary>
    private string ProfileHandlingPlatform()
    {
        if (_generators.Current is BuiltInPatchGenerator { Status.Platform: { Length: > 0 } reported }) return reported;
        return OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";
    }

    private static string SystemLabel(string platform) => platform switch
    {
        "linux" => "Compositor profile handling (KWin)",
        "macos" => "ColorSync profile handling",
        _ => "Windows profile handling",
    };

    private void LoadProfileHandling(string? key)
    {
        var platform = ProfileHandlingPlatform();
        var keep = SelectedProfileHandling?.Value ?? ParseProfileHandling(key);
        _loadingProfileHandling = true;
        try
        {
            _profileHandlingPlatform = platform;
            ProfileHandlingChoices.Clear();
            ProfileHandlingChoices.Add(new(ProfileCorrection.System, "system", SystemLabel(platform)));
            ProfileHandlingChoices.Add(new(ProfileCorrection.None, "none", "None (no profile correction)"));
            ProfileHandlingChoices.Add(new(ProfileCorrection.Clut, "clut", "Active profile cLUT"));
            ProfileHandlingChoices.Add(new(ProfileCorrection.Matrix, "matrix", "Active profile matrix"));
            var chosen = ProfileHandlingChoices.First(c => c.Value == keep);
            SelectedProfileHandling = chosen;
            ApplyProfileHandling(chosen, save: false);
        }
        finally
        {
            _loadingProfileHandling = false;
        }
    }

    /// <summary>Follows the running generator: shows the setting for TPGC generators and names the system entry for its platform.</summary>
    private void RefreshProfileHandlingGenerator()
    {
        ProfileHandlingAvailable = _generators.Current is BuiltInPatchGenerator;
        if (ProfileHandlingPlatform() != _profileHandlingPlatform) LoadProfileHandling(null);
        else UpdateProfileHandlingNote();
    }

    partial void OnSelectedProfileHandlingChanged(ProfileHandlingChoice? value)
    {
        if (_loadingProfileHandling || value is null || value == _appliedProfileHandling) return;
        if (IsBusy || IsRunningSeries || IsContinuous)
        {
            // Blocked while a measurement runs: put the old choice back.
            ProfileHandlingNote = "Profile handling can't be changed while a measurement is running.";
            var back = _appliedProfileHandling;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                _loadingProfileHandling = true;
                SelectedProfileHandling = back;
                _loadingProfileHandling = false;
            });
            return;
        }
        ApplyProfileHandling(value, save: true);
    }

    private void ApplyProfileHandling(ProfileHandlingChoice choice, bool save)
    {
        _generators.SetProfileHandling(choice.Value);
        _appliedProfileHandling = choice;
        UpdateProfileHandlingNote();
        if (save)
        {
            _settings.ProfileHandling = choice.Key == "system" ? null : choice.Key;
            _store?.Save(_settings);
        }
    }

    private void UpdateProfileHandlingNote()
    {
        if (_appliedProfileHandling is not { } choice) return;
        var platform = _profileHandlingPlatform;
        var twice = platform switch
        {
            "linux" => " KWin applies an assigned profile itself, so clear it from the display first or the correction lands twice.",
            "macos" => " In HDR10 macOS still applies the display's ColorSync profile, so set the display to a neutral profile first or the correction lands twice.",
            _ => " In SDR, turn off the profile's system correction (MHC2) first or the correction lands twice. In HDR10 the generator sets the Windows MHC2 stage aside itself.",
        };
        var text = choice.Value switch
        {
            ProfileCorrection.None => "Patches go out exactly as sent, with no transform from the generator. Profile builds always measure this way.",
            ProfileCorrection.Clut => "The generator applies the B2A cLUT of the profile active on its display to every patch." + twice,
            ProfileCorrection.Matrix => "The generator applies the matrix and tone curves of the profile active on its display to every patch." + twice,
            _ => platform switch
            {
                "linux" => "The compositor applies whatever profile is assigned to the display, so readings go through it. Profile builds still measure with no correction.",
                "macos" => "macOS applies the display's ColorSync profile, so readings go through it. Profile builds still measure with no correction.",
                _ => "Windows applies the display's active profile, so readings go through it. On fullscreen HDR the generator applies the profile's MHC2 stage itself, since Windows skips it there. Profile builds still measure with no correction.",
            },
        };
        if (_generators.CorrectionLut is not null && choice.Value != ProfileCorrection.System)
            text = "The Correction LUT is on, so the generator uses system profile handling until it is set to None.";
        ProfileHandlingNote = text;
    }
}
