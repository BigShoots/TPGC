using System.Threading;
using System.Threading.Tasks;

namespace Tpgc.App.ViewModels;

// Tone Mapping Shadow Fix (HDR10): measures the 5-30 % greys after the tone map and trims the
// HDR tone curve. Engine pending.
public partial class CalibrationPageViewModel
{
    private Task<(bool Ok, string Message)> RunShadowFixStageAsync(bool demo, CancellationToken ct) =>
        Task.FromResult((false, "not run in this build."));
}
