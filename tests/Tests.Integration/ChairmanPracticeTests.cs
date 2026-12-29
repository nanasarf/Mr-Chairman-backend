using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SimulationPlatform.Api;
using SimulationPlatform.Identity.Authorization;
using SimulationPlatform.Infrastructure.Persistence;

namespace Tests.Integration;

public sealed class ChairmanPracticeTests(ClassroomDatabase database) : IClassFixture<ClassroomDatabase>
{
    [Fact]
    public async Task Practice_is_private_versioned_and_separate_from_official_ballots()
    {
        await using var scope = await database.CreateScope();
        var ids = await scope.BuildStartedSession();
        var room = await scope.Platform.Enrollments.Where(e => e.UserId == ids.Student)
            .Select(e => e.ClassroomId).SingleAsync();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddDbContext<PlatformDbContext>(o => o.UseNpgsql(database.ConnectionString));
        builder.Services.AddAuthorization(o =>
        {
            o.AddPolicy(PlatformPolicies.Student, p => p.RequireRole("Student"));
            o.AddPolicy(PlatformPolicies.Instructor, p => p.RequireRole("Instructor"));
        });
        await using var app = builder.Build();
        Guid actor = ids.Instructor;
        app.Use(async (context, next) =>
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim(ClaimTypes.NameIdentifier,actor.ToString()),
                new Claim(ClaimTypes.Role,actor == ids.Student ? "Student" : "Instructor")
            ], "test"));
            await next();
        });
        app.UseAuthorization();
        app.MapChairman();
        await app.StartAsync();
        using var client = app.GetTestClient();
        var root = $"/api/v1/chairman/2007/{room}/";
        (await client.PutAsJsonAsync(root+"assignment",new { enabled=true })).EnsureSuccessStatusCode();
        actor = ids.Student;
        (await client.PostAsJsonAsync(root+"votes",new { meeting=1, move=-50, forecast=1 })).EnsureSuccessStatusCode();
        object Payload(int pick) => new {
            revision=0, meetings=1, work=new {
                original=new { from=0, stress=false, votes=Array.Empty<object>(), reasons=new Dictionary<int,object>(),
                    pulses=new Dictionary<int,object>{{0,new { answers=new[]{pick,1,1} }}},
                    learningSeed=0, answers=Array.Empty<int>() },
                replays=Array.Empty<object>()
            }
        };
        var uri = root+"practice";
        Assert.Equal(HttpStatusCode.BadRequest,(await client.PutAsJsonAsync(uri,Payload(7))).StatusCode);
        (await client.PutAsJsonAsync(uri,Payload(2))).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync(uri,Payload(2))).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict,(await client.PutAsJsonAsync(uri,Payload(0))).StatusCode);
        var mine = await client.GetFromJsonAsync<JsonElement>(root+"mine");
        Assert.Equal(1,mine.GetProperty("practiceRevision").GetInt32());
        Assert.Equal(1,mine.GetProperty("votes").GetArrayLength());
        actor = ids.OtherInstructor;
        Assert.Equal(HttpStatusCode.NotFound,(await client.GetAsync(root+"results")).StatusCode);
        actor = ids.Instructor;
        var results = await client.GetFromJsonAsync<JsonElement>(root+"results");
        Assert.False(results.TryGetProperty("workbook",out _));
        var stats = results.GetProperty("practice").GetProperty(ids.Student.ToString());
        Assert.Equal(new[]{1,1,1},stats.GetProperty("hits").Deserialize<int[]>());
        Assert.Empty(results.GetProperty("scores").EnumerateObject());
    }
}
