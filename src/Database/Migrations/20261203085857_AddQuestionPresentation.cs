using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Quaestura.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddQuestionPresentation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "content_format",
                table: "question_content",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string[]>(
                name: "options",
                table: "question_content",
                type: "text[]",
                nullable: true);

            migrationBuilder.AddColumn<string[]>(
                name: "sources",
                table: "question_content",
                type: "text[]",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "content_format",
                table: "question_content");

            migrationBuilder.DropColumn(
                name: "options",
                table: "question_content");

            migrationBuilder.DropColumn(
                name: "sources",
                table: "question_content");
        }
    }
}
