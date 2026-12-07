using System;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Tpgc.Core.Patterns;

namespace Tpgc.App.Views;

/// <summary>
/// A borderless full-screen window that shows one test image, or a looping frame sequence, on a
/// chosen display, for the patterns this computer draws itself.
/// </summary>
public sealed class PatternWindow : Window
{
    private readonly Image _image = new() { Stretch = Stretch.Fill };

    public PatternWindow()
    {
        Background = Brushes.Black;
        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowDecorations = Avalonia.Controls.WindowDecorations.None;
        Topmost = true;
        ShowInTaskbar = false;
        CanResize = false;
        SizeToContent = SizeToContent.Manual;
        Title = "TPGC pattern";
        Content = _image;
        RenderOptions.SetBitmapInterpolationMode(_image, BitmapInterpolationMode.None);
        ScalingChanged += (_, _) => QueueCover();
        // Escape or a click closes the pattern.
        KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape) Close(); };
        PointerPressed += (_, _) => Close();
    }

    /// <summary>The screen with this name, else the first one that is not the main display.</summary>
    public Screen? FindScreen(string? name)
    {
        var all = Screens.All;
        return all.Select((s, i) => (s, i)).FirstOrDefault(p => (string.IsNullOrWhiteSpace(p.s.DisplayName) ? $"Display {p.i + 1}" : p.s.DisplayName) == name).s
            ?? all.FirstOrDefault(s => !s.IsPrimary)
            ?? all.FirstOrDefault();
    }

    /// <summary>Moves to the display and covers it.</summary>
    /// <remarks>
    /// A borderless window sized from the display's own scaling. Full-screen mode is not used:
    /// on a display scaled differently from the main one it made the window too large.
    /// </remarks>
    public void PlaceOn(string? display)
    {
        if (FindScreen(display) is not { } screen) return;
        _screen = screen;
        if (IsVisible)
        {
            Cover(screen);
            QueueCover();
        }
        else
        {
            Position = screen.Bounds.Position;
            Width = screen.Bounds.Width / screen.Scaling;
            Height = screen.Bounds.Height / screen.Scaling;
        }
    }

    private Screen? _screen;
    private bool _coverQueued;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        QueueCover();
    }

    private void QueueCover()
    {
        if (_coverQueued) return;
        _coverQueued = true;
        // The display change can deliver a new DPI and a suggested rectangle after the window opens.
        Dispatcher.UIThread.Post(() =>
        {
            _coverQueued = false;
            if (IsVisible && _screen is { } screen) Cover(screen);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// Sizes the window to the display in physical pixels. On Windows this goes through the
    /// window handle, because with displays at different scaling the window would otherwise be
    /// sized with the scaling of the display it was created on.
    /// </summary>
    private void Cover(Screen screen)
    {
        var bounds = screen.Bounds;
        if (OperatingSystem.IsWindows() && TryGetPlatformHandle() is { HandleDescriptor: "HWND", Handle: var handle } && handle != IntPtr.Zero)
        {
            const uint noActivate = 0x0010;
            if (SetWindowPos(handle, new IntPtr(-1), bounds.X, bounds.Y, bounds.Width, bounds.Height, noActivate)) return;
        }
        Position = bounds.Position;
        Width = bounds.Width / DesktopScaling;
        Height = bounds.Height / DesktopScaling;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    /// <summary>Pixel size of the display the window is on, or will be put on.</summary>
    public PixelSize PixelSizeFor(string? display) => FindScreen(display)?.Bounds.Size ?? new PixelSize(1920, 1080);

    public void ShowImage(PatternImage image)
    {
        StopSequence();
        _image.Source = ToBitmap(image);
    }

    public void ShowBitmap(Bitmap bitmap)
    {
        StopSequence();
        _image.Source = bitmap;
    }

    private Avalonia.Threading.DispatcherTimer? _sequenceTimer;

    /// <summary>Plays frames in a loop, each shown for <paramref name="frameTime"/>.</summary>
    public void ShowSequence(System.Collections.Generic.IReadOnlyList<Bitmap> frames, TimeSpan frameTime)
    {
        StopSequence();
        if (frames.Count == 0) return;
        var index = 0;
        _image.Source = frames[0];
        if (frames.Count == 1) return;
        _sequenceTimer = new Avalonia.Threading.DispatcherTimer(Avalonia.Threading.DispatcherPriority.Render) { Interval = frameTime };
        _sequenceTimer.Tick += (_, _) =>
        {
            index = (index + 1) % frames.Count;
            _image.Source = frames[index];
        };
        _sequenceTimer.Start();
    }

    private void StopSequence()
    {
        _sequenceTimer?.Stop();
        _sequenceTimer = null;
    }

    protected override void OnClosed(EventArgs e)
    {
        StopSequence();
        base.OnClosed(e);
    }

    /// <summary>Converts an RGB raster to a bitmap.</summary>
    public static WriteableBitmap ToBitmap(PatternImage image)
    {
        var bitmap = new WriteableBitmap(new PixelSize(image.Width, image.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var buffer = bitmap.Lock();
        var row = new byte[image.Width * 4];
        for (var y = 0; y < image.Height; y++)
        {
            var src = y * image.Width * 3;
            for (var x = 0; x < image.Width; x++)
            {
                row[x * 4] = image.Rgb[src + x * 3 + 2];
                row[x * 4 + 1] = image.Rgb[src + x * 3 + 1];
                row[x * 4 + 2] = image.Rgb[src + x * 3];
                row[x * 4 + 3] = 255;
            }
            Marshal.Copy(row, 0, buffer.Address + y * buffer.RowBytes, row.Length);
        }
        return bitmap;
    }
}
