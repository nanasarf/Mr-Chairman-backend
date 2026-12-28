using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using SimulationPlatform.Identity.Authorization;
using SimulationPlatform.Infrastructure.Persistence;

namespace SimulationPlatform.Api;

public static class ChairmanEndpoints
{
    public sealed record Assignment(bool Enabled);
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
            var enabled = await db.Database.SqlQuery<bool>($"SELECT enabled FROM chairman_2007 WHERE room = {id}").ToListAsync(ct);
            return Results.Ok(new { enabled = enabled.SingleOrDefault(), votes = await Votes(db, id, null, ct) });
        }).RequireAuthorization(PlatformPolicies.Instructor);

        group.MapPut("/{id:guid}/assignment", async (Guid id, Assignment assignment, ClaimsPrincipal user, PlatformDbContext db, CancellationToken ct) =>
        {
            if (!await Owns(db, id, Actor(user), ct)) return Results.NotFound();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO chairman_2007 (room, enabled) VALUES ({id}, {assignment.Enabled})
                ON CONFLICT (room) DO UPDATE SET enabled = EXCLUDED.enabled
                """, ct);
            return Results.Ok(assignment);
        }).RequireAuthorization(PlatformPolicies.Instructor);

        group.MapGet("/{id:guid}/mine", async (Guid id, ClaimsPrincipal user, PlatformDbContext db, CancellationToken ct) =>
        {
            var me = Actor(user);
            if (!await Member(db, id, me, ct)) return Results.NotFound();
            var enabled = await db.Database.SqlQuery<bool>($"SELECT enabled FROM chairman_2007 WHERE room = {id}").ToListAsync(ct);
            if (!enabled.SingleOrDefault()) return Results.Ok(new { enabled = false, votes = Array.Empty<Vote>() });
            return Results.Ok(new { enabled = true, votes = await Votes(db, id, me, ct) });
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
