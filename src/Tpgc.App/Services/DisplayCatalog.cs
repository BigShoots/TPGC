using System;
using System.Collections.Generic;
using System.Linq;

namespace Tpgc.App.Services;

/// <summary>A display attached to this computer.</summary>
public sealed record DisplayChoice(string Name, string Description, bool IsPrimary)
{
    /// <summary>The size in pixels, for the log.</summary>
    public string Size { get; init; } = "";

    public override string ToString() => Description;
}

/// <summary>Lists the attached displays. The main window supplies the list once it is open.</summary>
public static class DisplayCatalog
{
    public static Func<IReadOnlyList<DisplayChoice>> Provider { get; set; } = () => [];

    /// <summary>The name of the display TPGC's main window is on, or null when that is not known.</summary>
    public static Func<string?> AppDisplay { get; set; } = () => null;

    public static IReadOnlyList<DisplayChoice> List() => Provider();

    /// <summary>
    /// True when TPGC's main window is on the named display. Displays with the same name cannot be
    /// told apart and count as shared, as does the only display.
    /// </summary>
    public static bool SharesApp(string? display)
    {
        if (List().Count <= 1) return true;
        return display is not null && AppDisplay() is { } app && string.Equals(app, display, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The attached displays, which one was chosen and which one TPGC is on, for the log. The
    /// displays are numbered, as the log leaves names out.
    /// </summary>
    public static string Describe(string? chosen)
    {
        var displays = List();
        var app = AppDisplay();
        string Numbers(string? name)
        {
            var found = displays.Select((d, i) => (d, i)).Where(x => name is not null && x.d.Name == name).Select(x => $"#{x.i + 1}").ToList();
            return found.Count == 0 ? "unknown" : string.Join(" or ", found);
        }
        return $"Displays count={displays.Count} [{string.Join(", ", displays.Select((d, i) => $"#{i + 1} {d.Size}{(d.IsPrimary ? " main" : "")}"))}] " +
            $"chosen={Numbers(chosen)} tpgcOn={Numbers(app)} shared={SharesApp(chosen)}";
    }
}
