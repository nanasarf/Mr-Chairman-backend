using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SimulationPlatform.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PlatformDbContext))]
[Migration("20261228000300_AssignmentRules")]
public sealed class AssignmentRules : Migration
{
    protected override void Up(MigrationBuilder builder) => builder.Sql("""
        ALTER TABLE chairman_2007 ADD COLUMN rules jsonb NOT NULL DEFAULT '{}'::jsonb;
        """);

    protected override void Down(MigrationBuilder builder) => builder.Sql("""
        ALTER TABLE chairman_2007 DROP COLUMN rules;
        """);
}
