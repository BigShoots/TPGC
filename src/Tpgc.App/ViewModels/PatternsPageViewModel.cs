using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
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

/// <summary>A built-in tile on the Patterns page: a test image, or an AVS HD 709 video.</summary>
public sealed partial class PatternTile : ObservableObject
{
    public PatternTile(DiagnosticPattern pattern, Bitmap thumbnail)
    {
        Pattern = pattern;
        Title = DiagnosticPatterns.Title(pattern);
        Group = DiagnosticPatterns.Group(pattern);
        Thumbnail = thumbnail;
    }

    public PatternTile(AvsVideo video, Bitmap? thumbnail)
    {
        Video = video;
        Title = video.Title;
        Group = video.Group;
        Thumbnail = thumbnail;
    }

    /// <summary>The test image, or null for a video.</summary>
    public DiagnosticPattern? Pattern { get; }

    /// <summary>The AVS video, or null for a test image.</summary>
    public AvsVideo? Video { get; }

    public string Title { get; }
    public string Group { get; }
    [ObservableProperty]
    public partial Bitmap? Thumbnail { get; set; }

    /// <summary>"Test image" or "AVS video · SDR".</summary>
    public string Meta => Video is null ? "Test image" : "AVS video · SDR";

    /// <summary>The name and kind, for screen readers.</summary>
    public string AccessibleName => Title + ", " + Meta;

    [ObservableProperty]
    public partial bool IsShowing { get; set; }

    /// <summary>False for the videos while the generator in use cannot play them.</summary>
    [ObservableProperty]
    public partial bool IsAvailable { get; set; } = true;

    [ObservableProperty]
    public partial string Tip { get; set; } = "";
}

/// <summary>An image or video of the user's on the Patterns page.</summary>
public sealed partial class ImageTile(string path, DiagnosticAssetKind kind, Bitmap? thumbnail, int frames) : ObservableObject
{
    public string Path { get; } = path;
    public string FileName { get; } = System.IO.Path.GetFileName(path);
    public DiagnosticAssetKind Kind { get; } = kind;
    public string Title { get; } = System.IO.Path.GetFileNameWithoutExtension(path).Replace('_', ' ');
    public Bitmap? Thumbnail { get; } = thumbnail;
    public int Frames { get; } = frames;
    public bool IsVideo => Kind == DiagnosticAssetKind.Video;

    /// <summary>"Image", or "Video · 24 frames".</summary>
    public string Meta => IsVideo ? (Frames > 0 ? $"Video · {Frames} frames" : "Video · frames not prepared") : "Image";

    public string AccessibleName => Title + ", " + Meta;

    [ObservableProperty]
    public partial bool IsShowing { get; set; }

    /// <summary>True after the first press of Delete; the second press deletes.</summary>
    [ObservableProperty]
    public partial bool ConfirmDelete { get; set; }
}

/// <summary>A file in the Adding files dialog, with its progress.</summary>
public sealed partial class UploadRow(string path, DiagnosticAssetKind? kind, long size, bool limited) : ObservableObject
{
    public string Path { get; } = path;
    public string Name { get; } = System.IO.Path.GetFileName(path);
    public DiagnosticAssetKind? Kind { get; } = kind;
    public long Size { get; } = size;
    public bool IsVideo => Kind == DiagnosticAssetKind.Video;

    public IReadOnlyList<string> RangeChoices { get; } = ["Limited (16-235)", "Full (0-255)"];

    /// <summary>Video frames scaled to video levels (16-235) rather than full range.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RangeIndex))]
    public partial bool Limited { get; set; } = limited;

    public int RangeIndex
    {
        get => Limited ? 0 : 1;
        set => Limited = value == 0;
    }

    /// <summary>The range can be changed until the upload starts.</summary>
    [ObservableProperty]
    public partial bool CanChooseRange { get; set; } = true;

    [ObservableProperty]
    public partial double Percent { get; set; }

    [ObservableProperty]
    public partial string State { get; set; } = "";

    [ObservableProperty]
    public partial bool Failed { get; set; }

    [ObservableProperty]
    public partial bool Done { get; set; }
}

