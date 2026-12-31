using FluentAssertions;
using System.Net;
using System.Text;

namespace Authz.Client.UnitTests.TestDoubles;

/// <summary>Holds every request until the test answers it, so overlapping calls can be ordered exactly.</summary>
public class GatedHttpMessageHandler : HttpMessageHandler
{
    private readonly Lock _sync = new();
    private readonly List<TaskCompletionSource<HttpResponseMessage>> _requests = [];
    private readonly SemaphoreSlim _arrived = new(0);

    public int RequestCount
    {
        get
        {
            lock (_sync)
                return _requests.Count;
        }
    }

    public async Task WaitForRequestAsync()
        => (await _arrived.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue("a request to ms-authz was expected");

    public void Answer(int index, string jsonBody) => Request(index).SetResult(new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent(jsonBody, Encoding.UTF8, "application/json"),
    });

    public void Fail(int index) => Request(index).SetException(new HttpRequestException("connection refused"));

    private TaskCompletionSource<HttpResponseMessage> Request(int index)
    {
        lock (_sync)
            return _requests[index];
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken));
        lock (_sync)
            _requests.Add(completion);
        _arrived.Release();
        return completion.Task;
    }
}
