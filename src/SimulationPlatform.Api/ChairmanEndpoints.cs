using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using SimulationPlatform.Identity.Authorization;
using SimulationPlatform.Infrastructure.Persistence;

namespace SimulationPlatform.Api;

public static class ChairmanEndpoints
{
    public sealed record Assignment(bool Enabled, bool Finished = false, string? Instructions = null);
    public sealed record Profile(string DisplayName);
    public sealed record Settings(bool Enabled, bool Finished, string Instructions);

    private static async Task<Settings?> ReadSettings(PlatformDbContext db, Guid id, CancellationToken ct) =>
        (await db.Database.SqlQuery<Settings>($"""
            SELECT enabled AS "Enabled", finished AS "Finished", instructions AS "Instructions"
            FROM chairman_2007 WHERE room = {id}
            """).ToListAsync(ct)).SingleOrDefault();

    // Twice the quote in basis points avoids rounding half of a quarter-point move.
    private static int Score(IEnumerable<Vote> votes)
    {
        var target = 525;
        var last = 1450;
        var correct = 0;
        foreach (var vote in votes.OrderBy(v => v.Meeting))
        {
            var next = target + vote.Move;
            var quote = target + next + (vote.Meeting == 3 ? 500 : 450);
            if (Math.Sign(quote - last) + 1 == vote.Forecast) correct++;
            target = next;
            last = quote;
        }
        return correct;
    }
    public sealed record Choice(int Meeting, int? Move, int? Forecast, int? Concern);
    public sealed record Vote(Guid Student, int Meeting, int Move, int Forecast, int? Concern);