/// <summary>
/// Diagnostic test images and the AVS HD 709 test videos for setting a display's basic picture
/// controls, plus the user's own images and videos, shown through the pattern generator in use:
/// by name on a PGenerator, as boxes by the TV's own generator, and otherwise full screen by this
/// computer on the chosen display.
/// </summary>
public partial class PatternsPageViewModel : PageViewModel
{
    private readonly GeneratorService _generators;
    private readonly LgService? _lg;
    private readonly AppSettings _settings;
    private PatternWindow? _window;
    private SignalMode _clippingPreviewMode;
    private SignalMode _lgPatternMode;
    private readonly Dictionary<string, IReadOnlyList<Bitmap>> _sequences = new(StringComparer.Ordinal);

    public PatternsPageViewModel(GeneratorService generators, AppSettings settings, LgService? lg = null)
    {
        _generators = generators;
        _settings = settings;
        _lg = lg;
        foreach (var pattern in DiagnosticPatterns.All)
        {
            Tiles.Add(new PatternTile(pattern, PatternWindow.ToBitmap(DiagnosticPatterns.Render(pattern, 320, 180))));
            foreach (var video in DiagnosticAssets.AvsVideos.Where(v => v.Fallback == pattern))
                Tiles.Add(new PatternTile(video, FirstFrameThumbnail(Path.Combine(AppPaths.AvsDirectory, video.Name))));
        }
        RefreshDisplays();
        LoadImages();
        _generators.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(RefreshTarget);
        _generators.PatchShown += () => Avalonia.Threading.Dispatcher.UIThread.Post(YieldToMeasurement);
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

    /// <summary>Why the AVS videos cannot play with the generator in use, or empty.</summary>
    [ObservableProperty]
    public partial string AvsNote { get; set; } = "";

    /// <summary>True when this computer draws the patterns, so the display choice matters.</summary>
    [ObservableProperty]
    public partial bool ShowsLocally { get; set; } = true;

    public string LibraryFolder => Path.Combine(AppPaths.DataDirectory, "patterns");

    private string FramesFolder(string fileName) => Path.Combine(LibraryFolder, ".frames", fileName);

    public bool IsShowing => Showing.Length > 0;

    public bool HasImages => Images.Count > 0;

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
            case PGeneratorRemoteGenerator pgenerator:
                TargetText = "Patterns are shown by the PGenerator, in its current signal mode. Your images and videos are sent to it the first time they are shown.";
                ShowsLocally = false;
                AvsNote = pgenerator.CurrentConfig is { } config && config.Signal != SignalMode.Sdr
                    ? "The AVS HD 709 videos are SDR content. Switch Signal Mode to SDR and apply to play them."
                    : "";
                break;
            case LgTvPatternGenerator:
                TargetText = "Patterns are drawn by the TV over its input, in the mode the TV is in. The TV draws boxes only, so the patterns are simplified and Overscan is not available.";
                ShowsLocally = false;
                AvsNote = "The TV's own generator draws boxes only, so the AVS videos and your images cannot be shown. Use the test images.";
                break;
            default:
                TargetText = "This computer shows the patterns full screen on the display chosen below, in SDR. Press Escape or click the pattern to close it.";
                ShowsLocally = true;
                AvsNote = "";
                break;
        }
        RefreshClippingPreviews(_generators.Current switch
        {
            PGeneratorRemoteGenerator pgenerator => pgenerator.CurrentConfig?.Signal ?? SignalMode.Sdr,
            LgTvPatternGenerator => _lgPatternMode,
            _ => SignalMode.Sdr,
        });
        foreach (var tile in Tiles.Where(t => t.Video is not null))
        {
            tile.IsAvailable = AvsNote.Length == 0;
            tile.Tip = AvsNote.Length == 0 ? tile.Video!.Description : AvsNote;
        }
    }

    private void RefreshClippingPreviews(SignalMode signal)
    {
        var mode = signal == SignalMode.Hdr10 ? SignalMode.Hdr10 : SignalMode.Sdr;
        if (mode == _clippingPreviewMode) return;
        _clippingPreviewMode = mode;
        foreach (var tile in Tiles.Where(t => t.Pattern is DiagnosticPattern.BlackClipping or DiagnosticPattern.WhiteClipping))
        {
            var old = tile.Thumbnail;
            tile.Thumbnail = PatternWindow.ToBitmap(DiagnosticPatterns.Render(tile.Pattern!.Value, 320, 180, mode, _settings.HdrMasteringPeakNits));
            old?.Dispose();
        }
    }

    // ---- Library ----

    private void LoadImages()
    {
        Images.Clear();
        if (Directory.Exists(LibraryFolder))
        {
            foreach (var file in Directory.EnumerateFiles(LibraryFolder).Where(f => DiagnosticAssets.KindOf(f) is not null).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var kind = DiagnosticAssets.KindOf(file)!.Value;
                if (kind == DiagnosticAssetKind.Video)
                {
                    var frames = FramesFolder(Path.GetFileName(file));
                    Images.Add(new ImageTile(file, kind, FirstFrameThumbnail(frames), DiagnosticAssets.FramePaths(frames).Count));
                }
                else
                {
                    Images.Add(new ImageTile(file, kind, Thumbnail(file), 0));
                }
            }
        }
        OnPropertyChanged(nameof(HasImages));
    }

    private static Bitmap? FirstFrameThumbnail(string folder) =>
        DiagnosticAssets.FramePaths(folder) is { Count: > 0 } frames ? Thumbnail(frames[0]) : null;

    private static Bitmap? Thumbnail(string path)
    {
        try
        {
            if (Path.GetExtension(path).Equals(".ppm", StringComparison.OrdinalIgnoreCase))
                return PatternWindow.ToBitmap(DiagnosticAssets.ReadPpm(File.ReadAllBytes(path)));
            using var stream = File.OpenRead(path);
            return Bitmap.DecodeToWidth(stream, 320);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static Bitmap LoadBitmap(string path)
    {
        if (Path.GetExtension(path).Equals(".ppm", StringComparison.OrdinalIgnoreCase))
            return PatternWindow.ToBitmap(DiagnosticAssets.ReadPpm(File.ReadAllBytes(path)));
        using var stream = File.OpenRead(path);
        return new Bitmap(stream);
    }

    // ---- Adding files ----

    public ObservableCollection<UploadRow> Uploads { get; } = [];

    [ObservableProperty]
    public partial bool IsUploadOpen { get; set; }

    [ObservableProperty]
    public partial string UploadTitle { get; set; } = "";

    [ObservableProperty]
    public partial string UploadStatus { get; set; } = "";

    [ObservableProperty]
    public partial bool UploadStatusIsError { get; set; }

    /// <summary>Videos are waiting for their frame range to be chosen.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartUploadCommand))]
    [NotifyPropertyChangedFor(nameof(UploadCloseText))]
    public partial bool IsUploadWaiting { get; set; }

    /// <summary>Cancel before the upload starts, Close afterwards.</summary>
    public string UploadCloseText => IsUploadWaiting ? "Cancel" : "Close";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CloseUploadCommand))]
    public partial bool IsUploading { get; set; }

    private CancellationTokenSource? _uploadClose;

    /// <summary>
    /// Opens the Adding files dialog for the chosen files. With videos among them it waits for
    /// Upload, so each video's frame range can be chosen first; otherwise it starts at once.
    /// </summary>
    public void AddFiles(IEnumerable<string> paths)
    {
        ErrorText = "";
        _uploadClose?.Cancel();
        Uploads.Clear();
        var limited = _settings.DiagnosticVideoLimited;
        foreach (var path in paths)
        {
            long size = 0;
            try { size = new FileInfo(path).Length; } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            var row = new UploadRow(path, DiagnosticAssets.KindOf(path), size, limited);
            row.State = "Waiting (" + FormatBytes(size) + ")";
            Uploads.Add(row);
        }
        if (Uploads.Count == 0) return;
        UploadTitle = Uploads.Count == 1 ? "Adding 1 file" : $"Adding {Uploads.Count} files";
        UploadStatusIsError = false;
        IsUploadOpen = true;
        var videos = Uploads.Count(u => u.IsVideo);
        if (videos > 0)
        {
            UploadStatus = $"Choose the frame range for {(videos == 1 ? "the video" : "each video")}, then press Upload. Limited suits most video.";
            IsUploadWaiting = true;
            return;
        }
        UploadStatus = "";
        _ = RunUploadsAsync();
    }

    private bool CanStartUpload() => IsUploadWaiting;

    [RelayCommand(CanExecute = nameof(CanStartUpload))]
    private Task StartUploadAsync()
    {
        IsUploadWaiting = false;
        UploadStatus = "";
        if (Uploads.FirstOrDefault(u => u.IsVideo) is { } video) _settings.DiagnosticVideoLimited = video.Limited;
        return RunUploadsAsync();
    }

    private bool CanCloseUpload() => !IsUploading;

    [RelayCommand(CanExecute = nameof(CanCloseUpload))]
    private void CloseUpload()
    {
        _uploadClose?.Cancel();
        IsUploadWaiting = false;
        IsUploadOpen = false;
    }

    private async Task RunUploadsAsync()
    {
        IsUploading = true;
        var failures = 0;
        Directory.CreateDirectory(LibraryFolder);
        var remote = _generators.Current as PGeneratorRemoteGenerator;
        foreach (var row in Uploads)
        {
            row.CanChooseRange = false;
            try
            {
                await AddOneAsync(row, remote);
                row.Done = true;
                row.Percent = 100;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
                                              or InvalidDataException or PatternGeneratorException)
            {
                failures++;
                row.Failed = true;
                row.State = error.Message;
            }
        }
        IsUploading = false;
        LoadImages();
        if (failures == 0)
        {
            UploadTitle = "Files added";
            UploadStatus = Uploads.Count == 1 ? "The file is in Your patterns." : $"All {Uploads.Count} files are in Your patterns.";
            UploadStatusIsError = false;
            _uploadClose = new CancellationTokenSource();
            var token = _uploadClose.Token;
            _ = Task.Delay(2500, token).ContinueWith(t =>
            {
                if (!t.IsCanceled) Avalonia.Threading.Dispatcher.UIThread.Post(() => IsUploadOpen = false);
            }, TaskScheduler.Default);
        }
        else
        {
            UploadTitle = "Some files were not added";
            UploadStatus = $"{failures} of {Uploads.Count} could not be added; the reason is shown beside each.";
            UploadStatusIsError = true;
        }
    }

    private async Task AddOneAsync(UploadRow row, PGeneratorRemoteGenerator? remote)
    {
        if (row.Kind is not { } kind)
            throw new InvalidDataException("Not an accepted file type. Images: PNG, JPEG, BMP, PPM, GIF. Videos: MP4, M4V, MOV, WEBM, MKV, AVI, HEVC, H.264, TS, M2TS.");
        if (row.Size > DiagnosticAssets.MaxBytes(kind))
            throw new InvalidDataException($"Larger than the {(kind == DiagnosticAssetKind.Video ? "512 MB" : "64 MB")} limit.");
        var name = DiagnosticAssets.SafeFileName(row.Name, kind);
        var target = Path.Combine(LibraryFolder, name);
        row.State = "Copying...";
        row.Percent = 5;
        if (!string.Equals(Path.GetFullPath(row.Path), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            await Task.Run(() => File.Copy(row.Path, target, overwrite: true));
        if (kind == DiagnosticAssetKind.Image)
        {
            // Read it now so a broken file is reported here rather than when it is shown.
            await Task.Run(() => LoadBitmap(target).Dispose());
        }
        else
        {
            var ffmpeg = AppPaths.Ffmpeg ?? throw new InvalidOperationException(
                "Videos are turned into a short frame sequence with ffmpeg, which is not installed. Install ffmpeg (for example \"winget install ffmpeg\"), then add the video again.");
            row.State = "Preparing video frames...";
            row.Percent = 20;
            var frames = await DiagnosticAssets.ExtractFramesAsync(ffmpeg, target, FramesFolder(name), row.Limited);
            _sequences.Remove(name);
            row.State = $"Prepared {frames} frames";
        }
        row.Percent = remote is null ? 100 : 50;
        if (remote is not null)
        {
            row.State = "Sending to the PGenerator...";
            await SendToPGeneratorAsync(remote, kind, target, new Progress<double>(f => row.Percent = 50 + f * 50));
        }
        row.State = kind == DiagnosticAssetKind.Video ? $"Added ({DiagnosticAssets.FramePaths(FramesFolder(name)).Count} frames)" : "Added";
    }

    /// <summary>Stores a library file (and a video's frames) on the PGenerator.</summary>
    private async Task SendToPGeneratorAsync(PGeneratorRemoteGenerator remote, DiagnosticAssetKind kind, string path, IProgress<double>? progress)
    {
        var data = await File.ReadAllBytesAsync(path);
        var fileShare = kind == DiagnosticAssetKind.Video ? 0.5 : 1.0;
        var stored = await remote.UploadDiagnosticFileAsync(kind, Path.GetFileName(path), data,
            progress is null ? null : new Progress<double>(f => progress.Report(f * fileShare)));
        if (kind == DiagnosticAssetKind.Video)
        {
            var frames = new List<byte[]>();
            foreach (var frame in DiagnosticAssets.FramePaths(FramesFolder(Path.GetFileName(path))).Take(DiagnosticAssets.SequenceMaxFrames))
                frames.Add(await File.ReadAllBytesAsync(frame));
            if (frames.Count > 0)
                await remote.UploadVideoFramesAsync(stored, frames, progress is null ? null : new Progress<double>(f => progress.Report(0.5 + f * 0.5)));
        }
    }

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1048576 => (bytes / 1048576.0).ToString(bytes >= 104857600 ? "0" : "0.0", System.Globalization.CultureInfo.InvariantCulture) + " MB",
        >= 1024 => Math.Round(bytes / 1024.0).ToString(System.Globalization.CultureInfo.InvariantCulture) + " KB",
        _ => bytes.ToString(System.Globalization.CultureInfo.InvariantCulture) + " B",
    };

    // ---- Showing ----

    [RelayCommand]
    private async Task ShowPatternAsync(PatternTile tile)
    {
        ErrorText = "";
        if (tile.IsShowing)
        {
            await StopAsync();
            return;
        }
        if (tile.Video is { } video)
        {
            await ShowVideoAsync(tile, video);
            return;
        }
        var pattern = tile.Pattern!.Value;
        Info = DiagnosticPatterns.Description(pattern);
        try
        {
            switch (_generators.Current)
            {
                case PGeneratorRemoteGenerator pgenerator:
                    if (pgenerator.CurrentConfig is { } config)
                    {
                        Info = DiagnosticPatterns.Description(pattern, config.Signal, config.Range ?? SignalRange.Full);
                        RefreshClippingPreviews(config.Signal);
                    }
                    await pgenerator.ShowNamedPatternAsync(DiagnosticPatterns.Name(pattern));
                    break;
                case LgTvPatternGenerator tv:
                {
                    var signal = await TvSignalAsync();
                    _lgPatternMode = signal;
                    RefreshClippingPreviews(signal);
                    Info = DiagnosticPatterns.Description(pattern, signal);
                    var boxes = DiagnosticPatterns.Boxes(pattern, signal, _settings.HdrMasteringPeakNits)
                        ?? throw new PatternGeneratorException($"The TV cannot draw {tile.Title}: it needs lines finer than the TV's smallest box.");
                    await tv.ShowBoxesAsync(boxes, signal);
                    break;
                }
                default:
                {
                    var window = LocalWindow();
                    var size = window.PixelSizeFor(SelectedDisplay?.Name);
                    window.ShowImage(DiagnosticPatterns.Render(pattern, size.Width, size.Height));
                    break;
                }
            }
            MarkShowing(tile.Title, tile);
        }
        catch (DiagnosticTimeoutException error)
        {
            MarkShowing(tile.Title + " (unconfirmed)", tile);
            ErrorText = error.Message;
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
        }
    }

    private async Task ShowVideoAsync(PatternTile tile, AvsVideo video)
    {
        Info = video.Description;
        RefreshTarget();
        if (AvsNote.Length > 0)
        {
            ErrorText = AvsNote;
            return;
        }
        try
        {
            if (_generators.Current is PGeneratorRemoteGenerator pgenerator)
            {
                await pgenerator.ShowNamedPatternAsync(video.Name);
            }
            else
            {
                var frames = Sequence(video.Name, Path.Combine(AppPaths.AvsDirectory, video.Name));
                if (frames.Count == 0) throw new PatternGeneratorException($"The {video.Title} frames are missing from this installation.");
                var window = LocalWindow();
                window.ShowSequence(frames, TimeSpan.FromMilliseconds(DiagnosticAssets.FrameMilliseconds));
            }
            MarkShowing(video.Title + " (AVS video)", tile);
        }
        catch (DiagnosticTimeoutException error)
        {
            MarkShowing(video.Title + " (unconfirmed)", tile);
            ErrorText = error.Message;
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
        }
    }

    /// <summary>Decoded frames of a sequence folder, kept for the next showing.</summary>
    private IReadOnlyList<Bitmap> Sequence(string key, string folder)
    {
        if (_sequences.TryGetValue(key, out var cached)) return cached;
        var frames = DiagnosticAssets.FramePaths(folder).Select(LoadBitmap).ToList();
        if (frames.Count > 0) _sequences[key] = frames;
        return frames;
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
        if (_generators.Current is LgTvPatternGenerator)
        {
            ErrorText = "The TV's own generator draws boxes only and cannot show images or videos.";
            return;
        }
        try
        {
            if (_generators.Current is PGeneratorRemoteGenerator remote)
            {
                var onDevice = await remote.ListDiagnosticFilesAsync(tile.Kind);
                if (!onDevice.Contains(tile.FileName, StringComparer.Ordinal))
                {
                    Info = $"Sending {tile.Title} to the PGenerator...";
                    await SendToPGeneratorAsync(remote, tile.Kind, tile.Path, null);
                }
                await remote.ShowDiagnosticFileAsync(tile.Kind, tile.FileName);
                Info = tile.IsVideo ? "Your video, as a looping frame sequence on the PGenerator." : "Your image, scaled to fill the display by the PGenerator.";
            }
            else if (tile.IsVideo)
            {
                var frames = Sequence(tile.FileName, FramesFolder(tile.FileName));
                if (frames.Count == 0) throw new PatternGeneratorException("The video's frames have not been prepared. Delete it and add it again.");
                LocalWindow().ShowSequence(frames, TimeSpan.FromMilliseconds(DiagnosticAssets.FrameMilliseconds));
                Info = $"Your video: the first {DiagnosticAssets.SequenceMaxSeconds} seconds as {frames.Count} frames in a loop.";
            }
            else
            {
                LocalWindow().ShowBitmap(LoadBitmap(tile.Path));
                Info = "Your image, scaled to fill the display.";
            }
            MarkShowing(tile.Title, tile);
        }
        catch (DiagnosticTimeoutException error)
        {
            MarkShowing(tile.Title + " (unconfirmed)", tile);
            ErrorText = error.Message;
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
        }
    }

    [RelayCommand]
    private async Task DeleteImageAsync(ImageTile tile)
    {
        if (!tile.ConfirmDelete)
        {
            tile.ConfirmDelete = true;
            return;
        }
        try
        {
            if (tile.IsShowing) await StopAsync();
            File.Delete(tile.Path);
            var frames = FramesFolder(tile.FileName);
            if (Directory.Exists(frames)) Directory.Delete(frames, recursive: true);
            _sequences.Remove(tile.FileName);
            Images.Remove(tile);
            OnPropertyChanged(nameof(HasImages));
            if (_generators.Current is PGeneratorRemoteGenerator remote)
            {
                try { await remote.DeleteDiagnosticFileAsync(tile.Kind, tile.FileName); }
                catch (PatternGeneratorException) { /* Not on the device: nothing more to delete. */ }
            }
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
            return;
        }
        MarkShowing("", null);
    }

    /// <summary>A measurement patch replaces whatever diagnostic pattern is up (PGenerator+ clears the
    /// diagnostic highlight when a patch is shown): the local pattern window closes so the meter
    /// cannot read it, and "Now showing" is cleared.</summary>
    private void YieldToMeasurement()
    {
        if (_window is not null)
        {
            var window = _window;
            _window = null;
            window.Close();
        }
        if (Showing.Length > 0) MarkShowing("", null);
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
