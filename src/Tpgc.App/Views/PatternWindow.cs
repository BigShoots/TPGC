using System;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Tpgc.Core.Patterns;

namespace Tpgc.App.Views;

/// <summary>
/// A borderless full-screen window that shows one test image on a chosen display, for the
/// patterns this computer draws itself.
/// </summary>
public sealed class PatternWindow : Window
{
    private readonly Image _image = new() { Stretch = Stretch.Fill };

    public PatternWindow()
    {
        Background = Brushes.Black;
        Topmost = true;
        ShowInTaskbar = false;
        CanResize = false;
        Title = "TPGC pattern";
        Content = _image;
        RenderOptions.SetBitmapInterpolationMode(_image, BitmapInterpolationMode.None);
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

    /// <summary>Moves to the display and fills it.</summary>
    public void PlaceOn(string? display)
    {
        if (FindScreen(display) is { } screen)
        {
            WindowState = WindowState.Normal;
            Position = screen.Bounds.Position;
            Width = screen.Bounds.Width / screen.Scaling;
            Height = screen.Bounds.Height / screen.Scaling;
        }
        WindowState = WindowState.FullScreen;
    }

    /// <summary>Pixel size of the display the window is on, or will be put on.</summary>
    public PixelSize PixelSizeFor(string? display) => FindScreen(display)?.Bounds.Size ?? new PixelSize(1920, 1080);

    public void ShowImage(PatternImage image) => _image.Source = ToBitmap(image);

    public void ShowBitmap(Bitmap bitmap) => _image.Source = bitmap;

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
