using System.Threading.Tasks;

namespace Avw.DualWrite.Abstractions;

/// <summary>
/// Abstraction for writing entities in a dual-write manner (legacy SQL + DynamoDB).
/// Implementations should handle idempotency and error compensation.
/// </summary>
/// <typeparam name="TEntity">The entity type being written.</typeparam>
public interface IDualWriteRepository<TEntity> where TEntity : class
{
    /// <summary>
    /// Writes the entity to both systems (when dual-write is enabled).
    /// </summary>
    Task WriteAsync(TEntity entity, IDualWriteContext context);

    /// <summary>
    /// Writes multiple entities atomically where possible.
    /// For orders, this should use TransactWriteItems on the DynamoDB side.
    /// </summary>
    Task WriteManyAsync(IEnumerable<TEntity> entities, IDualWriteContext context);
}
