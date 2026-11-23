namespace Ticketing.Dal.Repositories;

// Частина 3.4 — Інтерфейс репозиторію локальної копії сутності
public interface IEventCopyRepository
{
    Task UpsertAsync(Guid eventPublicId, string title, DateTimeOffset occurredAt, CancellationToken ct = default);
    Task UpdateSnapshotAsync(Guid eventPublicId, string title, DateTimeOffset occurredAt, CancellationToken ct = default);
    Task DeleteAsync(Guid eventPublicId, CancellationToken ct = default);
}
