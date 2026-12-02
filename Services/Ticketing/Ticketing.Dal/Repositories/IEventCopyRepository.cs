namespace Ticketing.Dal.Repositories;

// Частина 3.4 — Інтерфейс репозиторію локальної копії сутності
public interface IEventCopyRepository
{
    Task<bool> UpsertAsync(Guid eventPublicId, string title, DateTimeOffset occurredAt, CancellationToken ct = default);
    Task<IReadOnlyList<long>> UpdateSnapshotAsync(Guid eventPublicId, string title, DateTimeOffset occurredAt, CancellationToken ct = default);
    Task DeleteAsync(Guid eventPublicId, CancellationToken ct = default);
}
