namespace Avw.StranglerFig.Abstractions;

/// <summary>
/// Context passed to routing strategies so they can make intelligent routing decisions.
/// </summary>
public class RouteContext
{
    /// <summary>
    /// Unique identifier for this request/operation (for logging, tracing, and comparison).
    /// </summary>
    public string CorrelationId { get; set; } = Guid.NewGuid().ToString();

    /// <summary>
    /// Logical name of the operation or endpoint being routed (e.g. "CreateOrder", "GetCustomer").
    /// Strategies can use this to apply per-endpoint rules.
    /// </summary>
    public string OperationName { get; set; } = string.Empty;

    /// <summary>
    /// Optional user/tenant identifier for tenant-based or customer-segment routing.
    /// </summary>
    public string? UserId { get; set; }

    /// <summary>
    /// Optional additional properties that strategies can use (e.g. customer segment, region, etc.).
    /// </summary>
    public IDictionary<string, object> Properties { get; set; } = new Dictionary<string, object>();
}
