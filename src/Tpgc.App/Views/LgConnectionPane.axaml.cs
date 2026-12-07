using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;

namespace Tpgc.App.Views;

public partial class LgConnectionPane : UserControl
{
    /// <summary>When set, an "LG TV settings..." button in the card's top right runs it.</summary>
    public static readonly StyledProperty<ICommand?> SettingsCommandProperty =
        AvaloniaProperty.Register<LgConnectionPane, ICommand?>(nameof(SettingsCommand));

    public LgConnectionPane() => InitializeComponent();

    public ICommand? SettingsCommand
    {
        get => GetValue(SettingsCommandProperty);
        set => SetValue(SettingsCommandProperty, value);
    }
}
