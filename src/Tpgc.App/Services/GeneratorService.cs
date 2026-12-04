using System;
using System.Threading;
using System.Threading.Tasks;
using Tpgc.Core.Patterns;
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

    public async Task StartBuiltInAsync(string? display, bool fullscreen, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await StopCoreAsync();
            var exe = AppPaths.PatchGeneratorExecutable
                ?? throw new PatternGeneratorException("The patch generator is missing from this installation.");
            var generator = new BuiltInPatchGenerator(new BuiltInPatchGeneratorOptions
            {
                ExecutablePath = exe,
                Display = display,
                Fullscreen = fullscreen,
            });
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
        await old.DisposeAsync();
    }

    public Task ShowPatchAsync(PatchRequest patch, CancellationToken cancellationToken = default)
    {
        var generator = Current ?? throw new PatternGeneratorException("No pattern generator is running.");
        return generator.ShowPatchAsync(patch, cancellationToken);
    }

    public async ValueTask DisposeAsync() => await StopAsync();
}
