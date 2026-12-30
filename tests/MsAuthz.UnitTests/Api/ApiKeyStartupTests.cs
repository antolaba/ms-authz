using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;

namespace MsAuthz.UnitTests.Api;

public class ApiKeyStartupTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void The_process_does_not_start_without_an_api_key(string apiKey)
    {
        using var factory = new MsAuthzApiFactory();
        using var misconfigured = factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, config) =>
                config.AddInMemoryCollection(new Dictionary<string, string?> { ["Security:ApiKey"] = apiKey })));

        var act = () => misconfigured.CreateClient();

        act.Should().Throw<InvalidOperationException>().WithMessage("*Security:ApiKey*");
    }
}
