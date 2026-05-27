using System.Threading.Tasks;

namespace Avw.StranglerFig.Shadow;

public interface IShadowResultComparer
{
    Task<ShadowExecutionResult> CompareAsync(
        ShadowExecutionResult result,
        object? legacyResult,
        object? newResult);
}
