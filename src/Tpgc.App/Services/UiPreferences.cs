using System;
using Avalonia.Controls;
using Avalonia.Media;

namespace Tpgc.App.Services;

/// <summary>
/// Interface preferences that several windows follow: the zoom of every window and whether the
/// Calibration charts focus on the patch selected by hand. Preferences raises
/// <see cref="Changed"/> after it saves a change.
/// </summary>
public static class UiPreferences
{
    /// <summary>Scale of the whole interface, 0.75 to 1.25.</summary>
    public static double Zoom { get; private set; } = 1;

    public static event Action? Changed;

    public static void SetZoom(double zoom)
    {
        Zoom = Math.Clamp(double.IsFinite(zoom) ? zoom : 1, 0.75, 1.25);
    }

    public static void Raise() => Changed?.Invoke();

    /// <summary>
    /// Puts the window's content under a scale that follows <see cref="Zoom"/>, now and after each
    /// change.
    /// </summary>
    public static void Follow(Window window)
    {
        if (window.Content is not Control content || content is LayoutTransformControl) return;
        var host = new LayoutTransformControl();
        window.Content = null;
        host.Child = content;
        window.Content = host;
        void Apply() => host.LayoutTransform = Math.Abs(Zoom - 1) < 1e-6 ? null : new ScaleTransform(Zoom, Zoom);
        Apply();
        Action handler = Apply;
        Changed += handler;
        window.Closed += (_, _) => Changed -= handler;
    }
}
