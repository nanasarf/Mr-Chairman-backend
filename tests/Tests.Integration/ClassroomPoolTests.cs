using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SimulationPlatform.Identity;
using SimulationPlatform.Infrastructure.Persistence;

namespace Tests.Integration;

public sealed class ClassroomPoolTests
{
    [Theory]
    [InlineData("", 32)]
    [InlineData("Maximum Pool Size=9", 9)]
    [InlineData("MaxPoolSize=100", 100)]
    [InlineData("Minimum Pool Size=40", 40)]
    public void Authentication_and_gameplay_use_the_same_connection_budget(string settings, int expected)
    {
        using var factory = new RealJwtApiFactory("Host=localhost;Database=unused;Username=unused;" + settings);
        using var scope = factory.Services.CreateScope();
        var platform = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        var identity = scope.ServiceProvider.GetRequiredService<IdentityDataContext>();
        var connection = platform.Database.GetConnectionString();
        Assert.Equal(connection, identity.Database.GetConnectionString());
        Assert.Equal(expected, new NpgsqlConnectionStringBuilder(connection).MaxPoolSize);
    }
}
