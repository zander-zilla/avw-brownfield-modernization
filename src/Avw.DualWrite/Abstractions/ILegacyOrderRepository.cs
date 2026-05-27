using Avw.DualWrite.Models;
using System.Threading.Tasks;

namespace Avw.DualWrite.Abstractions;

/// <summary>
/// Abstraction over the legacy SQL write path (e.g. EF Core repository).
/// This allows the dual-write layer to remain decoupled from the specific legacy implementation.
/// </summary>
public interface ILegacyOrderRepository
{
    Task SaveOrderAsync(SalesOrder order);
}
