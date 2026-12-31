using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MsAuthz.Api.Authentication;
using MsAuthz.Application.Common.Exceptions;
using MsAuthz.Application.Interfaces;
using MsAuthz.UnitTests.TestDoubles;

namespace MsAuthz.UnitTests.Api;

public class ErrorMappingTests
{
    private static async Task<HttpResponseMessage> PutRolesAsync(Exception? failure, string tenant = "jurol", string user = "u1")
    {
        using var factory = new FailingApiFactory(new FakeOpenFgaGateway { NextApplyFailure = failure });
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(ApiKeyAuthenticationDefaults.HeaderName, MsAuthzApiFactory.ApiKey);
        return await client.PutAsJsonAsync($"/users/{user}/roles?tenant={tenant}", new { roleCodes = new[] { "seller" } });
    }

    [Fact]
    public async Task An_unavailable_store_is_a_503()
        => (await PutRolesAsync(new AssignmentStoreUnavailableException(new HttpRequestException("openfga:8080 refused"))))
            .StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);

    [Fact]
    public async Task An_internal_argument_error_is_a_500_and_its_message_stays_in_the_log()
    {
        var response = await PutRolesAsync(new ArgumentException("internal detail"));

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        (await response.Content.ReadAsStringAsync()).Should().NotContain("internal detail");
    }

    [Fact]
    public async Task An_identifier_too_long_for_openfga_is_a_400()
        => (await PutRolesAsync(null, user: new string('a', 600))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

    [Theory]
    [InlineData(false, HttpStatusCode.OK)]
    [InlineData(true, HttpStatusCode.ServiceUnavailable)]
    public async Task Readiness_follows_the_store_while_liveness_does_not(bool storeIsDown, HttpStatusCode expected)
    {
        var gateway = new FakeOpenFgaGateway
        {
            ReadyFailure = storeIsDown ? new AssignmentStoreUnavailableException(new HttpRequestException()) : null,
        };
        using var factory = new FailingApiFactory(gateway);
        var client = factory.CreateClient();

        (await client.GetAsync("/health/ready")).StatusCode.Should().Be(expected);
        (await client.GetAsync("/health")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private sealed class FailingApiFactory(FakeOpenFgaGateway gateway) : MsAuthzApiFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IOpenFgaGateway>();
                services.AddSingleton<IOpenFgaGateway>(gateway);
            });
        }
    }
}
