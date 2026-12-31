using Authz.Client.UnitTests.TestDoubles;
using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Authz.Client.UnitTests;

public class AuthzClientConcurrencyTests
{
    private readonly GatedHttpMessageHandler _handler = new();
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());

    private AuthzClient NewClient() => new(
        new HttpClient(_handler, disposeHandler: false) { BaseAddress = new Uri("http://ms-authz.local/") },
        _cache, Options.Create(new AuthzClientOptions()), NullLogger<AuthzClient>.Instance);

    [Fact]
    public async Task Simultaneous_lookups_of_one_subject_share_a_single_request()
    {
        var lookups = Enumerable.Range(0, 50)
            .Select(_ => NewClient().GetEffectivePermissionsAsync("jurol", "user-1")).ToList();
        await _handler.WaitForRequestAsync();
        await Task.Delay(100);

        var requestCount = _handler.RequestCount;
        for (var i = 0; i < requestCount; i++)
            _handler.Answer(i, """["Sales.Read"]""");

        (await Task.WhenAll(lookups)).Should().AllSatisfy(p => p.Should().BeEquivalentTo(["Sales.Read"]));
        requestCount.Should().Be(1);
    }

    [Fact]
    public async Task A_lookup_running_during_an_invalidation_does_not_put_the_old_permissions_back_in_the_cache()
    {
        var beforeChange = NewClient().GetEffectivePermissionsAsync("jurol", "user-1");
        await _handler.WaitForRequestAsync();

        await NewClient().InvalidateAsync("jurol", "user-1");
        _handler.Answer(0, """["Sales.Write"]""");
        await beforeChange;

        var afterChange = NewClient().GetEffectivePermissionsAsync("jurol", "user-1");
        await _handler.WaitForRequestAsync();
        _handler.Answer(1, "[]");

        (await afterChange).Should().BeEmpty();
        (await NewClient().GetEffectivePermissionsAsync("jurol", "user-1")).Should().BeEmpty();
    }

    [Fact]
    public async Task A_lookup_started_after_an_invalidation_does_not_join_the_older_request()
    {
        var beforeChange = NewClient().GetEffectivePermissionsAsync("jurol", "user-1");
        await _handler.WaitForRequestAsync();
        await NewClient().InvalidateAsync("jurol", "user-1");

        var afterChange = NewClient().GetEffectivePermissionsAsync("jurol", "user-1");
        await _handler.WaitForRequestAsync();
        _handler.Answer(1, "[]");
        (await afterChange).Should().BeEmpty();

        _handler.Answer(0, """["Sales.Write"]""");
        await beforeChange;

        (await NewClient().GetEffectivePermissionsAsync("jurol", "user-1")).Should().BeEmpty();
        _handler.RequestCount.Should().Be(2);
    }

    [Fact]
    public async Task A_caller_that_gives_up_does_not_cancel_the_lookup_for_the_others()
    {
        using var impatient = new CancellationTokenSource();
        var first = NewClient().GetEffectivePermissionsAsync("jurol", "user-1", impatient.Token);
        await _handler.WaitForRequestAsync();
        var second = NewClient().GetEffectivePermissionsAsync("jurol", "user-1");

        await impatient.CancelAsync();
        await FluentActions.Awaiting(() => first).Should().ThrowAsync<OperationCanceledException>();
        _handler.Answer(0, """["Sales.Read"]""");

        (await second.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeEquivalentTo(["Sales.Read"]);
    }

    [Fact]
    public async Task A_failed_lookup_is_not_remembered()
    {
        var failed = NewClient().GetEffectivePermissionsAsync("jurol", "user-1");
        await _handler.WaitForRequestAsync();
        _handler.Fail(0);
        await FluentActions.Awaiting(() => failed).Should().ThrowAsync<HttpRequestException>();

        var retried = NewClient().GetEffectivePermissionsAsync("jurol", "user-1");
        await _handler.WaitForRequestAsync();
        _handler.Answer(1, """["Sales.Read"]""");

        (await retried).Should().BeEquivalentTo(["Sales.Read"]);
    }
}
