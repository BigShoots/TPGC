using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Tpgc.Lg.Display;

namespace Tpgc.App.ViewModels;

/// <summary>
/// One cell of the LG display-control grid. A list change commits at once; a
/// slider or number change commits once the value has stopped moving.
/// </summary>
public partial class LgDisplayControlCellViewModel : ViewModelBase
{
    private readonly Action<LgDisplayControlCellViewModel, string> _commit;
    private readonly DispatcherTimer _settle;
    private bool _loading;

    public LgDisplayControlCellViewModel(LgDisplayControlCell cell, Action<LgDisplayControlCellViewModel, string> commit)
    {
        _commit = commit;
        Cell = cell;
        _settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _settle.Tick += (_, _) =>
        {
            _settle.Stop();
            if (Cell.DisplayValue != "--" && NumberValue == Cell.NumberValue) return;
            _commit(this, NumberValue.ToString(CultureInfo.InvariantCulture));
        };
        Load(cell);
    }

    /// <summary>The cell as last built from the TV's values.</summary>
    public LgDisplayControlCell Cell { get; private set; }

    public string Key => Cell.Key;

    public string Label => Cell.Label;

    public bool IsNumber => Cell.Kind == LgDisplayControlKind.Number;

    public bool IsSelect => Cell.Kind == LgDisplayControlKind.Select;

    public double Minimum => Cell.Minimum;

    public double Maximum => Cell.Maximum;

    private string OptionLabel(string value) => Key == "gamma" ? value switch
    {
        "low" => "1.9", "medium" => "2.2", "high1" => "2.4", "high2" => "BT.1886", _ => value
    } : value;

    public IReadOnlyList<string> Options => Cell.Options.Select(OptionLabel).Distinct().ToArray();

    public bool HasReason => Cell.Reason.Length > 0;

    public string Reason => Cell.Reason;

    [ObservableProperty]
    public partial string DisplayValue { get; set; } = "--";

    [ObservableProperty]
    public partial double NumberValue { get; set; }

    [ObservableProperty]
    public partial string? SelectedOption { get; set; }

    [ObservableProperty]
    public partial bool IsEnabled { get; set; }

    /// <summary>Shows a new reading of the cell without committing anything.</summary>
    public void Load(LgDisplayControlCell cell)
    {
        _loading = true;
        try
        {
            _settle.Stop();
            Cell = cell;
            DisplayValue = OptionLabel(cell.DisplayValue);
            NumberValue = cell.NumberValue;
            SelectedOption = cell.Supported && cell.DisplayValue != "--" ? DisplayValue : null;
            IsEnabled = cell.Supported;
            OnPropertyChanged(nameof(Options));
            OnPropertyChanged(nameof(Reason));
            OnPropertyChanged(nameof(HasReason));
        }
        finally
        {
            _loading = false;
        }
    }

    partial void OnNumberValueChanged(double value)
    {
        if (_loading || !IsNumber) return;
        var rounded = Math.Clamp(Math.Round(value), Minimum, Maximum);
        if (rounded != value)
        {
            NumberValue = rounded;
            return;
        }

        DisplayValue = rounded.ToString(CultureInfo.InvariantCulture);
        _settle.Stop();
        _settle.Start();
    }

    partial void OnSelectedOptionChanged(string? value)
    {
        if (_loading || !IsSelect || value is null || value == OptionLabel(Cell.DisplayValue)) return;
        DisplayValue = value;
        _commit(this, Cell.Options.FirstOrDefault(option => OptionLabel(option) == value) ?? value);
    }
}