    private static Guid Actor(ClaimsPrincipal user) =>
        Guid.Parse((user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub"))!);

    private static Task<bool> Owns(PlatformDbContext db, Guid id, Guid actor, CancellationToken ct) =>
        db.Classrooms.AnyAsync(r => r.Id == id &&
            db.Courses.Any(c => c.Id == r.CourseId && c.OwnerUserId == actor), ct);

    private static Task<bool> Member(PlatformDbContext db, Guid id, Guid actor, CancellationToken ct) =>
        db.Classrooms.AnyAsync(r => r.Id == id &&
            db.Enrollments.Any(e => e.ClassroomId == r.Id && e.UserId == actor), ct);

    private static Task<List<Vote>> Votes(PlatformDbContext db, Guid id, Guid? actor, CancellationToken ct) =>
        db.Database.SqlQuery<Vote>($"""
            SELECT student AS "Student", meeting AS "Meeting", move AS "Move",
                   forecast AS "Forecast", concern AS "Concern"
            FROM chairman_votes WHERE room = {id}
                AND (CAST({actor} AS uuid) IS NULL OR student = {actor})
            ORDER BY student, meeting
            """).ToListAsync(ct);

    public static void MapChairman(this WebApplication app)
    {
        app.MapGet("/api/v1/chairman/profile", async (ClaimsPrincipal user, PlatformDbContext db, CancellationToken ct) =>
        {
            var me = Actor(user);
            var names = await db.Database.SqlQuery<string>($"SELECT display_name FROM chairman_names WHERE student = {me}").ToListAsync(ct);
            return Results.Ok(new Profile(names.SingleOrDefault() ?? ""));
        }).RequireAuthorization(PlatformPolicies.Student);

        app.MapPut("/api/v1/chairman/profile", async (Profile profile, ClaimsPrincipal user, PlatformDbContext db, CancellationToken ct) =>
        {
            var name = profile.DisplayName?.Trim();
            if (string.IsNullOrWhiteSpace(name) || name.Length > 80 || name.Contains('@') || name.Any(char.IsControl))
                return Results.BadRequest();
            var me = Actor(user);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO chairman_names (student, display_name) VALUES ({me}, {name})
                ON CONFLICT (student) DO UPDATE SET display_name = EXCLUDED.display_name
                """, ct);
            return Results.Ok(new Profile(name));
        }).RequireAuthorization(PlatformPolicies.Student);

        var group = app.MapGroup("/api/v1/chairman/2007").RequireAuthorization();
        group.MapGet("/teaching", async (ClaimsPrincipal user, PlatformDbContext db, CancellationToken ct) =>
        {
            var me = Actor(user);
            return await db.Classrooms.Where(r => db.Courses.Any(c => c.Id == r.CourseId && c.OwnerUserId == me))
                .OrderBy(r => r.Name).Select(r => new { r.Id, r.Name }).ToListAsync(ct);
        }).RequireAuthorization(PlatformPolicies.Instructor);

        group.MapGet("/learning", async (ClaimsPrincipal user, PlatformDbContext db, CancellationToken ct) =>
        {
            var me = Actor(user);
            return await db.Classrooms.Where(r => db.Enrollments.Any(e => e.ClassroomId == r.Id && e.UserId == me))
                .OrderBy(r => r.Name).Select(r => new { r.Id, r.Name }).ToListAsync(ct);
        }).RequireAuthorization(PlatformPolicies.Student);

        group.MapGet("/{id:guid}/results", async (Guid id, ClaimsPrincipal user, PlatformDbContext db, CancellationToken ct) =>
        {
            if (!await Owns(db, id, Actor(user), ct)) return Results.NotFound();
            var settings = await ReadSettings(db, id, ct);
            var votes = await Votes(db, id, null, ct);
            var scores = votes.GroupBy(v => v.Student).Where(g => g.Count() == 3)
                .ToDictionary(g => g.Key, g => Score(g));
            return Results.Ok(new { assigned = settings != null, enabled = settings?.Enabled ?? false,
                finished = settings?.Finished ?? false, instructions = settings?.Instructions ?? "", votes, scores });
        }).RequireAuthorization(PlatformPolicies.Instructor);

        group.MapPut("/{id:guid}/assignment", async (Guid id, Assignment assignment, ClaimsPrincipal user, PlatformDbContext db, CancellationToken ct) =>
        {
            if (!await Owns(db, id, Actor(user), ct)) return Results.NotFound();
            if ((assignment.Finished && assignment.Enabled) || assignment.Instructions?.Length > 240)
                return Results.BadRequest();
            var note = assignment.Instructions?.Trim();
            int changed;
            if (assignment.Finished)
            {
                changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE chairman_2007 SET enabled = false, finished = true
                    WHERE room = {id} AND NOT finished
                    """, ct);
            }
            else
            {
                changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO chairman_2007 (room, enabled, instructions)
                    VALUES ({id}, {assignment.Enabled}, COALESCE(CAST({note} AS text), ''))
                    ON CONFLICT (room) DO UPDATE SET enabled = EXCLUDED.enabled,
                        instructions = COALESCE(CAST({note} AS text), chairman_2007.instructions)
                    WHERE NOT chairman_2007.finished
                    """, ct);
            }
            if (changed == 0) return Results.Conflict();
            return Results.Ok(await ReadSettings(db, id, ct));
        }).RequireAuthorization(PlatformPolicies.Instructor);

        group.MapGet("/{id:guid}/mine", async (Guid id, ClaimsPrincipal user, PlatformDbContext db, CancellationToken ct) =>
        {
            var me = Actor(user);
            if (!await Member(db, id, me, ct)) return Results.NotFound();
            var settings = await ReadSettings(db, id, ct);
            var votes = await Votes(db, id, me, ct);
            return Results.Ok(new { assigned = settings != null, enabled = settings?.Enabled ?? false,
                finished = settings?.Finished ?? false, instructions = settings?.Instructions ?? "",
                votes, score = votes.Count == 3 ? (int?)Score(votes) : null });
        }).RequireAuthorization(PlatformPolicies.Student);

        group.MapPost("/{id:guid}/votes", Submit).RequireAuthorization(PlatformPolicies.Student);
    }

    private static async Task<IResult> Submit(Guid id, Choice choice, ClaimsPrincipal user, PlatformDbContext db, CancellationToken ct)
    {
        if (choice.Meeting is < 1 or > 3 || choice.Move is not (-50 or -25 or 0 or 25) ||
            choice.Forecast is not (0 or 1 or 2) ||
            (choice.Meeting == 1 ? choice.Concern != null : choice.Concern is not (0 or 1 or 2)))
            return Results.BadRequest();

        var me = Actor(user);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await Member(db, id, me, ct)) return Results.NotFound();
        // Serialize assignment closure and submissions. A repeated identical request is safe.
        var enabled = await db.Database.SqlQuery<bool>($"SELECT enabled FROM chairman_2007 WHERE room = {id} FOR UPDATE").ToListAsync(ct);
        if (!enabled.SingleOrDefault()) return Results.Forbid();
        var previous = await Votes(db, id, me, ct);
        var entry = new Vote(me, choice.Meeting, choice.Move.Value, choice.Forecast.Value, choice.Concern);
        if (previous.Contains(entry)) return Results.Ok(entry);
        if (choice.Meeting != previous.Count + 1 || (choice.Meeting == 3 && previous[1].Concern != choice.Concern))
            return Results.Conflict();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO chairman_votes (room, student, meeting, move, forecast, concern)
            VALUES ({id}, {me}, {entry.Meeting}, {entry.Move}, {entry.Forecast}, {entry.Concern})
            """, ct);
        await tx.CommitAsync(ct);
        return Results.Ok(entry);
    }
}
