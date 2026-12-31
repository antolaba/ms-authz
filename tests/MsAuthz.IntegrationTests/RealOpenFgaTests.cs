using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace MsAuthz.IntegrationTests;

/// <summary>
/// The whole service against the OpenFGA at OPENFGA_API_URL. Every run creates its own store, so it
/// never touches existing assignments.
/// </summary>
public class RealOpenFgaTests : IClassFixture<RealOpenFgaTests.ApiFactory>
{
    private readonly HttpClient _client;

    public RealOpenFgaTests(ApiFactory factory)
    {
        _client = factory.CreateClient();
        _client.DefaultRequestHeaders.Add("X-Api-Key", ApiFactory.ApiKey);
    }

    [Fact]
    public async Task Roles_are_replaced_and_resolve_to_their_permissions()
    {
        var user = NewUser();

        await SetRolesAsync(user, "r0", "r1");
        (await GetRolesAsync(user)).Should().BeEquivalentTo("r0", "r1");
        (await GetPermissionsAsync(user)).Should().BeEquivalentTo("P0.Read", "P1.Read");

        await SetRolesAsync(user, "r1", "r2");
        (await GetRolesAsync(user)).Should().BeEquivalentTo("r1", "r2");

        await SetRolesAsync(user);
        (await GetRolesAsync(user)).Should().BeEmpty();
        (await GetPermissionsAsync(user)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_replace_larger_than_one_transaction_is_applied_completely()
    {
        var user = NewUser();
        var first = Enumerable.Range(0, 70).Select(i => $"r{i}").ToArray();
        var second = Enumerable.Range(60, 60).Select(i => $"r{i}").ToArray();

        await SetRolesAsync(user, first);
        await SetRolesAsync(user, second);

        (await GetRolesAsync(user)).Should().BeEquivalentTo(second);
    }

    [Fact]
    public async Task Simultaneous_replaces_of_one_user_never_merge()
    {
        for (var round = 0; round < 10; round++)
        {
            var user = NewUser();

            await Task.WhenAll(Enumerable.Range(0, 6).Select(i => SetRolesAsync(user, $"r{i}")));

            (await GetRolesAsync(user)).Should().ContainSingle();
        }
    }

    [Fact]
    public async Task The_same_subject_in_another_tenant_is_not_affected()
    {
        var user = NewUser();
        await SetRolesAsync(user, "r0");

        (await _client.GetFromJsonAsync<List<string>>($"/me/permissions?tenant=other&subject={user}")).Should().BeEmpty();
    }

    [Fact]
    public async Task Readiness_reports_a_reachable_store()
        => (await _client.GetAsync("/health/ready")).StatusCode.Should().Be(HttpStatusCode.OK);

    private static string NewUser() => Guid.NewGuid().ToString();

    private async Task SetRolesAsync(string user, params string[] roleCodes)
        => (await _client.PutAsJsonAsync($"/users/{user}/roles?tenant=acme", new { roleCodes })).EnsureSuccessStatusCode();

    private async Task<IEnumerable<string>> GetRolesAsync(string user)
        => (await _client.GetFromJsonAsync<List<AssignedRole>>($"/users/{user}/roles?tenant=acme"))!.Select(r => r.Code);

    private async Task<List<string>> GetPermissionsAsync(string user)
        => (await _client.GetFromJsonAsync<List<string>>($"/me/permissions?tenant=acme&subject={user}"))!;

    private sealed record AssignedRole(string Code);

    public sealed class ApiFactory : WebApplicationFactory<Program>
    {
        public const string ApiKey = "integration-api-key";

        private readonly string _catalogPath = Path.Combine(Path.GetTempPath(), $"ms-authz-{Guid.NewGuid()}.json");

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            var openFgaUrl = Environment.GetEnvironmentVariable("OPENFGA_API_URL")
                ?? throw new InvalidOperationException("Set OPENFGA_API_URL to a running OpenFGA to run these tests.");

            var permissions = Enumerable.Range(0, 120).Select(i => new { code = $"P{i}.Read", module = "Test" });
            var roles = Enumerable.Range(0, 120).Select(i => new { code = $"r{i}", name = $"R{i}", permissions = new[] { $"P{i}.Read" } });
            File.WriteAllText(_catalogPath, System.Text.Json.JsonSerializer.Serialize(new { permissions, roles }));

            builder.UseSetting("Security:ApiKey", ApiKey);
            builder.UseSetting("Catalog:Path", _catalogPath);
            builder.UseSetting("OpenFga:ApiUrl", openFgaUrl);
            builder.UseSetting("OpenFga:StoreName", $"integration-{Guid.NewGuid()}");
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            File.Delete(_catalogPath);
        }
    }
}
