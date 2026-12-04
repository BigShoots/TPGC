using System;
using System.Collections.Generic;

namespace Tpgc.App.Services;

/// <summary>A display attached to this computer.</summary>
public sealed record DisplayChoice(string Name, string Description, bool IsPrimary)
{
    public override string ToString() => Description;
}

/// <summary>Lists the attached displays. The main window supplies the list once it is open.</summary>
public static class DisplayCatalog
{
    public static Func<IReadOnlyList<DisplayChoice>> Provider { get; set; } = () => [];

    public static IReadOnlyList<DisplayChoice> List() => Provider();
}
