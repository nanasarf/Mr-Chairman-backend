using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SimulationPlatform.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PlatformDbContext))]
[Migration("20261228000400_CrisisTimeline")]
public sealed class CrisisTimeline : Migration
{
    protected override void Up(MigrationBuilder builder) => builder.Sql("""
        ALTER TABLE chairman_votes
          DROP CONSTRAINT chairman_votes_meeting_check,
          DROP CONSTRAINT chairman_votes_move_check,
          ADD COLUMN purchases boolean,
          ADD CONSTRAINT chairman_votes_meeting_check CHECK (meeting BETWEEN 1 AND 14),
          ADD CONSTRAINT chairman_votes_move_check CHECK (move IN (-75,-50,-25,0,25));
        """);

    protected override void Down(MigrationBuilder builder) => builder.Sql("""
        DO $$ BEGIN
          IF EXISTS (SELECT FROM chairman_2007 WHERE (rules->>'Last')::int > 3 OR (rules->>'Policy')::int = 31)
            OR EXISTS (SELECT FROM chairman_votes WHERE purchases IS NOT NULL)
          THEN RAISE EXCEPTION 'Extended crisis assignments require CrisisTimeline'; END IF;
        END $$;
        ALTER TABLE chairman_votes
          DROP CONSTRAINT chairman_votes_meeting_check,
          DROP CONSTRAINT chairman_votes_move_check,
          DROP COLUMN purchases,
          ADD CONSTRAINT chairman_votes_meeting_check CHECK (meeting BETWEEN 1 AND 3),
          ADD CONSTRAINT chairman_votes_move_check CHECK (move IN (-50,-25,0,25));
        """);
}
