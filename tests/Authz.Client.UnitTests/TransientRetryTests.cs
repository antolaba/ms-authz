using System.Net;
using Authz.Client.Admin;
using Authz.Client.UnitTests.TestDoubles;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace Authz.Client.UnitTests;

public class TransientRetryTests
{
    private static ServiceProvider Build(HttpMessageHandler handler)
    {
        var services = new ServiceCollection();
        services.AddAuthzClient(o => o.BaseUrl = "http://ms-authz.local");
        services.AddAuthzAdminClient(o => o.BaseUrl = "http://ms-authz.local");
        services.ConfigureHttpClientDefaults(b => b.ConfigurePrimaryHttpMessageHandler(() => handler));
        return services.BuildServiceProvider();
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task A_permission_lookup_survives_a_short_outage(HttpStatusCode outage)
    {
        var handler = new SequencedHttpMessageHandler((outage, null), (outage, null), (HttpStatusCode.OK, """["Sales.Read"]"""));
        using var provider = Build(handler);

        var permissions = await provider.GetRequiredService<IAuthzClient>().GetEffectivePermissionsAsync("jurol", "user-1");

        permissions.Should().BeEquivalentTo(["Sales.Read"]);
        handler.RequestedUris.Should().HaveCount(3);
    }

    [Fact]
    public async Task A_lasting_outage_still_fails()
    {
        var handler = new SequencedHttpMessageHandler((HttpStatusCode.ServiceUnavailable, null));
        using var provider = Build(handler);

        var act = () => provider.GetRequiredService<IAuthzClient>().GetEffectivePermissionsAsync("jurol", "user-1");

        await act.Should().ThrowAsync<HttpRequestException>();
        handler.RequestedUris.Should().HaveCount(3);
    }

    [Fact]
    public async Task A_rejected_api_key_is_not_retried()
    {
        var handler = new SequencedHttpMessageHandler((HttpStatusCode.Unauthorized, null));
        using var provider = Build(handler);

        var act = () => provider.GetRequiredService<IAuthzClient>().GetEffectivePermissionsAsync("jurol", "user-1");

        await act.Should().ThrowAsync<HttpRequestException>();
        handler.RequestedUris.Should().ContainSingle();
    }

    [Fact]
    public async Task A_role_replace_is_never_retried()
    {
        var handler = new SequencedHttpMessageHandler((HttpStatusCode.ServiceUnavailable, null));
        using var provider = Build(handler);

        var act = () => provider.GetRequiredService<IAuthzAdminClient>().ReplaceUserRolesAsync("jurol", "user-1", ["seller"]);

        await act.Should().ThrowAsync<HttpRequestException>();
        handler.RequestedUris.Should().ContainSingle();
    }
}
