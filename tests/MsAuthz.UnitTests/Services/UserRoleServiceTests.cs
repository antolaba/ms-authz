using FluentAssertions;
using MsAuthz.Application.Common.Exceptions;
using MsAuthz.Application.Common.Identifiers;
using MsAuthz.Application.Services;
using MsAuthz.UnitTests.TestDoubles;

namespace MsAuthz.UnitTests.Services;

public class UserRoleServiceTests
{
    [Fact]
    public async Task SetUserRolesAsync_writes_assignee_tuples_for_new_roles()
    {
        var catalog = new FakeCatalogRepository().WithRole("vendedor", "Vendedor").WithRole("cajero", "Cajero");
        var gateway = new FakeOpenFgaGateway();
        var sut = new UserRoleService(gateway, catalog, new UserRoleUpdateLock(), TestLogger.For<UserRoleService>());

        var result = await sut.SetUserRolesAsync("jurol", "user-1", ["vendedor", "cajero"]);

        result.Select(r => r.Code).Should().BeEquivalentTo(["vendedor", "cajero"]);
        gateway.Tuples.Should().Contain((
            OpenFgaIdentifiers.User("jurol", "user-1"), OpenFgaIdentifiers.AssigneeRelation, OpenFgaIdentifiers.Role("jurol", "vendedor")));
        gateway.Tuples.Should().Contain((
            OpenFgaIdentifiers.User("jurol", "user-1"), OpenFgaIdentifiers.AssigneeRelation, OpenFgaIdentifiers.Role("jurol", "cajero")));
    }

    [Fact]
    public async Task SetUserRolesAsync_removes_a_role_no_longer_in_the_desired_set()
    {
        var catalog = new FakeCatalogRepository().WithRole("vendedor", "Vendedor").WithRole("cajero", "Cajero");
        var gateway = new FakeOpenFgaGateway();
        var sut = new UserRoleService(gateway, catalog, new UserRoleUpdateLock(), TestLogger.For<UserRoleService>());

        await sut.SetUserRolesAsync("jurol", "user-1", ["vendedor", "cajero"]);
        await sut.SetUserRolesAsync("jurol", "user-1", ["vendedor"]);

        gateway.Tuples.Should().NotContain((
            OpenFgaIdentifiers.User("jurol", "user-1"), OpenFgaIdentifiers.AssigneeRelation, OpenFgaIdentifiers.Role("jurol", "cajero")));
        gateway.Tuples.Should().Contain((
            OpenFgaIdentifiers.User("jurol", "user-1"), OpenFgaIdentifiers.AssigneeRelation, OpenFgaIdentifiers.Role("jurol", "vendedor")));
    }

    [Fact]
    public async Task SetUserRolesAsync_does_not_touch_the_same_users_roles_in_another_tenant()
    {
        var catalog = new FakeCatalogRepository().WithRole("vendedor", "Vendedor");
        var gateway = new FakeOpenFgaGateway();
        var sut = new UserRoleService(gateway, catalog, new UserRoleUpdateLock(), TestLogger.For<UserRoleService>());

        await sut.SetUserRolesAsync("jurol", "user-1", ["vendedor"]);
        await sut.SetUserRolesAsync("otraempresa", "user-1", []);

        gateway.Tuples.Should().Contain((
            OpenFgaIdentifiers.User("jurol", "user-1"), OpenFgaIdentifiers.AssigneeRelation, OpenFgaIdentifiers.Role("jurol", "vendedor")),
            "clearing roles in one tenant must not remove the same user's role in a different tenant");
    }

    [Fact]
    public async Task SetUserRolesAsync_throws_for_an_unknown_role_code()
    {
        var catalog = new FakeCatalogRepository().WithRole("vendedor", "Vendedor");
        var gateway = new FakeOpenFgaGateway();
        var sut = new UserRoleService(gateway, catalog, new UserRoleUpdateLock(), TestLogger.For<UserRoleService>());

        var act = () => sut.SetUserRolesAsync("jurol", "user-1", ["not-a-real-role"]);

        await act.Should().ThrowAsync<InvalidCatalogRequestException>();
        gateway.Tuples.Should().BeEmpty("no tuple should be written when validation fails");
    }

    [Fact]
    public async Task GetUserRolesAsync_returns_empty_for_a_user_with_no_roles()
    {
        var catalog = new FakeCatalogRepository().WithRole("vendedor", "Vendedor");
        var gateway = new FakeOpenFgaGateway();
        var sut = new UserRoleService(gateway, catalog, new UserRoleUpdateLock(), TestLogger.For<UserRoleService>());

        var result = await sut.GetUserRolesAsync("jurol", "user-1");

        result.Should().BeEmpty();
    }

