using Microsoft.EntityFrameworkCore.Migrations;

namespace Quaestura.Database.Migrations;

public partial class PicturePrintWidths : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Preserve the one-based image references, including repeated paths.
        migrationBuilder.Sql("""
            UPDATE question q SET picture_paths = (
                SELECT jsonb_agg(jsonb_build_object('path', item, 'printWidthMm', 80) ORDER BY pos)::text
                FROM jsonb_array_elements(q.picture_paths::jsonb) WITH ORDINALITY AS p(item, pos)
            )
            WHERE NULLIF(btrim(picture_paths), '') IS NOT NULL
              AND jsonb_typeof(NULLIF(btrim(picture_paths), '')::jsonb -> 0) = 'string'
            """);
        migrationBuilder.DropColumn("width", "question");
        migrationBuilder.DropColumn("height", "question");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            UPDATE question q SET picture_paths = (
                SELECT jsonb_agg(item -> 'path' ORDER BY pos)::text
                FROM jsonb_array_elements(q.picture_paths::jsonb) WITH ORDINALITY AS p(item, pos)
            )
            WHERE jsonb_typeof(NULLIF(btrim(picture_paths), '')::jsonb -> 0) = 'object';
            ALTER TABLE question ADD COLUMN width integer NOT NULL DEFAULT 0,
                                 ADD COLUMN height integer NOT NULL DEFAULT 0;
            ALTER TABLE question ALTER COLUMN width DROP DEFAULT, ALTER COLUMN height DROP DEFAULT;
            """);
    }
}
