using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MsAuthz.Api.Authentication;
using MsAuthz.Application.Interfaces;
using MsAuthz.UnitTests.TestDoubles;

namespace MsAuthz.UnitTests.Api;

public class UnreachableOpenFgaTests
{
    [Theory]
    [InlineData("/me/permissions?tenant=jurol&subject=u1")]
    [InlineData("/health/ready")]
    public async Task A_refused_connection_to_openfga_is_a_503(string uri)
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Security:ApiKey", "key");
            builder.UseSetting("Catalog:Path", "unused.json");
            builder.UseSetting("OpenFga:ApiUrl", "http://127.0.0.1:1");
            builder.UseSetting("OpenFga:StoreId", "01ARZ3NDEKTSV4RRFFQ69G5FAV");
            builder.UseSetting("OpenFga:AuthorizationModelId", "01ARZ3NDEKTSV4RRFFQ69G5FAV");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<ICatalogRepository>();
                services.AddSingleton<ICatalogRepository>(new FakeCatalogRepository().WithRole("seller", "Seller"));
            });
        });
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(ApiKeyAuthenticationDefaults.HeaderName, "key");

        (await client.GetAsync(uri)).StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
    }
}
