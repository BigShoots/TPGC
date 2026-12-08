using System;
using System.Collections.ObjectModel;
using System.Globalization;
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

/// <summary>A Patch Companion on another computer waiting to be let in, as the Pattern Generator window lists it.</summary>
public sealed record CompanionApprovalItem(string Id, string Title, string Detail, string Code)
{
    public bool HasCode => Code.Length > 0;
}

/// <summary>The Patch Companion on another computer: the address to give it, pairing, and the computers already paired.</summary>
public partial class GeneratorPageViewModel
{
    /// <summary>Where PGenerator+ ICC Tools (which includes the Patch Companion) is downloaded for the other computer.</summary>
    public const string CompanionDownloadUrl = "https://github.com/BigShoots/Pgenerator_Plus_ICC_Tools/releases";

    private BuiltInPatchGenerator? _companion;
    private CancellationTokenSource? _companionStart;

    public bool IsCompanion => SelectedKind.Id == "companion";

    /// <summary>The port TPGC listens on for the companion, as typed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CompanionAddresses), nameof(CompanionCommandLine))]
    public partial string CompanionPort { get; set; } = "8090";

    /// <summary>True while TPGC waits for the companion to connect (and perhaps pair).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCompanionCommand))]
    public partial bool WaitingForCompanion { get; set; }

    public ObservableCollection<CompanionApprovalItem> CompanionApprovals { get; } = [];

    public bool HasCompanionApprovals => CompanionApprovals.Count > 0;

    private int? ParsedCompanionPort =>
        int.TryParse(CompanionPort.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 1 and <= 65535 ? port : null;

    /// <summary>The addresses the other computer can reach TPGC at, one per line.</summary>
    public string CompanionAddresses
    {
        get
        {
            var port = ParsedCompanionPort?.ToString(CultureInfo.InvariantCulture) ?? "<port>";
            var addresses = BuiltInPatchGenerator.LocalNetworkAddresses();
            return addresses.Count == 0
                ? "This computer has no network address. Connect it to the network the other computer is on."
                : string.Join(Environment.NewLine, addresses.Select(a => $"http://{a}:{port}"));
        }
    }

    /// <summary>The command that starts the companion on the other computer with TPGC's first address.</summary>
    public string CompanionCommandLine
    {
        get
        {
            var first = CompanionAddresses.Split(Environment.NewLine)[0];
            return first.StartsWith("http://", StringComparison.Ordinal) ? $"--server={first}" : "";
        }
    }

    public string PairedComputersText => _settings.CompanionComputers.Count switch
    {
        0 => "No computers are paired yet.",
        _ => "Paired: " + string.Join(", ", _settings.CompanionComputers.Select(c => c.Computer.Length > 0 ? c.Computer : "unnamed computer")) + ".",
    };

    public bool HasPairedComputers => _settings.CompanionComputers.Count > 0;

    private async Task StartCompanionAsync()
    {
        var port = ParsedCompanionPort ?? throw new PatternGeneratorException("Enter a port from 1 to 65535.");
        var generator = new BuiltInPatchGenerator(new BuiltInPatchGeneratorOptions
        {
            ExecutablePath = "",
            RemotePort = port,
            Fullscreen = Fullscreen,
            PairedTokens = _settings.CompanionComputers.Select(c => c.Token).ToList(),
        });
        generator.ApprovalsChanged += () => Dispatcher.UIThread.Post(SyncCompanionApprovals);
        generator.Paired += paired => Dispatcher.UIThread.Post(() => RememberCompanion(paired));
        _companion = generator;
        _companionStart = new CancellationTokenSource();
        WaitingForCompanion = true;
        StatusText = "Waiting for the Patch Companion…";
        DetailText = $"Start the Patch Companion on the other computer with {CompanionCommandLine}.";
        try
        {
            await _generators.StartAsync(generator, _companionStart.Token);
        }
        catch
        {
            _companion = null;
            throw;
        }
        finally
        {
            WaitingForCompanion = false;
            _companionStart.Dispose();
            _companionStart = null;
            SyncCompanionApprovals();
        }
    }

    [RelayCommand(CanExecute = nameof(WaitingForCompanion))]
    private void CancelCompanion() => _companionStart?.Cancel();

    [RelayCommand]
    private void ApproveCompanion(CompanionApprovalItem item)
    {
        if (CompanionSource()?.Approve(item.Id) != true) ErrorText = "That request has expired. Start the Patch Companion again.";
        SyncCompanionApprovals();
    }

    [RelayCommand]
    private void DenyCompanion(CompanionApprovalItem item)
    {
        CompanionSource()?.Deny(item.Id);
        SyncCompanionApprovals();
    }

    [RelayCommand]
    private void ForgetCompanions()
    {
        _settings.CompanionComputers.Clear();
        SaveSettings();
        OnPropertyChanged(nameof(PairedComputersText));
        OnPropertyChanged(nameof(HasPairedComputers));
        Toasts.Show("TPGC forgot the paired computers. They pair again next time (restart a running companion).");
    }

    /// <summary>The companion generator that is starting or running, if any.</summary>
    private BuiltInPatchGenerator? CompanionSource() =>
        _generators.Current is BuiltInPatchGenerator { IsRemote: true } running ? running : _companion;

    private void RememberCompanion(PairedCompanion paired)
    {
        if (_settings.CompanionComputers.All(c => c.Token != paired.Token))
        {
            // A computer that pairs again has replaced its old token, so the old one is dropped.
            if (paired.Computer.Length > 0)
                _settings.CompanionComputers.RemoveAll(c => string.Equals(c.Computer, paired.Computer, StringComparison.OrdinalIgnoreCase));
            _settings.CompanionComputers.Add(new PairedCompanionSetting
            {
                Token = paired.Token,
                Computer = paired.Computer,
                Platform = paired.Platform,
                PairedUtc = DateTime.UtcNow,
            });
            SaveSettings();
        }
        OnPropertyChanged(nameof(PairedComputersText));
        OnPropertyChanged(nameof(HasPairedComputers));
        Toasts.Show($"{(paired.Computer.Length > 0 ? paired.Computer : "The computer")} is paired.");
    }

    private void SyncCompanionApprovals()
    {
        if (_generators.Current is not BuiltInPatchGenerator { IsRemote: true } && !WaitingForCompanion) _companion = null;
        var waiting = CompanionSource()?.PendingApprovals ?? [];
        if (CompanionApprovals.Select(a => a.Id).SequenceEqual(waiting.Select(a => a.Id))) return;
        CompanionApprovals.Clear();
        foreach (var approval in waiting) CompanionApprovals.Add(ToItem(approval));
        OnPropertyChanged(nameof(HasCompanionApprovals));
    }

    private static CompanionApprovalItem ToItem(CompanionApproval approval)
    {
        var computer = approval.Computer.Length > 0 ? approval.Computer : "A computer";
        var from = approval.Address.Length > 0 ? $" at {approval.Address}" : "";
        return approval.Kind == CompanionApprovalKind.Pairing
            ? new CompanionApprovalItem(approval.Id, $"{computer}{from} asks to pair",
                "Approve if the Patch Companion on that computer shows this code.", approval.Code)
            : new CompanionApprovalItem(approval.Id, $"{computer}{from} is using an earlier pairing",
                "Its Patch Companion was paired with a PGenerator or another copy of TPGC. Approve to let it in with that pairing.", "");
    }
}
