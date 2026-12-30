using System.Text.Json;
using System.Text.Json.Serialization;
using Rules = SimulationPlatform.Simulations.Economics.CreditCrisis.Rules;
using SimulationPlatform.Simulations.Economics;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using SimulationPlatform.Identity.Authorization;
using SimulationPlatform.Infrastructure.Persistence;

namespace SimulationPlatform.Api;

public static class ChairmanEndpoints
{
    public sealed record Assignment(bool Enabled, bool Finished = false, string? Instructions = null, Rules? Rules = null);
    public sealed record Shock(int Meeting, int Bp, Rules Rules, string Kind = "credit");
    public sealed record MacroShock(string Kind, int Bp);
    public sealed record Profile(string DisplayName);
    public sealed record Settings(bool Enabled, bool Finished, string Instructions,
        [property: JsonIgnore] string RulesJson)
    {
        private Dictionary<int,T> Events<T>(string key)
        {
            using var doc = JsonDocument.Parse(RulesJson);
            return doc.RootElement.TryGetProperty(key, out var map)
                ? map.Deserialize<Dictionary<int,T>>() ?? new() : new();
        }
        public Dictionary<int,int> Live => Events<int>("Live");
        public Dictionary<int,MacroShock> MacroShocks => Events<MacroShock>("MacroShocks");
        public Rules Rules => JsonSerializer.Deserialize<Rules>(RulesJson) ?? new();
    }

    private static async Task<Settings?> ReadSettings(PlatformDbContext db, Guid id, CancellationToken ct) =>
        (await db.Database.SqlQuery<Settings>($"""
            SELECT enabled AS "Enabled", finished AS "Finished", instructions AS "Instructions", rules::text AS "RulesJson"
            FROM chairman_2007 WHERE room = {id}
            """).ToListAsync(ct)).SingleOrDefault();

    private static CreditCrisis.Ballot ToBallot(Vote vote) =>
        new(vote.Meeting, vote.Move, vote.Forecast, vote.Concern, vote.Purchases);

    private static Replay<CreditCrisis.Rates> ReplayVotes(IEnumerable<Vote> votes, Rules rules, Dictionary<int,int> live) =>
        rules.Build(live).Play(votes.OrderBy(v => v.Meeting).Select(ToBallot));

