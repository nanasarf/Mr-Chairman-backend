using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SimulationPlatform.Infrastructure.Persistence.Migrations;

// SQL-only episode tables leave the tracked platform model and Identity schema intact.
[DbContext(typeof(PlatformDbContext))]
[Migration("20261228000100_Chairman")]
public sealed class Chairman : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE chairman_2007 (
            room uuid PRIMARY KEY,
            enabled boolean NOT NULL
        );
        CREATE TABLE chairman_votes (
            room uuid REFERENCES chairman_2007(room) NOT NULL,
            student uuid NOT NULL,
            meeting integer NOT NULL CHECK (meeting BETWEEN 1 AND 3),
            move integer NOT NULL CHECK (move IN (-50,-25,0,25)),
            forecast integer NOT NULL CHECK (forecast BETWEEN 0 AND 2),
            concern integer CHECK (concern BETWEEN 0 AND 2),
            submitted timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
            PRIMARY KEY (room, student, meeting)
        );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE chairman_votes; DROP TABLE chairman_2007;");
}
