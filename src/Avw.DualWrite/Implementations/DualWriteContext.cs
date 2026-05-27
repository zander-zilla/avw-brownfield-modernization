using Avw.DualWrite.Abstractions;

namespace Avw.DualWrite.Implementations;

/// <summary>
/// Default implementation of IDualWriteContext.
/// </summary>
public class DualWriteContext : IDualWriteContext
{
    public string CorrelationId { get; }

    public bool IsDualWriteEnabled { get; }

    public DualWriteContext(string correlationId, bool isDualWriteEnabled = true)
    {
        CorrelationId = correlationId ?? Guid.NewGuid().ToString();
        IsDualWriteEnabled = isDualWriteEnabled;
    }
}