    public sealed record Choice(int Meeting, int? Move, int? Forecast, int? Concern, Rules? Rules = null, bool? Purchases = null, int LiveBp = 0, MacroShock? MacroShock = null);
    public sealed record Vote(Guid Student, int Meeting, int Move, int Forecast, int? Concern, bool? Purchases);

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
                   forecast AS "Forecast", concern AS "Concern", purchases AS "Purchases"
            FROM chairman_votes WHERE room = {id}
                AND (CAST({actor} AS uuid) IS NULL OR student = {actor})
            ORDER BY student, meeting
            """).ToListAsync(ct);

    // Read only this student's official votes. The assignment and ballots must
    // come from the same snapshot, including any live credit margin changes.
    public sealed record LearningRow(Guid Room, bool Enabled, bool Finished, string RulesJson,
        int? Meeting, int? Move, int? Forecast, int? Concern, bool? Purchases);
    public sealed record ForecastResult(int Predicted, int Outcome);
    public sealed record LearningRecord(string Scenario, Guid Room, string Classroom, bool Enabled,
        bool Finished, int First, int Last, int? Score, List<ForecastResult> Forecasts);

    private static async Task<IResult> LearningHistory(ClaimsPrincipal user, PlatformDbContext db,
        HttpResponse response, CancellationToken ct)
    {
        response.Headers.CacheControl = "private, no-store";
        var me = Actor(user);
        await using var snapshot = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var rooms = await db.Classrooms.Where(r =>
            db.Enrollments.Any(e => e.ClassroomId == r.Id && e.UserId == me))
            .Select(r => new { r.Id, r.Name }).ToDictionaryAsync(r => r.Id, r => r.Name, ct);
        var history = new List<LearningRecord>();
        if (rooms.Count == 0) return Results.Ok(history);
        var ids = rooms.Keys.ToArray();
        var rows = await db.Database.SqlQuery<LearningRow>($"""
            SELECT a.room AS "Room", a.enabled AS "Enabled", a.finished AS "Finished",
                   a.rules::text AS "RulesJson", v.meeting AS "Meeting", v.move AS "Move",
                   v.forecast AS "Forecast", v.concern AS "Concern", v.purchases AS "Purchases"
            FROM chairman_2007 a LEFT JOIN chairman_votes v ON v.room = a.room AND v.student = {me}
            WHERE a.room = ANY({ids})
            ORDER BY a.room, v.meeting
            """).ToListAsync(ct);
        foreach (var group in rows.GroupBy(row => row.Room))
        {
            var row = group.First();
            var settings = new Settings(row.Enabled, row.Finished, "", row.RulesJson);
            var rules = settings.Rules;
            var scenario = rules.Build(settings.Live);
            var ballots = new List<CreditCrisis.Ballot>();
            var forecasts = new List<ForecastResult>();
            var replay = scenario.Play(ballots);
            // At most 14 meetings. Reuse the grading engine for each prefix
            // so historical starts, purchase support and half-bp quotes agree.
            foreach (var v in group)
            {
                if (v.Meeting is not int n) continue;
                var previous = replay.State.TwiceLoan;
                ballots.Add(new(n, v.Move!.Value, v.Forecast!.Value, v.Concern, v.Purchases));
                replay = scenario.Play(ballots);
                forecasts.Add(new(v.Forecast.Value, Math.Sign(replay.State.TwiceLoan - previous) + 1));
            }
            history.Add(new(scenario.Id, row.Room, rooms[row.Room], row.Enabled, row.Finished,
                rules.First, rules.Last, replay.Score, forecasts));
        }
        return Results.Ok(history);
    }

    // Only inputs are retained. Never accept a client score, name, or rendered feedback.
    public sealed record Priority(int Goal, int? Risk);
    public sealed record Prediction(int[]? Answers);
    public sealed record Attempt(int From, bool Stress, CreditCrisis.Ballot[] Votes,
        Dictionary<int,Priority> Reasons, Dictionary<int,Prediction> Pulses,
        int LearningSeed, int[] Answers, int? Focus);
    public sealed record Workbook(Attempt Original, Attempt[] Replays);
    public sealed record PracticeSave(int Revision, int Meetings, Workbook Work);
    public sealed record PracticeRow(Guid Student, int Revision, string Payload)
    {
        public Workbook Read() => JsonSerializer.Deserialize<Workbook>(Payload)!;
    }

    private static Task<List<PracticeRow>> PracticeRows(PlatformDbContext db, Guid room, Guid? student, CancellationToken ct) =>
        db.Database.SqlQuery<PracticeRow>($"""
            SELECT student AS "Student", revision AS "Revision", work::text AS "Payload"
            FROM chairman_practice WHERE room = {room}
            AND (CAST({student} AS uuid) IS NULL OR student = {student})
            """).ToListAsync(ct);

    private static bool ValidWork(Workbook work, int count, Rules rules, Dictionary<int,int> live)
    {
        if (work is not { Original: { From: 0, Stress: false, Votes.Length: 0, Focus: null },
            Replays.Length: <= 10 }) return false;
        var length = rules.Last - rules.First + 1;
        if (work.Replays.Length > 0 && count != length) return false;
        var model = rules.Build(live);
        for (var i = -1; i < work.Replays.Length; i++)
        {
            var run = i < 0 ? work.Original : work.Replays[i];
            if (run is not { Votes: not null, Answers.Length: <= 4, Reasons: not null, Pulses: not null }
                || run.From < 0 || run.From >= length || run.LearningSeed is < 0 or > 80
                || run.Focus is < 0 or > 4 || run.Answers.Any(x => x is < 0 or > 2)) return false;
            var limit = i < 0 ? count : run.Votes.Length;
            if (limit <= run.From || limit > length || (limit < length &&
                (run.Answers.Length > 0 || i < work.Replays.Length - 1))) return false;
            if (run.Reasons.Any(e => e.Key < run.From || e.Key >= limit || e.Value is null ||
                e.Value.Goal is < 0 or > 3 || e.Value.Risk is < 0 or > 3 || e.Value.Goal == e.Value.Risk)) return false;
            if (run.Pulses.Any(e => e.Key < run.From || e.Key >= limit || e.Value is null ||
                (e.Value.Answers is { } a && (a.Length != 3 || a.Any(x => x is < 0 or > 2))))) return false;
            if (run.Votes.Any(v => v is null)) return false;
            try { model.Play(run.Votes); }
            catch (ArgumentException) { return false; }
        }
        return true;
    }

    private static async Task<IResult> SavePractice(Guid id, PracticeSave request, ClaimsPrincipal user,
        PlatformDbContext db, CancellationToken ct)
    {
        var me = Actor(user);
        if (request.Revision < 0 || request.Meetings is < 1 or > 14) return Results.BadRequest();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await Member(db, id, me, ct)) return Results.NotFound();
        var enabled = await db.Database.SqlQuery<bool>($"SELECT enabled FROM chairman_2007 WHERE room = {id} FOR UPDATE").ToListAsync(ct);
        if (!enabled.SingleOrDefault()) return Results.Forbid();
        var settings = (await ReadSettings(db, id, ct))!;
        if ((await Votes(db, id, me, ct)).Count < request.Meetings) return Results.Conflict();
        if (!ValidWork(request.Work, request.Meetings, settings.Rules, settings.Live)) return Results.BadRequest();
        var json = JsonSerializer.Serialize(request.Work);
        var saved = (await PracticeRows(db, id, me, ct)).SingleOrDefault();
        var current = saved?.Revision ?? 0;
        if (current != request.Revision)
        {
            // A lost acknowledgement may be retried, but stale tabs cannot replace newer work.
            if (current == request.Revision + 1 && saved != null &&
                System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(saved.Payload),
                    System.Text.Json.Nodes.JsonNode.Parse(json))) return Results.Ok(new { revision = current });
            return Results.Conflict();
        }
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO chairman_practice (room, student, revision, work)
            VALUES ({id}, {me}, {current + 1}, CAST({json} AS jsonb))
            ON CONFLICT (room,student) DO UPDATE SET revision=EXCLUDED.revision, work=EXCLUDED.work
            """, ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { revision = current + 1 });
    }

    // Practice diagnostics are kept out of ReplayVotes and official rankings.
    private static object Summary(Workbook work, Vote[] votes, Rules rules)
    {
        var run = work.Original;
        var hits = new int[3];
        int answered = 0;
        bool bought = rules.First > 12;
        for (var n = 0; n < votes.Length; n++)
        {
            var vote = votes[n];
            bool buys = vote.Purchases == true;
            var direction = Math.Sign((buys ? 25 : 0) - (bought ? 25 : 0) - vote.Move);
            bought = buys;
            if (run.Pulses.GetValueOrDefault(n)?.Answers is not { } pick) continue;
            answered++;
            // Odd meetings ask about one quarter. Prices and hiring lag output.
            var lag = n % 2 == 0 ? 0 : direction;
            if (pick[0] == 1 + direction) hits[0]++;
            if (pick[1] == 1 + lag) hits[1]++;
            if (pick[2] == 1 - lag) hits[2]++;
        }
        var checks = run.Answers.Select((answer,i) => answer == run.LearningSeed / (int)Math.Pow(3,i) % 3).ToArray();
        var completed = work.Replays.Where(r => r.Votes.Length == rules.Last - rules.First + 1).ToArray();
        return new { hits, answered, checks, run.Reasons, replays = completed.Length,
            stress = completed.Count(r => r.Stress), guided = completed.Count(r => r.Focus.HasValue) };
    }

    public static void MapChairman(this WebApplication app)
    {
        app.MapGet("/api/v1/chairman/progress", LearningHistory).RequireAuthorization(PlatformPolicies.Student);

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

        var group = app.MapGroup("/api/v1/chairman/" + CreditCrisis.Scenario.Id).RequireAuthorization();
        group.MapPut("/{id:guid}/practice", SavePractice)
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(65536))
            .RequireAuthorization(PlatformPolicies.Student);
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
            await using var snapshot = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
            var settings = await ReadSettings(db, id, ct);
            var rules = settings?.Rules ?? new Rules();
            var live = settings?.Live ?? new Dictionary<int,int>();
            var macroShocks = settings?.MacroShocks ?? new Dictionary<int,MacroShock>();
            var votes = await Votes(db, id, null, ct);
            var ballots = votes.ToLookup(v => v.Student);
            var practice = (await PracticeRows(db, id, null, ct)).Where(p => ballots.Contains(p.Student))
                .ToDictionary(p => p.Student, p => Summary(p.Read(), ballots[p.Student].ToArray(), rules));
            var scores = votes.GroupBy(v => v.Student).Where(g => g.Count() == rules.Last - rules.First + 1)
                .ToDictionary(g => g.Key, g => ReplayVotes(g, rules, live).Score);
            return Results.Ok(new { rules, assigned = settings != null, enabled = settings?.Enabled ?? false,
                finished = settings?.Finished ?? false, instructions = settings?.Instructions ?? "", votes, scores, live, macroShocks, practice });
        }).RequireAuthorization(PlatformPolicies.Instructor);

        group.MapPut("/{id:guid}/assignment", async (Guid id, Assignment assignment, ClaimsPrincipal user, PlatformDbContext db, CancellationToken ct) =>
        {
            if (!await Owns(db, id, Actor(user), ct)) return Results.NotFound();
            if ((assignment.Finished && assignment.Enabled) || assignment.Instructions?.Length > 240)
                return Results.BadRequest();
            var note = assignment.Instructions?.Trim();
            if (assignment.Rules is { } requested && !requested.Valid()) return Results.BadRequest();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            if (!assignment.Finished)
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO chairman_2007 (room, enabled) VALUES ({id}, false)
                    ON CONFLICT (room) DO NOTHING
                    """, ct);
            // Use the same row lock as Submit. Check for ballots after acquiring it.
            await db.Database.SqlQuery<bool>($"SELECT enabled FROM chairman_2007 WHERE room = {id} FOR UPDATE").ToListAsync(ct);
            var current = await ReadSettings(db, id, ct);
            if (current is null || current.Finished) return Results.Conflict();
            var rules = assignment.Rules ?? current.Rules;
            if (rules != current.Rules)
            {
                if (current.Live.Count > 0 || current.MacroShocks.Count > 0) return Results.Conflict();
                var locked = await db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT 1 FROM chairman_votes WHERE room = {id})
                    """).ToListAsync(ct);
                if (locked.Single()) return Results.Conflict();
            }
            var json = JsonSerializer.Serialize(rules);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE chairman_2007 SET enabled = {assignment.Enabled}, finished = {assignment.Finished},
                    instructions = {note ?? current.Instructions}, rules = rules || CAST({json} AS jsonb)
                WHERE room = {id}
                """, ct);
            var saved = await ReadSettings(db, id, ct);
            await tx.CommitAsync(ct);
            return Results.Ok(saved);
        }).RequireAuthorization(PlatformPolicies.Instructor);

        group.MapGet("/{id:guid}/mine", async (Guid id, ClaimsPrincipal user, PlatformDbContext db, CancellationToken ct) =>
        {
            var me = Actor(user);
            if (!await Member(db, id, me, ct)) return Results.NotFound();
            await using var snapshot = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
            var settings = await ReadSettings(db, id, ct);
            var rules = settings?.Rules ?? new Rules();
            var live = settings?.Live ?? new Dictionary<int,int>();
            var macroShocks = settings?.MacroShocks ?? new Dictionary<int,MacroShock>();
            var votes = await Votes(db, id, me, ct);
            var savedWork = (await PracticeRows(db, id, me, ct)).SingleOrDefault();
            return Results.Ok(new { rules, assigned = settings != null, enabled = settings?.Enabled ?? false,
                finished = settings?.Finished ?? false, instructions = settings?.Instructions ?? "",
                macroShocks = macroShocks.Where(e => e.Key <= votes.Count + 1).ToDictionary(e => e.Key, e => e.Value),
                live = live.Where(e => e.Key <= votes.Count + 1).ToDictionary(e => e.Key, e => e.Value),
                practiceRevision = savedWork?.Revision ?? 0, workbook = savedWork?.Read(),
                votes, score = ReplayVotes(votes, rules, live).Score });
        }).RequireAuthorization(PlatformPolicies.Student);

        group.MapPost("/{id:guid}/shocks", async (Guid id, Shock shock, ClaimsPrincipal user, PlatformDbContext db, CancellationToken ct) =>
        {
            if (!await Owns(db, id, Actor(user), ct)) return Results.NotFound();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.SqlQuery<bool>($"SELECT enabled FROM chairman_2007 WHERE room = {id} FOR UPDATE").ToListAsync(ct);
            var current = await ReadSettings(db, id, ct);
            if (current is not { Enabled: true, Finished: false } || current.Rules != shock.Rules)
                return Results.Conflict();
            if (shock.Kind is not ("credit" or "inflation" or "unemployment" or "demand"))
                return Results.BadRequest();
            var live = current.Live;
            var macroShocks = current.MacroShocks;
            var change = new MacroShock(shock.Kind, shock.Bp);
            if (macroShocks.TryGetValue(shock.Meeting, out var prior))
            {
                if (prior != change) return Results.Conflict();
                return Results.Ok(shock);
            }
            if (live.TryGetValue(shock.Meeting, out var saved))
            {
                if (shock.Kind != "credit" || saved != shock.Bp) return Results.Conflict();
                return Results.Ok(shock);
            }
            var latest = await db.Database.SqlQuery<int>($"""
                SELECT COALESCE(MAX(meeting),0)::int FROM chairman_votes WHERE room = {id}
                """).ToListAsync(ct);
            if (!current.Rules.CanShock(shock.Meeting, shock.Bp, latest.Single())) return Results.Conflict();
            if (shock.Kind == "credit") live.Add(shock.Meeting, shock.Bp);
            else macroShocks.Add(shock.Meeting, change);
            var patch = JsonSerializer.Serialize(new { Live = live, MacroShocks = macroShocks });
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE chairman_2007 SET rules = rules || CAST({patch} AS jsonb) WHERE room = {id}
                """, ct);
            await tx.CommitAsync(ct);
            return Results.Ok(shock);
        }).RequireAuthorization(PlatformPolicies.Instructor);

        group.MapPost("/{id:guid}/votes", Submit).RequireAuthorization(PlatformPolicies.Student);
    }

    private static async Task<IResult> Submit(Guid id, Choice choice, ClaimsPrincipal user, PlatformDbContext db, CancellationToken ct)
    {
        if (choice.Move is not int move || choice.Forecast is not int forecast)
            return Results.BadRequest();

        var me = Actor(user);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await Member(db, id, me, ct)) return Results.NotFound();
        // Serialize assignment closure and submissions. A repeated identical request is safe.
        var enabled = await db.Database.SqlQuery<bool>($"SELECT enabled FROM chairman_2007 WHERE room = {id} FOR UPDATE").ToListAsync(ct);
        if (!enabled.SingleOrDefault()) return Results.Forbid();
        var settings = (await ReadSettings(db, id, ct))!;
        var rules = settings.Rules;
        var live = settings.Live;
        if ((choice.Rules ?? new Rules()) != rules) return Results.Conflict();
        var previous = await Votes(db, id, me, ct);
        var entry = new Vote(me, choice.Meeting, move, forecast, choice.Concern, choice.Purchases);
        if (!rules.Accepts(ToBallot(entry))) return Results.BadRequest();
        if (previous.Contains(entry)) return Results.Ok(entry);
        // A student must have seen the event in force when the ballot is saved.
        if (choice.MacroShock != settings.MacroShocks.GetValueOrDefault(choice.Meeting)) return Results.Conflict();
        if (choice.LiveBp != live.GetValueOrDefault(choice.Meeting)) return Results.Conflict();
        if (!rules.CanAppend(ReplayVotes(previous, rules, live), ToBallot(entry)))
            return Results.Conflict();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO chairman_votes (room, student, meeting, move, forecast, concern, purchases)
            VALUES ({id}, {me}, {entry.Meeting}, {entry.Move}, {entry.Forecast}, {entry.Concern}, {entry.Purchases})
            """, ct);
        await tx.CommitAsync(ct);
        return Results.Ok(entry);
    }
}