    [Fact]
    public async Task SetUserRolesAsync_logs_which_role_codes_were_added_and_removed()
    {
        var catalog = new FakeCatalogRepository().WithRole("vendedor", "Vendedor").WithRole("cajero", "Cajero");
        var gateway = new FakeOpenFgaGateway();
        gateway.Seed(
            OpenFgaIdentifiers.User("jurol", "user-1"), OpenFgaIdentifiers.AssigneeRelation, OpenFgaIdentifiers.Role("jurol", "cajero"));
        var logger = new RecordingLogger<UserRoleService>();
        var sut = new UserRoleService(gateway, catalog, new UserRoleUpdateLock(), logger);

        await sut.SetUserRolesAsync("jurol", "user-1", ["vendedor"]);

        logger.Messages.Should().Contain(m =>
            m.Contains("user-1") && m.Contains("jurol") && m.Contains("adding vendedor") && m.Contains("removing cajero"));
    }

    [Fact]
    public async Task SetUserRolesAsync_concurrent_replaces_leave_exactly_one_of_the_requested_sets()
    {
        var catalog = new FakeCatalogRepository().WithRole("vendedor", "Vendedor").WithRole("cajero", "Cajero");
        var gateway = new FakeOpenFgaGateway { ReadDelay = TimeSpan.FromMilliseconds(50) };
        var updateLock = new UserRoleUpdateLock();
        UserRoleService NewSut() => new(gateway, catalog, updateLock, TestLogger.For<UserRoleService>());

        await Task.WhenAll(
            NewSut().SetUserRolesAsync("jurol", "user-1", ["vendedor"]),
            NewSut().SetUserRolesAsync("jurol", "user-1", ["cajero"]));

        gateway.Tuples.Should().ContainSingle("a replace must never merge with another one running at the same time");
    }

    [Fact]
    public async Task SetUserRolesAsync_swaps_roles_in_a_single_gateway_call()
    {
        var catalog = new FakeCatalogRepository().WithRole("vendedor", "Vendedor").WithRole("cajero", "Cajero");
        var gateway = new FakeOpenFgaGateway();
        gateway.Seed(
            OpenFgaIdentifiers.User("jurol", "user-1"), OpenFgaIdentifiers.AssigneeRelation, OpenFgaIdentifiers.Role("jurol", "cajero"));
        var sut = new UserRoleService(gateway, catalog, new UserRoleUpdateLock(), TestLogger.For<UserRoleService>());

        await sut.SetUserRolesAsync("jurol", "user-1", ["vendedor"]);

        gateway.ApplyCallCount.Should().Be(1);
        gateway.Tuples.Should().ContainSingle(t => t.Object == OpenFgaIdentifiers.Role("jurol", "vendedor"));
    }

    [Fact]
    public async Task SetUserRolesAsync_does_not_write_when_the_roles_are_already_the_requested_ones()
    {
        var catalog = new FakeCatalogRepository().WithRole("vendedor", "Vendedor");
        var gateway = new FakeOpenFgaGateway();
        var sut = new UserRoleService(gateway, catalog, new UserRoleUpdateLock(), TestLogger.For<UserRoleService>());

        await sut.SetUserRolesAsync("jurol", "user-1", ["vendedor"]);
        await sut.SetUserRolesAsync("jurol", "user-1", ["vendedor"]);

        gateway.ApplyCallCount.Should().Be(1);
    }

    [Fact]
    public async Task SetUserRolesAsync_releases_the_user_after_a_failed_update()
    {
        var catalog = new FakeCatalogRepository().WithRole("vendedor", "Vendedor");
        var gateway = new FakeOpenFgaGateway { NextApplyFailure = new HttpRequestException("OpenFGA is down") };
        var sut = new UserRoleService(gateway, catalog, new UserRoleUpdateLock(), TestLogger.For<UserRoleService>());

        var failed = () => sut.SetUserRolesAsync("jurol", "user-1", ["vendedor"]);
        await failed.Should().ThrowAsync<HttpRequestException>();

        await sut.SetUserRolesAsync("jurol", "user-1", ["vendedor"]).WaitAsync(TimeSpan.FromSeconds(5));

        gateway.Tuples.Should().ContainSingle();
    }

    [Fact]
    public async Task SetUserRolesAsync_does_not_abandon_a_write_already_sent_when_the_caller_disconnects()
    {
        var catalog = new FakeCatalogRepository().WithRole("vendedor", "Vendedor");
        var gateway = new FakeOpenFgaGateway();
        var sut = new UserRoleService(gateway, catalog, new UserRoleUpdateLock(), TestLogger.For<UserRoleService>());
        using var caller = new CancellationTokenSource();

        await sut.SetUserRolesAsync("jurol", "user-1", ["vendedor"], caller.Token);

        gateway.LastApplyToken.CanBeCanceled.Should().BeFalse(
            "releasing the user while OpenFGA may still commit would let the next replace read stale roles");
    }
}
