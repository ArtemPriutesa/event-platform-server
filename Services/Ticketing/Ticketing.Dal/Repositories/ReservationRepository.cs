using Microsoft.EntityFrameworkCore;
using Ticketing.Dal.Persistence;
using Ticketing.Domain.Entities;

namespace Ticketing.Dal.Repositories;

public sealed class ReservationRepository(TicketingDbContext context) : GenericRepository<Reservation>(context), IReservationRepository
{
    public Task<bool> ExistsAsync(long id, CancellationToken cancellationToken = default)
        => Set.AnyAsync(reservation => reservation.Id == id, cancellationToken);

    public async Task<Reservation?> GetForUpdateAsync(long id, CancellationToken cancellationToken = default)
    {
        if (Context.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Reservation must be locked inside a unit-of-work transaction.");
        }

        var reservation = await Set
            .FromSqlInterpolated(
                $"SELECT * FROM reservations WHERE id = {id} AND is_deleted = FALSE FOR UPDATE")
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(cancellationToken);

        if (reservation is null)
        {
            return null;
        }

        await Context.Entry(reservation).Reference(r => r.Details).LoadAsync(cancellationToken);
        await Context.Entry(reservation)
            .Collection(r => r.Items)
            .Query()
            .Include(i => i.Tickets)
            .LoadAsync(cancellationToken);

        return reservation;
    }

    public async Task<IReadOnlyList<long>> GetExpiredHeldIdsAsync(
        DateTimeOffset utcNow,
        int batchSize,
        CancellationToken cancellationToken = default)
        => await Set
            .AsNoTracking()
            .Where(r => r.Status == ReservationStatus.Held && r.ExpiresAt <= utcNow)
            .OrderBy(r => r.ExpiresAt)
            .ThenBy(r => r.Id)
            .Select(r => r.Id)
            .Take(batchSize)
            .ToListAsync(cancellationToken);
}
