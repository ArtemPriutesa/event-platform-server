using Ticketing.Dal.Repositories;

namespace Ticketing.Dal.UnitOfWork;

public interface IUnitOfWork : IAsyncDisposable, IDisposable
{
    ITicketTypeRepository TicketTypes { get; }
    IReservationRepository Reservations { get; }
    IEagerReservationRepository EagerReservations { get; }
    IExplicitReservationRepository ExplicitReservations { get; }
    IReservationTicketTypeRepository ReservationTicketTypes { get; }
    ITicketRepository Tickets { get; }
    IProcessedEventsRepository ProcessedEvents { get; }
    IEventCopyRepository EventCopies { get; }
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
    Task BeginTransactionAsync(CancellationToken cancellationToken = default);
    Task CommitAsync(CancellationToken cancellationToken = default);
    Task RollbackAsync(CancellationToken cancellationToken = default);
    Task<TResult> ExecuteInTransactionAsync<TResult>(
        Func<CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken = default);
    Task ExecuteInTransactionAsync(
        Func<CancellationToken, Task> operation,
        CancellationToken cancellationToken = default);
}
