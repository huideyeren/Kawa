using System.CommandLine;
using Kawa.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Kawa.Cli.Tests;

public sealed class KawaCliFailureTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task BrokenExitPolicy_StillReturnsFailureAndKeepsDiagnosticsPrivate(bool throws)
    {
        var command = new RootCommand();
        command.SetKawaAction(new FailedUseCase(), _ => "request", exitCodeMapper: new BrokenPolicy(throws));
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await command.InvokeKawaAsync([], new InvocationConfiguration { Output = output, Error = error });
        Assert.Equal(1, code);
        Assert.Empty(output.ToString());
        Assert.Contains("An unexpected error occurred.", error.ToString());
        Assert.DoesNotContain("private", error.ToString());
    }

    [Fact]
    public async Task MissingService_ProducesRedactedFailureWithoutStdout()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        var command = new RootCommand();
        command.SetKawaAction<string,string>(provider, _ => "request");
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(1, await command.InvokeKawaAsync([], new InvocationConfiguration { Output = output, Error = error }));
        Assert.Empty(output.ToString());
        Assert.Contains("An unexpected error occurred.", error.ToString());
        Assert.DoesNotContain("IUseCase", error.ToString());
    }

    [Fact]
    public async Task InvocationCancellation_ProducesPortableCancelledError()
    {
        using var cancellation = new CancellationTokenSource();
        var command = new RootCommand();
        command.SetAction(async (_, token) => { cancellation.Cancel(); await Task.Delay(Timeout.Infinite, token); return 0; });
        using var output = new StringWriter();
        using var error = new StringWriter();
        var configuration = new InvocationConfiguration { Output = output, Error = error, EnableDefaultExceptionHandler = false };
        Assert.Equal(1, await command.InvokeKawaAsync([], configuration, cancellation.Token));
        Assert.Empty(output.ToString());
        using var payload = System.Text.Json.JsonDocument.Parse(error.ToString());
        Assert.Equal("Cancelled", payload.RootElement.GetProperty("kind").GetString());
    }
    private sealed class BrokenPolicy(bool throws) : IKawaCliExitCodeMapper
    {
        public int MapError(KawaError error) => throws ? throw new InvalidOperationException("private policy") : 0;
    }
    private sealed class FailedUseCase : IUseCase<string,string>
    {
        public Task<KawaResult<string>> ExecuteAsync(string request, CancellationToken cancellationToken = default) =>
            Task.FromResult(KawaResult<string>.Failure(new KawaError(KawaErrorKind.Validation, "invalid request")));
    }
}
