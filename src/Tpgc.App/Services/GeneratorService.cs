using System;
using System.Threading;
using System.Threading.Tasks;
using Tpgc.Core.Patterns;
using Tpgc.Generators.MadTpg;
using Tpgc.Generators.PGenerator;
using Tpgc.PatchGenerator;

namespace Tpgc.App.Services;

/// <summary>
/// Owns the pattern generator the user selected. Everything in the application
/// that needs a patch on screen asks this service.
/// </summary>
public sealed class GeneratorService : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public IPatternGenerator? Current { get; private set; }

    public event Action? Changed;

    /// <summary>Starts the packaged patch generator on a display of this computer.</summary>
    public Task StartBuiltInAsync(string? display, bool fullscreen, CancellationToken cancellationToken = default)
    {
        var exe = AppPaths.PatchGeneratorExecutable
            ?? throw new PatternGeneratorException("The patch generator is missing from this installation.");
        return StartAsync(new BuiltInPatchGenerator(new BuiltInPatchGeneratorOptions
        {
            ExecutablePath = exe,
            Display = display,
            Fullscreen = fullscreen,
        }), cancellationToken);
    }

    /// <summary>Connects to a PGenerator on the network.</summary>
    public Task StartPGeneratorAsync(string host, CancellationToken cancellationToken = default) =>
        StartAsync(new PGeneratorRemoteGenerator(new PGeneratorRemoteOptions { Host = host }), cancellationToken);

    /// <summary>Connects to madTPG on the named computer.</summary>
    public Task StartMadTpgAsync(string host, CancellationToken cancellationToken = default) =>
        StartAsync(new MadTpgGenerator(new MadTpgOptions { Host = host }), cancellationToken);

    /// <summary>Replaces the current generator with the given one once it has connected.</summary>
    public async Task StartAsync(IPatternGenerator generator, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await StopCoreAsync();
            try
            {
                await generator.ConnectAsync(cancellationToken);
            }
            catch
            {
                await generator.DisposeAsync();
                throw;
            }
            Current = generator;
        }
        finally
        {
            _gate.Release();
            Changed?.Invoke();
        }
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await StopCoreAsync();
        }
        finally
        {
            _gate.Release();
            Changed?.Invoke();
        }
    }

    private async Task StopCoreAsync()
    {
        if (Current is null) return;
        var old = Current;
        Current = null;
        try
        {
            await old.DisconnectAsync();
        }
        catch (Exception)
        {
            // The generator is going away; a failed goodbye changes nothing.
        }
        await old.DisposeAsync();
    }

    public Task ShowPatchAsync(PatchRequest patch, CancellationToken cancellationToken = default)
    {
        var generator = Current ?? throw new PatternGeneratorException("No pattern generator is running.");
        return generator.ShowPatchAsync(patch, cancellationToken);
    }

    public Task ClearAsync(CancellationToken cancellationToken = default) =>
        Current?.ClearAsync(cancellationToken) ?? Task.CompletedTask;

    public async ValueTask DisposeAsync() => await StopAsync();
}
