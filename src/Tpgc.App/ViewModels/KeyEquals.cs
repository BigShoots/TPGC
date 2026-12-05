using System;
using System.Globalization;
using Avalonia.Data;
using Avalonia.Data.Converters;

namespace Tpgc.App.ViewModels;

/// <summary>Binds a radio button to a string key: checked when the value equals the parameter; checking it sets the value.</summary>
public sealed class KeyEquals : IValueConverter
{
    public static KeyEquals Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.Ordinal);

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? parameter?.ToString() : BindingOperations.DoNothing;
}
