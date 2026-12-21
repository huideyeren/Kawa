using System.Diagnostics;
using Kawa.Abstractions;

namespace Kawa.Core.Tests;

/// <summary>Telemetry must preserve failures/cancellation and release enumerators at every streaming phase.</summary>
[Collection("Kawa telemetry failure isolation")]
public sealed class TelemetryFailureTests
{
    /// <summary>Failure at iterator creation, movement or disposal preserves the original error and span.</summary>
    [Theory]
    [InlineData(0, false)] [InlineData(1, false)] [InlineData(2, false)]
    [InlineData(0, true)] [InlineData(1, true)] [InlineData(2, true)]
    public async Task StreamFailures_ArePropagatedAndRecordedWithoutPrivateDetails(int phase, bool cancelled)
    {
        using var capture = new Capture(typeof(StreamFailure));
        var error = cancelled ? (Exception)new OperationCanceledException("private cancellation") : new InvalidOperationException("private failure");
        var useCase = new StreamFailure(phase, error);
        var observed = await Record.ExceptionAsync(async () =>
        {
            await foreach (var _ in new ServerStreamingUseCaseExecutor().ExecuteAsync(useCase, "private request")) { }
        });
        Assert.Same(error, observed);
        Assert.Equal(phase != 0, useCase.Disposed);
        AssertFailure(capture.Activity, cancelled ? "cancelled" : "exception");
    }

    /// <summary>Unary errors retain exception identity and private diagnostic details.</summary>
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task UnaryFailure_IsPropagatedAndRecorded(bool cancelled)
    {
        using var capture = new Capture(typeof(UnaryFailure));
        var error = cancelled ? (Exception)new OperationCanceledException("private cancellation") : new InvalidOperationException("private failure");
        Assert.Same(error, await Record.ExceptionAsync(() => new UseCaseExecutor().ExecuteAsync(new UnaryFailure(error), "request")));
        AssertFailure(capture.Activity, cancelled ? "cancelled" : "exception");
    }

    /// <summary>Hub lifecycle errors use the same transport-independent failure telemetry.</summary>
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task HubFailure_IsPropagatedAndRecorded(bool cancelled)
    {
        using var capture = new Capture(typeof(HubFailure));
        var error = cancelled ? (Exception)new OperationCanceledException("private cancellation") : new InvalidOperationException("private failure");
        Assert.Same(error, await Record.ExceptionAsync(() => new StreamingHubUseCaseExecutor().OnConnectedAsync(new HubFailure(error), new Session())));
        AssertFailure(capture.Activity, cancelled ? "cancelled" : "exception");
    }

    private static void AssertFailure(Activity? activity, string status)
    {
        Assert.NotNull(activity);
        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        Assert.Equal(status, activity.GetTagItem("kawa.status"));
        Assert.DoesNotContain(activity.TagObjects, tag => tag.Value?.ToString()?.Contains("private", StringComparison.Ordinal) == true);
        Assert.DoesNotContain("private", activity.StatusDescription ?? "");
    }
    private sealed class Capture : IDisposable
    {
        private readonly ActivityListener listener;
        public Activity? Activity;
        public Capture(Type useCase)
        {
            listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == "Kawa.Core",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStopped = activity => { if ((string?)activity.GetTagItem("kawa.usecase") == useCase.FullName) Activity = activity; },
            };
            ActivitySource.AddActivityListener(listener);
        }
        public void Dispose() => listener.Dispose();
    }
    private sealed class UnaryFailure(Exception error) : IUseCase<string, string>
    {
        public Task<KawaResult<string>> ExecuteAsync(string request, CancellationToken cancellationToken = default) => Task.FromException<KawaResult<string>>(error);
    }
    private sealed class StreamFailure(int phase, Exception error) : IServerStreamingUseCase<string, string>, IAsyncEnumerable<KawaResult<string>>, IAsyncEnumerator<KawaResult<string>>
    {
        public bool Disposed;
        public IAsyncEnumerable<KawaResult<string>> ExecuteAsync(string request, CancellationToken cancellationToken = default) => this;
        public IAsyncEnumerator<KawaResult<string>> GetAsyncEnumerator(CancellationToken cancellationToken = default) => phase == 0 ? throw error : this;
        public KawaResult<string> Current => KawaResult<string>.Success("unused");
        public ValueTask<bool> MoveNextAsync() => phase == 1 ? ValueTask.FromException<bool>(error) : ValueTask.FromResult(false);
        public ValueTask DisposeAsync() { Disposed = true; return phase == 2 ? ValueTask.FromException(error) : ValueTask.CompletedTask; }
    }
    private sealed class HubFailure(Exception error) : IStreamingHubUseCase<string, string>
    {
        public Task OnConnectedAsync(IKawaHubSession<string> session, CancellationToken cancellationToken = default) => Task.FromException(error);
        public Task HandleAsync(string clientEvent, IKawaHubSession<string> session, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task OnDisconnectedAsync(IKawaHubSession<string> session, Exception? exception, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
    private sealed class Session : IKawaHubSession<string>
    {
        public string ConnectionId => "test";
        public Task SendAsync(string serverEvent, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task BroadcastToGroupAsync(string groupName, string serverEvent, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task JoinGroupAsync(string groupName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task LeaveGroupAsync(string groupName, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}

/// <summary>Avoids overlapping process-wide telemetry listeners with other test collections.</summary>
[CollectionDefinition("Kawa telemetry failure isolation", DisableParallelization = true)]
public sealed class TelemetryFailureCollection;
