namespace Ticketing.Dal.Repositories;

// Частина 3.3 — Інтерфейс репозиторію оброблених подій
public interface IProcessedEventsRepository
{
    Task<bool> TryAddAsync(Guid eventId, string eventType, CancellationToken ct = default);
    Task<bool> HasBeenProcessedAsync(Guid eventId, CancellationToken ct = default);
}
