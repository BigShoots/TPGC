using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;
using Tpgc.App.Views;
using Tpgc.Core.Patterns;
using Tpgc.Core.Settings;
using Tpgc.Generators.PGenerator;
using Tpgc.Lg.Patterns;

namespace Tpgc.App.ViewModels;

/// <summary>A built-in test image on the Patterns page.</summary>
public sealed partial class PatternTile(DiagnosticPattern pattern, Bitmap thumbnail) : ObservableObject
{
    public DiagnosticPattern Pattern { get; } = pattern;
    public string Title { get; } = DiagnosticPatterns.Title(pattern);
    public string Group { get; } = DiagnosticPatterns.Group(pattern).ToUpperInvariant();
    public Bitmap Thumbnail { get; } = thumbnail;

    [ObservableProperty]
    public partial bool IsShowing { get; set; }
}

/// <summary>An image of the user's on the Patterns page.</summary>
public sealed partial class ImageTile(string path, Bitmap? thumbnail) : ObservableObject
{
    public string Path { get; } = path;
    public string Title { get; } = System.IO.Path.GetFileNameWithoutExtension(path);
    public Bitmap? Thumbnail { get; } = thumbnail;

    [ObservableProperty]
    public partial bool IsShowing { get; set; }

    /// <summary>True after the first press of Delete; the second press deletes.</summary>
    [ObservableProperty]
    public partial bool ConfirmDelete { get; set; }
}

/// <summary>
/// Diagnostic test images for setting a display's basic picture controls, shown through the
/// pattern generator in use: by name on a PGenerator, as boxes by the TV's own generator, and
/// otherwise full screen by this computer on the chosen display.
/// </summary>
public partial class PatternsPageViewModel : PageViewModel
{
    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif"];

    private readonly GeneratorService _generators;
    private readonly LgService? _lg;
    private readonly AppSettings _settings;
    private PatternWindow? _window;

    public PatternsPageViewModel(GeneratorService generators, AppSettings settings, LgService? lg = null)
    {
        _generators = generators;
        _settings = settings;
        _lg = lg;
        foreach (var pattern in DiagnosticPatterns.All)
            Tiles.Add(new PatternTile(pattern, PatternWindow.ToBitmap(DiagnosticPatterns.Render(pattern, 320, 180))));
        RefreshDisplays();
        LoadImages();
        _generators.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(RefreshTarget);
        RefreshTarget();
    }

    public override string Title => "Patterns";
    public override string Icon => Icons.Grid;

    public ObservableCollection<PatternTile> Tiles { get; } = [];
    public ObservableCollection<ImageTile> Images { get; } = [];
    public ObservableCollection<DisplayChoice> Displays { get; } = [];

