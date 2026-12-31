using System.Runtime.CompilerServices;
using Authz.Client.Exceptions;
using Authz.Client.UnitTests.TestDoubles;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace Authz.Client.UnitTests;

public class MediatRPipelineTests
{
    [RequirePermission("Sales.Write")]
    public record ProtectedStream : IStreamRequest<int>;

    public record OpenStream : IStreamRequest<int>;

    [RequirePermission]
    public record MisconfiguredStream : IStreamRequest<int>;

    [RequirePermission("Sales.Write")]
    public record ProtectedCommand : IRequest<int>;

    public class HandlerCalls
    {
        public int Count { get; set; }
    }

    public class Handlers(HandlerCalls calls) :
        IStreamRequestHandler<ProtectedStream, int>,
        IStreamRequestHandler<OpenStream, int>,
        IStreamRequestHandler<MisconfiguredStream, int>,
        IRequestHandler<ProtectedCommand, int>
    {
        public IAsyncEnumerable<int> Handle(ProtectedStream request, CancellationToken cancellationToken) => Produce(cancellationToken);
        public IAsyncEnumerable<int> Handle(OpenStream request, CancellationToken cancellationToken) => Produce(cancellationToken);
        public IAsyncEnumerable<int> Handle(MisconfiguredStream request, CancellationToken cancellationToken) => Produce(cancellationToken);

        public Task<int> Handle(ProtectedCommand request, CancellationToken cancellationToken)
        {
            calls.Count++;
            return Task.FromResult(1);
        }

        private async IAsyncEnumerable<int> Produce([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            calls.Count++;
            await Task.Yield();
            yield return 1;
            yield return 2;
        }
    }

    private static (IMediator Mediator, HandlerCalls Calls) Build(params string[] permissions)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOptions<AuthzClientOptions>();
        services.AddSingleton<HandlerCalls>();
        services.AddSingleton<IAuthzClient>(new FakeAuthzClient(permissions));
        services.AddSingleton<IAuthzRequestContextAccessor>(new FakeAuthzRequestContextAccessor("jurol", "user-1"));
        services.AddMediatR(cfg => cfg.RegisterServicesFromAssemblyContaining<MediatRPipelineTests>().AddPermissionAuthorization());

        var provider = services.BuildServiceProvider();
        return (provider.GetRequiredService<IMediator>(), provider.GetRequiredService<HandlerCalls>());
    }

    private static async Task<List<int>> ReadAsync(IAsyncEnumerable<int> stream)
    {
        var items = new List<int>();
        await foreach (var item in stream)
            items.Add(item);
        return items;
    }

    [Fact]
    public async Task A_stream_without_the_permission_is_denied_before_its_handler_runs()
    {
        var (mediator, calls) = Build("Sales.Read");

        await FluentActions.Awaiting(() => ReadAsync(mediator.CreateStream(new ProtectedStream())))
            .Should().ThrowAsync<AuthzForbiddenAccessException>();

        calls.Count.Should().Be(0);
    }

    [Fact]
    public async Task A_stream_with_the_permission_yields_every_item()
        => (await ReadAsync(Build("Sales.Write").Mediator.CreateStream(new ProtectedStream()))).Should().Equal(1, 2);

    [Fact]
    public async Task A_stream_without_the_attribute_passes_through()
        => (await ReadAsync(Build().Mediator.CreateStream(new OpenStream()))).Should().Equal(1, 2);

    [Fact]
    public async Task A_stream_whose_attribute_has_no_codes_is_rejected()
        => await FluentActions.Awaiting(() => ReadAsync(Build("Sales.Write").Mediator.CreateStream(new MisconfiguredStream())))
            .Should().ThrowAsync<InvalidOperationException>();

    [Fact]
    public async Task A_command_is_covered_by_the_same_registration()
    {
        var (denied, calls) = Build();
        await FluentActions.Awaiting(() => denied.Send(new ProtectedCommand())).Should().ThrowAsync<AuthzForbiddenAccessException>();
        calls.Count.Should().Be(0);

        (await Build("Sales.Write").Mediator.Send(new ProtectedCommand())).Should().Be(1);
    }
}
