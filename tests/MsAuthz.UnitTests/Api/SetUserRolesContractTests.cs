using System.Net;
using System.Net.Http.Json;
using System.Text;
using FluentAssertions;
using MsAuthz.Api.Authentication;

namespace MsAuthz.UnitTests.Api;

public class SetUserRolesContractTests(MsAuthzApiFactory factory) : IClassFixture<MsAuthzApiFactory>
{
    [Theory]
    [InlineData("{}")]
    [InlineData("""{"roles":["seller"]}""")]
    [InlineData("""{"roleCodes":null}""")]
    public async Task A_body_without_role_codes_is_rejected_and_keeps_the_current_roles(string body)
    {
        var client = CreateClient();
        await client.PutAsJsonAsync("/users/kept/roles?tenant=jurol", new { roleCodes = new[] { "seller" } });

        var response = await PutAsync(client, "/users/kept/roles?tenant=jurol", body);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.GetStringAsync("/users/kept/roles?tenant=jurol")).Should().Contain("seller");
    }

    [Fact]
    public async Task An_explicit_empty_list_still_removes_every_role()
    {
        var client = CreateClient();
        await client.PutAsJsonAsync("/users/cleared/roles?tenant=jurol", new { roleCodes = new[] { "seller" } });

        var response = await PutAsync(client, "/users/cleared/roles?tenant=jurol", """{"roleCodes":[]}""");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetStringAsync("/users/cleared/roles?tenant=jurol")).Should().Be("[]");
    }

    private HttpClient CreateClient()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(ApiKeyAuthenticationDefaults.HeaderName, MsAuthzApiFactory.ApiKey);
        return client;
    }

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, string uri, string body)
        => client.PutAsync(uri, new StringContent(body, Encoding.UTF8, "application/json"));
}
