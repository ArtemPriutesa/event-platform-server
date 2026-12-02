using Microsoft.EntityFrameworkCore;
using Ticketing.Domain.Entities;

namespace Ticketing.Dal.Persistence;

public sealed class TicketingDbContext(DbContextOptions<TicketingDbContext> options) : DbContext(options)
{
    public DbSet<TicketType> TicketTypes => Set<TicketType>();
    public DbSet<Reservation> Reservations => Set<Reservation>();
    public DbSet<ReservationDetails> ReservationDetails => Set<ReservationDetails>();
    public DbSet<ReservationItem> ReservationItems => Set<ReservationItem>();
    public DbSet<Ticket> Tickets => Set<Ticket>();
    public DbSet<ProcessedEvent> ProcessedEvents => Set<ProcessedEvent>();
    public DbSet<EventCatalogCopy> EventCopies => Set<EventCatalogCopy>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(TicketingDbContext).Assembly);

        modelBuilder.Entity<ProcessedEvent>(b =>
        {
            b.ToTable("processed_events");
            b.HasKey(e => e.EventId);
            b.Property(e => e.EventId).HasColumnName("event_id");
            b.Property(e => e.EventType).HasColumnName("event_type").HasMaxLength(200).IsRequired();
            b.Property(e => e.ProcessedAt).HasColumnName("processed_at");
        });

        modelBuilder.Entity<EventCatalogCopy>(b =>
        {
            b.ToTable("event_catalog_copies");
            b.HasKey(e => e.EventPublicId);
            b.Property(e => e.EventPublicId).HasColumnName("event_public_id");
            b.Property(e => e.Title).HasColumnName("title").HasMaxLength(250).IsRequired();
            b.Property(e => e.LastEventAt).HasColumnName("last_event_at");
            b.Property(e => e.CreatedAt).HasColumnName("created_at");
            b.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        });
    }
}
