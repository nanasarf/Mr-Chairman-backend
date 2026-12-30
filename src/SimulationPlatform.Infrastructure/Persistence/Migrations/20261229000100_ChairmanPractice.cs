using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SimulationPlatform.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PlatformDbContext))]
[Migration("20261229000100_ChairmanPractice")]
public sealed class ChairmanPractice : Migration
{
    protected override void Up(MigrationBuilder builder) => builder.Sql("""
        CREATE TABLE chairman_practice (
          room uuid NOT NULL REFERENCES chairman_2007(room) ON DELETE CASCADE,
          student uuid NOT NULL,
          revision integer NOT NULL CHECK (revision > 0),
          work jsonb NOT NULL CHECK (jsonb_typeof(work) = 'object'),
          PRIMARY KEY (room, student)
        );
        """);

    protected override void Down(MigrationBuilder builder) =>
        builder.Sql("DROP TABLE chairman_practice;");
}
