using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ticketing.Dal.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RenameSyncColumnsToSnakeCase : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "ProcessedAt",
                table: "processed_events",
                newName: "processed_at");

            migrationBuilder.RenameColumn(
                name: "EventType",
                table: "processed_events",
                newName: "event_type");

            migrationBuilder.RenameColumn(
                name: "EventId",
                table: "processed_events",
                newName: "event_id");

            migrationBuilder.RenameColumn(
                name: "Title",
                table: "event_catalog_copies",
                newName: "title");

            migrationBuilder.RenameColumn(
                name: "UpdatedAt",
                table: "event_catalog_copies",
                newName: "updated_at");

            migrationBuilder.RenameColumn(
                name: "LastEventAt",
                table: "event_catalog_copies",
                newName: "last_event_at");

            migrationBuilder.RenameColumn(
                name: "CreatedAt",
                table: "event_catalog_copies",
                newName: "created_at");

            migrationBuilder.RenameColumn(
                name: "EventPublicId",
                table: "event_catalog_copies",
                newName: "event_public_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "processed_at",
                table: "processed_events",
                newName: "ProcessedAt");

            migrationBuilder.RenameColumn(
                name: "event_type",
                table: "processed_events",
                newName: "EventType");

            migrationBuilder.RenameColumn(
                name: "event_id",
                table: "processed_events",
                newName: "EventId");

            migrationBuilder.RenameColumn(
                name: "title",
                table: "event_catalog_copies",
                newName: "Title");

            migrationBuilder.RenameColumn(
                name: "updated_at",
                table: "event_catalog_copies",
                newName: "UpdatedAt");

            migrationBuilder.RenameColumn(
                name: "last_event_at",
                table: "event_catalog_copies",
                newName: "LastEventAt");

            migrationBuilder.RenameColumn(
                name: "created_at",
                table: "event_catalog_copies",
                newName: "CreatedAt");

            migrationBuilder.RenameColumn(
                name: "event_public_id",
                table: "event_catalog_copies",
                newName: "EventPublicId");
        }
    }
}
