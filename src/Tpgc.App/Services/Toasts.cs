using System;

namespace Tpgc.App.Services;

/// <summary>
/// Short confirmations shown for a few seconds in the corner of the main window (a file was saved, a
/// LUT was uploaded). Any thread may call <see cref="Show"/>.
/// </summary>
public static class Toasts
{
    public static event Action<string, bool>? Shown;

    public static void Show(string message, bool error = false)
    {
        if (!string.IsNullOrWhiteSpace(message)) Shown?.Invoke(message.Trim(), error);
    }
}
