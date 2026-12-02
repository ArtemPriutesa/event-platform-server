using Ticketing.Domain.Entities;

namespace Ticketing.Dal.Repositories;

public interface IReservationRepository : IGenericRepository<Reservation>
{
    Task<bool> ExistsAsync(long id, CancellationToken cancellationToken = default);
    Task<Reservation?> GetForUpdateAsync(long id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<long>> GetExpiredHeldIdsAsync(DateTimeOffset utcNow, int batchSize, CancellationToken cancellationToken = default);
}
