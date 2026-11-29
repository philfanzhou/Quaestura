using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Quaestura.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddKnowledgeChanges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "knowledge_change",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    knowledge_id = table.Column<Guid>(type: "uuid", nullable: false),
                    original_name = table.Column<string>(type: "text", nullable: false),
                    original_description = table.Column<string>(type: "text", nullable: true),
                    proposed_name = table.Column<string>(type: "text", nullable: false),
                    proposed_description = table.Column<string>(type: "text", nullable: true),
                    base_updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    submitted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    submitted_by = table.Column<string>(type: "text", nullable: false),
                    owner_key = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    reviewed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reviewed_by = table.Column<string>(type: "text", nullable: true),
                    review_note = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_knowledge_change", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_knowledge_change_status_submitted_at_id",
                table: "knowledge_change",
                columns: new[] { "status", "submitted_at", "id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "knowledge_change");
        }
    }
}
