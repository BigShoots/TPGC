using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;
using Tpgc.Core.Patterns;
using Tpgc.Core.Settings;
using Tpgc.PatchGenerator;

namespace Tpgc.App.ViewModels;

/// <summary>
/// The TPGC Companion on another computer: the address typed here, the pairing code asked for the
/// first time, and the companions already paired.
/// </summary>
public partial class GeneratorPageViewModel
{
    private CancellationTokenSource? _companionStart;
    private TaskCompletionSource<string?>? _companionCode;

    public bool IsCompanion => SelectedKind.Id == "companion";

    /// <summary>The companion's address as typed ("host" or "host:port"); localhost is this computer.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CompanionIsRemote))]
    public partial string CompanionAddress { get; set; } = "";

    /// <summary>True when the address is another computer's (it pairs with a code).</summary>
    public bool CompanionIsRemote => !IsThisComputer(CompanionAddress);

    private static bool IsThisComputer(string address)
    {
        try
        {
            var (host, _) = BuiltInPatchGenerator.ParseCompanionAddress(address);
            return host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || (System.Net.IPAddress.TryParse(host, out var ip) && System.Net.IPAddress.IsLoopback(ip));
        }
        catch (PatternGeneratorException)
        {
            return address.Trim().Length == 0;
        }
    }

    /// <summary>True while TPGC connects to the companion (and perhaps waits for the code).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCompanionCommand))]
    public partial bool WaitingForCompanion { get; set; }

    [ObservableProperty]
    public partial bool IsAskingCompanionCode { get; set; }

    [ObservableProperty]
    public partial string CompanionCodePrompt { get; set; } = "";

    [ObservableProperty]
    public partial string CompanionCode { get; set; } = "";

    public string PairedComputersText => _settings.CompanionComputers.Count switch
    {
        0 => "No computers are paired yet.",
        _ => "Paired: " + string.Join(", ", _settings.CompanionComputers.Select(c => c.Computer.Length > 0 ? c.Computer : c.Address)) + ".",
    };

    public bool HasPairedComputers => _settings.CompanionComputers.Count > 0;

    private void InitCompanion()
    {
        CompanionAddress = _settings.CompanionAddress ?? "localhost";
        RefreshPairedCompanions();
    }

    private void RefreshPairedCompanions()
    {
        OnPropertyChanged(nameof(PairedComputersText));
        OnPropertyChanged(nameof(HasPairedComputers));
    }

    private static string RemoteName(BuiltInPatchGenerator generator) =>
        generator.RemoteComputer.Length > 0 ? generator.RemoteComputer : generator.RemoteAddress;

    private async Task StartCompanionAsync()
    {
        if (CompanionAddress.Trim().Length == 0) CompanionAddress = "localhost";
        var address = CompanionAddress.Trim();
        var (host, port) = BuiltInPatchGenerator.ParseCompanionAddress(address);
        _companionStart = new CancellationTokenSource();
        WaitingForCompanion = true;
        StatusText = "Connecting to TPGC Companion…";
        DetailText = $"At {host}:{port}.";
        try
        {
            try
            {
                await _generators.StartAsync(NewCompanionGenerator(address, host, port), _companionStart.Token);
            }
            catch (PatternGeneratorException) when (IsThisComputer(address))
            {
                // No TPGC Companion runs on this computer: TPGC shows the patches itself on the chosen display.
                await _generators.StartBuiltInAsync(SelectedDisplay?.Name, Fullscreen, _companionStart.Token);
            }
        }
        finally
        {
            WaitingForCompanion = false;
            EndCompanionCode(null);
            _companionStart.Dispose();
            _companionStart = null;
        }
    }

    private BuiltInPatchGenerator NewCompanionGenerator(string address, string host, int port)
    {
        var known = _settings.CompanionComputers.FirstOrDefault(c => SameAddress(c.Address, host, port));
        var generator = new BuiltInPatchGenerator(new BuiltInPatchGeneratorOptions
        {
            ExecutablePath = "",
            CompanionAddress = address,
            CompanionToken = known?.Token,
            Fullscreen = Fullscreen,
            AskPairingCode = AskCompanionCodeAsync,
        });
        generator.Paired += paired => Dispatcher.UIThread.Post(() => RememberCompanion(paired));
        generator.ConnectionLost += message => Dispatcher.UIThread.Post(async () =>
        {
            ErrorText = message;
            if (ReferenceEquals(_generators.Current, generator)) await _generators.StopAsync();
            RefreshStatus();
        });
        return generator;
    }

    private static bool SameAddress(string saved, string host, int port)
    {
        try
        {
            var (savedHost, savedPort) = BuiltInPatchGenerator.ParseCompanionAddress(saved);
            return savedPort == port && string.Equals(savedHost, host, StringComparison.OrdinalIgnoreCase);
        }
        catch (PatternGeneratorException)
        {
            return false;
        }
    }

    /// <summary>Shows the code box and waits for the user to type the code the companion shows (null when cancelled).</summary>
    private Task<string?> AskCompanionCodeAsync(string prompt, CancellationToken cancellationToken)
    {
        var answer = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        cancellationToken.Register(() => answer.TrySetResult(null));
        Dispatcher.UIThread.Post(() =>
        {
            _companionCode = answer;
            CompanionCodePrompt = prompt;
            CompanionCode = "";
            IsAskingCompanionCode = true;
            StatusText = "Waiting for the pairing code…";
        });
        return answer.Task;
    }

    private void EndCompanionCode(string? code)
    {
        IsAskingCompanionCode = false;
        var waiting = _companionCode;
        _companionCode = null;
        waiting?.TrySetResult(code);
    }

    [RelayCommand]
    private void SubmitCompanionCode()
    {
        var code = new string(CompanionCode.Where(char.IsDigit).ToArray());
        if (code.Length != 6)
        {
            ErrorText = "The code has six digits.";
            return;
        }
        ErrorText = "";
        StatusText = "Pairing…";
        EndCompanionCode(code);
    }

    [RelayCommand]
    private void CancelCompanionCode() => _companionStart?.Cancel();

    [RelayCommand(CanExecute = nameof(WaitingForCompanion))]
    private void CancelCompanion() => _companionStart?.Cancel();

    [RelayCommand]
    private void ForgetCompanions()
    {
        _settings.CompanionComputers.Clear();
        SaveSettings();
        RefreshPairedCompanions();
        Toasts.Show("TPGC forgot the paired computers. Each one asks for a code again next time.");
    }

    [RelayCommand]
    private void OpenCompanionHost() => CompanionHostLauncher.Open(_settings, _store);

    private void RememberCompanion(PairedCompanion paired)
    {
        // A computer that pairs again replaces its old token; so does another computer at the same address.
        _settings.CompanionComputers.RemoveAll(c =>
            (paired.Computer.Length > 0 && string.Equals(c.Computer, paired.Computer, StringComparison.OrdinalIgnoreCase))
            || string.Equals(c.Address, paired.Address, StringComparison.OrdinalIgnoreCase));
        _settings.CompanionComputers.Add(new PairedCompanionSetting
        {
            Address = paired.Address,
            Token = paired.Token,
            Computer = paired.Computer,
            Platform = paired.Platform,
            PairedUtc = DateTime.UtcNow,
        });
        SaveSettings();
        RefreshPairedCompanions();
        Toasts.Show($"Paired with TPGC Companion on {(paired.Computer.Length > 0 ? paired.Computer : paired.Address)}.");
    }
}
