using Microsoft.EntityFrameworkCore.Migrations;

namespace Quaestura.Database.Migrations;

public partial class AddAnswerSpace : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>("answer_space_mm", "question", type: "numeric", nullable: true);
        migrationBuilder.Sql("""
            UPDATE question SET answer_space_mm = CASE
              WHEN type IN (1,2,3) THEN 5 WHEN type = 4 THEN 10
              WHEN type = 6 THEN 40 ELSE 80 END
            WHERE answer_space_mm IS NULL
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn("answer_space_mm", "question");
}
