using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SimulationPlatform.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PlatformDbContext))]
[Migration("20261228000200_AssignmentReview")]
public sealed class AssignmentReview : Migration
{
    protected override void Up(MigrationBuilder builder) => builder.Sql("""
        ALTER TABLE chairman_2007 ADD COLUMN finished boolean NOT NULL DEFAULT false,
            ADD COLUMN instructions varchar(240) NOT NULL DEFAULT '',
            ADD CONSTRAINT chairman_closed CHECK (NOT (enabled AND finished));
        CREATE TABLE chairman_names (student uuid PRIMARY KEY, display_name varchar(80) NOT NULL);
        """);

    protected override void Down(MigrationBuilder builder) => builder.Sql("""
        DROP TABLE chairman_names;
        ALTER TABLE chairman_2007 DROP CONSTRAINT chairman_closed, DROP COLUMN finished, DROP COLUMN instructions;
        """);
}
