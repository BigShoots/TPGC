using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.Calibration.Lut;
using Tpgc.Generators.MadTpg;

namespace Tpgc.App.ViewModels;

/// <summary>One file in the LUT library list.</summary>
public partial class LutRowViewModel : ObservableObject
{
    private readonly LutPageViewModel _owner;

    internal LutRowViewModel(LutPageViewModel owner, LutLibraryEntry entry)
    {
        _owner = owner;
        Entry = entry;
    }

    /// <summary>The library entry.</summary>
    public LutLibraryEntry Entry { get; }

    /// <summary>The file name.</summary>
    public string Name => Entry.Name;

    /// <summary>Format, size and date, for the second line of the row.</summary>
    public string Detail => (Entry.IsMadVr ? "madVR 3DLUT" : "cube") + " · "
        + (Entry.Size >= 1 << 20 ? (Entry.Size / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB" : Math.Max(1, Entry.Size / 1024).ToString(CultureInfo.InvariantCulture) + " KB")
        + " · " + Entry.Modified.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    /// <summary>True for a .cube, which can be viewed and converted.</summary>
    public bool IsCube => !Entry.IsMadVr;

    /// <summary>The .3dlut button is offered: madVR files, and SDR or icc_ cubes.</summary>
    public bool CanMadVrFile => Entry.IsMadVr || !Entry.MadVrBlocked;

    /// <summary>Why the .3dlut conversion is unavailable.</summary>
    public string MadVrFileTip => CanMadVrFile ? "Download a madVR .3dlut" : "HDR LUTs are not converted for madVR (use an icc_ LUT)";

    /// <summary>The send to madVR button is shown (the generator in use is madTPG).</summary>
    public bool CanSendToMadVr => _owner.CanSendToMadVr && CanMadVrFile;

    [ObservableProperty]
    public partial bool IsViewed { get; set; }

    internal void Refresh() => OnPropertyChanged(nameof(CanSendToMadVr));

    [RelayCommand]
    private void View() => _owner.ViewSolved(Name);

    [RelayCommand]
    private Task DownloadCubeAsync() => _owner.DownloadCubeAsync(Name);

    [RelayCommand]
    private Task Download3dlAsync() => _owner.Download3dlAsync(Name);

    [RelayCommand]
    private Task Download3dlutAsync() => _owner.Download3dlutAsync(Name);

    [RelayCommand]
    private Task SendToMadVrAsync() => _owner.SendToMadVrAsync(Name);

    [RelayCommand]
    private void Delete() => _owner.AskDelete(Name);
}

public partial class LutPageViewModel
{
    /// <summary>The solved and imported LUTs, newest first.</summary>
    public ObservableCollection<LutRowViewModel> Luts { get; } = [];

    /// <summary>True when the library is empty.</summary>
    public bool HasNoLuts => Luts.Count == 0;

    /// <summary>Re-reads the LUT folder.</summary>
    [RelayCommand]
    private void RefreshLibrary()
    {
        Luts.Clear();
        try
        {
            foreach (var entry in Library.List())
                Luts.Add(new LutRowViewModel(this, entry) { IsViewed = entry.Name == _viewedName });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ErrorText = "The LUT folder could not be read: " + error.Message;
        }
        OnPropertyChanged(nameof(HasNoLuts));
    }

    // ---- 3D viewer ----

    private string? _viewedName;

    [ObservableProperty]
    public partial CubeLut? ViewerCube { get; set; }

    [ObservableProperty]
    public partial string ViewerTitle { get; set; } = "Select a solved LUT";

    [ObservableProperty]
    public partial bool ShowTargets { get; set; } = true;

    [ObservableProperty]
    public partial bool FullLattice { get; set; }

    [ObservableProperty]
    public partial double MarkerSize { get; set; } = 1;

    partial void OnMarkerSizeChanged(double value)
    {
        _prefs.MarkerSize = Math.Clamp(value, 0.2, 5);
        SavePrefs();
    }

    /// <summary>Loads a library .cube into the viewer.</summary>
    internal void ViewSolved(string name)
    {
        try
        {
            var cube = CubeFile.Parse(Library.ReadCube(name));
            if (!cube.Ok)
            {
                ErrorText = "Cannot view " + name + ": " + string.Join("; ", cube.Errors);
                return;
            }
            ViewerCube = cube;
            ViewerTitle = $"{name} ({cube.Size}³)";
            _viewedName = name;
            foreach (var row in Luts) row.IsViewed = row.Name == name;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ErrorText = "Cannot read " + name + ": " + error.Message;
        }
    }

    // ---- Downloads ----

    private async Task SaveAsAsync(string suggested, string extension, Func<string, Task> write)
    {
        if (PickSaveFile is null) return;
        var path = await PickSaveFile(suggested, extension);
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            await write(path);
            StatusText = "Saved " + Path.GetFileName(path) + ".";
            Tpgc.App.Services.Toasts.Show(StatusText);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ErrorText = "Could not save " + Path.GetFileName(path) + ": " + error.Message;
        }
    }

    private CubeLut ReadLibraryCube(string name)
    {
        var cube = CubeFile.Parse(Library.ReadCube(name));
        if (!cube.Ok) throw new InvalidDataException(string.Join("; ", cube.Errors));
        return cube;
    }

    internal Task DownloadCubeAsync(string name) => string.IsNullOrEmpty(name) ? Task.CompletedTask
        : SaveAsAsync(name, ".cube", path => File.WriteAllTextAsync(path, Library.ReadCube(name)));

    internal Task Download3dlAsync(string name) => string.IsNullOrEmpty(name) ? Task.CompletedTask
        : SaveAsAsync(Path.ChangeExtension(name, ".3dl"), ".3dl", path => File.WriteAllTextAsync(path, CubeFile.To3dl(ReadLibraryCube(name)), Encoding.ASCII));

    internal Task Download3dlutAsync(string name)
    {
        if (string.IsNullOrEmpty(name)) return Task.CompletedTask;
        if (name.EndsWith(".3dlut", StringComparison.OrdinalIgnoreCase))
            return SaveAsAsync(name, ".3dlut", path => Task.Run(() => File.Copy(Library.PathOf(name) ?? throw new FileNotFoundException("LUT file not found"), path, true)));
        var (gamut, hdr) = LutLibrary.MadVrParamsFromName(name);
        return SaveAsAsync(Path.ChangeExtension(name, ".3dlut"), ".3dlut", async path =>
        {
            var cube = ReadLibraryCube(name);
            var bytes = await Task.Run(() => CubeFile.ToMadVr3dlut(cube, gamut, hdr));
            await File.WriteAllBytesAsync(path, bytes);
        });
    }

    // ---- madVR ----

    /// <summary>True when the generator in use is madTPG, so LUTs can be sent to madVR.</summary>
    public bool CanSendToMadVr => _generators.Current is MadTpgGenerator;

    [ObservableProperty]
    public partial bool MadVrSave { get; set; }

    /// <summary>madVR's LUT slot for a gamut: 0 BT.709, 3 BT.2020, 4 DCI-P3.</summary>
    internal static int MadVrSlot(string gamut) => gamut switch
    {
        "bt2020" => 3,
        "p3d65" or "p3dci" => 4,
        _ => 0,
    };

    internal async Task SendToMadVrAsync(string name)
    {
        if (_generators.Current is not MadTpgGenerator madtpg)
        {
            ErrorText = "Start madTPG as the pattern generator to send LUTs to madVR.";
            return;
        }
        ErrorText = "";
        try
        {
            byte[] file;
            var (gamut, hdr) = LutLibrary.MadVrParamsFromName(name);
            if (name.EndsWith(".3dlut", StringComparison.OrdinalIgnoreCase))
            {
                file = await File.ReadAllBytesAsync(Library.PathOf(name) ?? throw new FileNotFoundException("LUT file not found"));
            }
            else
            {
                var cube = ReadLibraryCube(name);
                StatusText = "Converting " + name + " for madVR...";
                file = await Task.Run(() => CubeFile.ToMadVr3dlut(cube, gamut, hdr));
            }
            StatusText = "Sending " + name + " to madVR...";
            await madtpg.Load3dLutAsync(MadTpgGenerator.ExtractLutBlock(file), MadVrSlot(gamut), MadVrSave, hdr);
            StatusText = $"{name} loaded into madVR ({LutLibrary.GamutLabel(gamut)}{(hdr ? ", HDR" : "")}{(MadVrSave ? ", saved" : "")}).";
        }
        catch (Exception error)
        {
            ErrorText = "madVR did not take the LUT: " + error.Message;
        }
    }

    // ---- Delete ----

    [ObservableProperty]
    public partial bool IsDeleteOpen { get; set; }

    [ObservableProperty]
    public partial string DeleteName { get; set; } = "";

    internal void AskDelete(string name)
    {
        DeleteName = name;
        IsDeleteOpen = true;
    }

    [RelayCommand]
    private void CancelDelete() => IsDeleteOpen = false;

    [RelayCommand]
    private void ConfirmDelete()
    {
        IsDeleteOpen = false;
        try
        {
            Library.Delete(DeleteName);
            if (_viewedName == DeleteName)
            {
                _viewedName = null;
                ViewerCube = null;
                ViewerTitle = "Select a solved LUT";
            }
            StatusText = "Deleted " + DeleteName + ".";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ErrorText = "Could not delete " + DeleteName + ": " + error.Message;
        }
        RefreshLibrary();
    }

    // ---- Import and preview ----

    [ObservableProperty]
    public partial CubeLut? PreviewCube { get; set; }

    [ObservableProperty]
    public partial string PreviewName { get; set; } = "";

    [ObservableProperty]
    public partial string PreviewSummary { get; set; } = "";

    /// <summary>True when an imported cube is in the preview panel.</summary>
    public bool HasPreview => PreviewCube is not null;

    partial void OnPreviewCubeChanged(CubeLut? value)
    {
        OnPropertyChanged(nameof(HasPreview));
        PreviewViewCommand.NotifyCanExecuteChanged();
        PreviewDownload3dlCommand.NotifyCanExecuteChanged();
        PreviewDownload3dlutCommand.NotifyCanExecuteChanged();
    }

    /// <summary>madVR gamut choices for the preview conversion.</summary>
    public LutChoice[] PreviewGamuts { get; } =
    [
        new("BT.709", "bt709"),
        new("DCI-P3 D65", "p3d65"),
        new("DCI-P3 DCI", "p3dci"),
        new("BT.2020", "bt2020"),
    ];

    [ObservableProperty]
    public partial LutChoice? PreviewGamut { get; set; }

    [ObservableProperty]
    public partial bool PreviewHdr { get; set; }

    /// <summary>The preview text for a parsed cube: title, size, domain, values, neutral axis and checks.</summary>
    internal static string Summarize(CubeLut cube)
    {
        static string F(double v) => v.ToString("0.000", CultureInfo.InvariantCulture);
        var sb = new StringBuilder();
        if (cube.Title.Length > 0) sb.Append("Title: ").Append(cube.Title).Append('\n');
        sb.Append("Size: ").Append(cube.Size).Append("³ (").Append(cube.Nodes.ToString("N0", CultureInfo.InvariantCulture)).Append(" nodes)\n");
        sb.Append("Domain: ").Append(string.Join(" ", cube.DomainMin.Select(F))).Append(" to ").Append(string.Join(" ", cube.DomainMax.Select(F))).Append('\n');
        if (cube.ValueMin is { } lo && cube.ValueMax is { } hi) sb.Append("Values: ").Append(F(lo)).Append(" to ").Append(F(hi)).Append('\n');
        if (cube.Neutral.Count > 0)
        {
            var mid = cube.Neutral[cube.Neutral.Count / 2];
            sb.Append("Neutral axis mid node: ").Append(string.Join(" ", mid.Select(F))).Append('\n');
        }
        sb.Append(cube.Monotonic ? "Neutral axis is monotonic." : "Warning: the neutral axis is not monotonic.");
        if (cube.Errors.Count > 0) sb.Append('\n').Append(string.Join("\n", cube.Errors));
        return sb.ToString();
    }

    /// <summary>Imports a .cube: shows its preview and keeps a copy in the LUT library.</summary>
    [RelayCommand]
    private async Task ImportCubeAsync()
    {
        if (PickOpenFile is null) return;
        var path = await PickOpenFile("Import .cube", ["*.cube"]);
        if (string.IsNullOrEmpty(path)) return;
        await ImportCubeFileAsync(path);
    }

    internal async Task ImportCubeFileAsync(string path)
    {
        ErrorText = "";
        try
        {
            var text = await File.ReadAllTextAsync(path);
            var cube = CubeFile.Parse(text);
            PreviewName = Path.GetFileName(path);
            PreviewSummary = Summarize(cube);
            PreviewCube = cube.Ok ? cube : null;
            if (!cube.Ok)
            {
                ErrorText = "Not a usable .cube: " + string.Join("; ", cube.Errors);
                return;
            }
            PreviewGamut ??= PreviewGamuts[0];
            var stored = Library.ImportCube(PreviewName, text);
            RefreshLibrary();
            StatusText = "Imported as " + stored + ".";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ErrorText = "Import failed: " + error.Message;
        }
    }

    /// <summary>Imports a madVR .3dlut into the LUT library.</summary>
    [RelayCommand]
    private async Task ImportMadVrAsync()
    {
        if (PickOpenFile is null) return;
        var path = await PickOpenFile("Import madVR .3dlut", ["*.3dlut"]);
        if (string.IsNullOrEmpty(path)) return;
        ErrorText = "";
        try
        {
            var stored = Library.ImportMadVr(Path.GetFileName(path), await File.ReadAllBytesAsync(path));
            RefreshLibrary();
            StatusText = "Imported " + stored + ".";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ErrorText = "Import failed: " + error.Message;
        }
    }

    private bool CanUsePreview() => PreviewCube is not null;

    [RelayCommand(CanExecute = nameof(CanUsePreview))]
    private void PreviewView()
    {
        if (PreviewCube is not { } cube) return;
        ViewerCube = cube;
        ViewerTitle = $"{PreviewName} ({cube.Size}³)";
        _viewedName = null;
        foreach (var row in Luts) row.IsViewed = false;
    }

    [RelayCommand(CanExecute = nameof(CanUsePreview))]
    private Task PreviewDownload3dlAsync() => PreviewCube is { } cube
        ? SaveAsAsync(Path.ChangeExtension(PreviewName, ".3dl"), ".3dl", path => File.WriteAllTextAsync(path, CubeFile.To3dl(cube), Encoding.ASCII))
        : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanUsePreview))]
    private Task PreviewDownload3dlutAsync()
    {
        if (PreviewCube is not { } cube) return Task.CompletedTask;
        var gamut = PreviewGamut?.Key ?? "bt709";
        bool hdr = PreviewHdr;
        return SaveAsAsync(Path.ChangeExtension(PreviewName, ".3dlut"), ".3dlut", async path =>
        {
            var bytes = await Task.Run(() => CubeFile.ToMadVr3dlut(cube, gamut, hdr));
            await File.WriteAllBytesAsync(path, bytes);
        });
    }
}