    [ObservableProperty]
    public partial DisplayChoice? SelectedDisplay { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StopCommand))]
    public partial string Showing { get; set; } = "";

    [ObservableProperty]
    public partial string Info { get; set; } = "Choose a pattern to see what it is for.";

    [ObservableProperty]
    public partial string TargetText { get; set; } = "";

    [ObservableProperty]
    public partial string ErrorText { get; set; } = "";

    /// <summary>True when this computer draws the patterns, so the display choice matters.</summary>
    [ObservableProperty]
    public partial bool ShowsLocally { get; set; } = true;

    public string LibraryFolder => Path.Combine(AppPaths.DataDirectory, "patterns");

    public bool IsShowing => Showing.Length > 0;

    partial void OnShowingChanged(string value) => OnPropertyChanged(nameof(IsShowing));

    private void RefreshDisplays()
    {
        var keep = SelectedDisplay?.Name ?? _settings.BuiltInDisplay;
        Displays.Clear();
        foreach (var display in DisplayCatalog.List()) Displays.Add(display);
        SelectedDisplay = Displays.FirstOrDefault(d => d.Name == keep) ?? Displays.FirstOrDefault(d => !d.IsPrimary) ?? Displays.FirstOrDefault();
    }

    private void RefreshTarget()
    {
        switch (_generators.Current)
        {
            case PGeneratorRemoteGenerator:
                TargetText = "Patterns are shown by the PGenerator, in its current signal mode.";
                ShowsLocally = false;
                break;
            case LgTvPatternGenerator:
                TargetText = "Patterns are drawn by the TV over its input, in the mode the TV is in. The TV draws boxes only, so the patterns are simplified and Overscan is not available.";
                ShowsLocally = false;
                break;
            default:
                TargetText = "This computer shows the patterns full screen on the display chosen below, in SDR. Press Escape or click the pattern to close it.";
                ShowsLocally = true;
                break;
        }
    }

    private void LoadImages()
    {
        Images.Clear();
        if (!Directory.Exists(LibraryFolder)) return;
        foreach (var file in Directory.EnumerateFiles(LibraryFolder).Where(IsImage).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            Images.Add(new ImageTile(file, Thumbnail(file)));
    }

    private static bool IsImage(string path) => ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    private static Bitmap? Thumbnail(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return Bitmap.DecodeToWidth(stream, 320);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Copies images into the library; other files are skipped.</summary>
    public void AddFiles(IEnumerable<string> paths)
    {
        ErrorText = "";
        Directory.CreateDirectory(LibraryFolder);
        var skipped = 0;
        foreach (var path in paths)
        {
            if (!IsImage(path)) { skipped++; continue; }
            File.Copy(path, Path.Combine(LibraryFolder, Path.GetFileName(path)), overwrite: true);
        }
        LoadImages();
        if (skipped > 0) ErrorText = $"{skipped} file(s) skipped: only PNG, JPEG, BMP and GIF images can be added. Videos come later.";
    }

    [RelayCommand]
    private async Task ShowPatternAsync(PatternTile tile)
    {
        ErrorText = "";
        Info = DiagnosticPatterns.Description(tile.Pattern);
        if (tile.IsShowing)
        {
            await StopAsync();
            return;
        }
        try
        {
            switch (_generators.Current)
            {
                case PGeneratorRemoteGenerator pgenerator:
                    await pgenerator.ShowNamedPatternAsync(DiagnosticPatterns.Name(tile.Pattern));
                    break;
                case LgTvPatternGenerator tv:
                {
                    var signal = await TvSignalAsync();
                    Info = DiagnosticPatterns.Description(tile.Pattern, signal);
                    var boxes = DiagnosticPatterns.Boxes(tile.Pattern, signal, _settings.HdrMasteringPeakNits)
                        ?? throw new PatternGeneratorException($"The TV cannot draw {tile.Title}: it needs lines finer than the TV's smallest box.");
                    await tv.ShowBoxesAsync(boxes);
                    break;
                }
                default:
                {
                    var window = LocalWindow();
                    var size = window.PixelSizeFor(SelectedDisplay?.Name);
                    window.ShowImage(DiagnosticPatterns.Render(tile.Pattern, size.Width, size.Height));
                    break;
                }
            }
            MarkShowing(tile.Title, tile);
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
        }
    }

    [RelayCommand]
    private async Task ShowImageAsync(ImageTile tile)
    {
        ErrorText = "";
        if (tile.IsShowing)
        {
            await StopAsync();
            return;
        }
        if (_generators.Current is PGeneratorRemoteGenerator or LgTvPatternGenerator)
        {
            ErrorText = _generators.Current is LgTvPatternGenerator
                ? "The TV's own generator draws boxes only and cannot show images."
                : "Sending your images to a PGenerator is not available yet. Stop the PGenerator on the Pattern Generator page to show them on this computer.";
            return;
        }
        try
        {
            var window = LocalWindow();
            await using var stream = File.OpenRead(tile.Path);
            window.ShowBitmap(new Bitmap(stream));
            Info = "Your image, scaled to fill the display.";
            MarkShowing(tile.Title, tile);
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
        }
    }

    [RelayCommand]
    private void DeleteImage(ImageTile tile)
    {
        if (!tile.ConfirmDelete)
        {
            tile.ConfirmDelete = true;
            return;
        }
        try
        {
            File.Delete(tile.Path);
            Images.Remove(tile);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ErrorText = error.Message;
        }
    }

    [RelayCommand]
    private void OpenFolder()
    {
        Directory.CreateDirectory(LibraryFolder);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = LibraryFolder, UseShellExecute = true });
    }

    private bool CanStop() => IsShowing;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private async Task StopAsync()
    {
        ErrorText = "";
        try
        {
            if (_window is not null)
            {
                var window = _window;
                _window = null;
                window.Close();
            }
            else if (_generators.Current is PGeneratorRemoteGenerator or LgTvPatternGenerator)
            {
                await _generators.ClearAsync();
            }
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
        }
        MarkShowing("", null);
    }

    private void MarkShowing(string name, object? tile)
    {
        foreach (var t in Tiles) t.IsShowing = ReferenceEquals(t, tile);
        foreach (var t in Images) t.IsShowing = ReferenceEquals(t, tile);
        Showing = name;
    }

    private PatternWindow LocalWindow()
    {
        if (_window is null)
        {
            _window = new PatternWindow();
            _window.Closed += (_, _) =>
            {
                if (_window is null) return;
                _window = null;
                MarkShowing("", null);
            };
            _window.PlaceOn(SelectedDisplay?.Name);
            _window.Show();
        }
        else
        {
            _window.PlaceOn(SelectedDisplay?.Name);
        }
        return _window;
    }

    private async Task<SignalMode> TvSignalAsync()
    {
        if (_lg is null || !_lg.IsConnected) return SignalMode.Sdr;
        try
        {
            var status = await _lg.GetStatusAsync();
            return status.Signal switch { "hdr10" => SignalMode.Hdr10, "dv" => SignalMode.DolbyVision, _ => SignalMode.Sdr };
        }
        catch (Exception)
        {
            return SignalMode.Sdr;
        }
    }
}
