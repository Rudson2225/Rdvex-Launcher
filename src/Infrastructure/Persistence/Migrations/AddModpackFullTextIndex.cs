using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RedeNerd.Infrastructure.Persistence.Migrations;

/// <summary>
/// The GIN full-text index ARCHITECTURE.md §10 asks for over
/// <c>modpack_projects(name, description)</c>.
///
/// It lives here, as reviewed DDL, rather than in the model. EF has no API for an
/// expression index — <c>to_tsvector</c> is a function call, not a property — and
/// §11 control 16 forbids raw SQL in <em>application</em> code, which is exactly
/// what a migration is not. This is the one place raw SQL belongs.
///
/// The generated column means the tsvector is maintained by PostgreSQL on every
/// write, so search cannot drift from the text it indexes.
/// </summary>
public partial class AddModpackFullTextIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            CREATE INDEX ix_modpack_projects_search
                ON public.modpack_projects
                USING GIN (to_tsvector('portuguese', coalesce("Name", '') || ' ' || coalesce("Description", '')));
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP INDEX IF EXISTS public.ix_modpack_projects_search;");
    }
}
