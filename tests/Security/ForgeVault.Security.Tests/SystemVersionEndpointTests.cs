using System.Net;
using System.Net.Http.Json;

namespace ForgeVault.Security.Tests;

// M16 (hardened): GET /api/v1/system/version exposes Postgres banner, migration name, and
// git SHA, so it requires authentication (called only inside AboutModal after login).
public sealed class SystemVersionEndpointTests(LoggingWebApplicationFactory factory) : IClassFixture<LoggingWebApplicationFactory>
{
    [Fact]
    public async Task ReturnsBuildIdentity_RequiresAuthentication()
    {
        var anonymous = factory.CreateClient();
        var unauthResponse = await anonymous.GetAsync("/api/v1/system/version");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthResponse.StatusCode);

        var helper = new ServiceAccountDeleteTests(factory);
        var (client, _) = await helper.CreateAuthenticatedClientAsync();

        var response = await client.GetAsync("/api/v1/system/version");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<VersionDto>();
        Assert.NotNull(body!.PostgresVersion);
        Assert.NotNull(body.LatestMigrationBundled);
        Assert.Equal("https://github.com/darckware/forgevault", body.GithubRepoUrl);
        Assert.True(body.MigrationsBundledCount >= 1);
        Assert.NotEmpty(body.Components);
        Assert.NotEmpty(body.Changelog);
    }

    private sealed record VersionDto(
        string AppVersion, string GitSha, string? GitCommitUrl, string BuildDate,
        string? PostgresVersion, string? LatestMigrationBundled, int MigrationsBundledCount,
        string GithubRepoUrl, string? ReleaseDate, IReadOnlyList<object> Components, IReadOnlyList<object> Changelog);
}
