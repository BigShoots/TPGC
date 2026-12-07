using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Tpgc.Lg.Patterns;

namespace Tpgc.App.ViewModels;

/// <summary>
/// The LG TV generator has no Start or Stop: while LG TV (internal) is the selected generator and nothing
/// else is running, connecting to the TV makes it the generator, and disconnecting switches its pattern off.
/// </summary>
public partial class GeneratorPageViewModel
{
    private void InitLgGenerator()
    {
        if (_lg is null) return;
        _lg.Changed += () => Dispatcher.UIThread.Post(() => _ = SyncLgGeneratorAsync());
        // Switch the TV's pattern off while the link is still there, before any disconnect closes it.
        _lg.BeforeClose = async () =>
        {
            if (_generators.Current is LgTvPatternGenerator) await _generators.StopAsync();
            Dispatcher.UIThread.Post(RefreshStatus);
        };
    }

    partial void OnSelectedKindChanged(GeneratorKind value) => _ = SyncLgGeneratorAsync();

    /// <summary>Starts the TV generator once the TV is connected, or stops it when the TV link has gone.</summary>
    private async Task SyncLgGeneratorAsync()
    {
        if (_lg is null || IsBusy) return;
        if (_lg.IsConnected && IsLg && _generators.Current is null)
        {
            await StartAsync();
        }
        else if (!_lg.IsConnected && _generators.Current is LgTvPatternGenerator)
        {
            await _generators.StopAsync();
            RefreshStatus();
        }
    }

    /// <summary>Takes the test pattern off the screen; the generator keeps running.</summary>
    [RelayCommand(CanExecute = nameof(IsRunning))]
    private async Task ClearPatternAsync()
    {
        ErrorText = "";
        try
        {
            if (_generators.Current is { } generator) await generator.ClearAsync();
        }
        catch (System.Exception error)
        {
            ErrorText = error.Message;
        }
    }
}
