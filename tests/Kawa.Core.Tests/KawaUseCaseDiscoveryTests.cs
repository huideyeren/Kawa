using Kawa.Abstractions;

namespace Kawa.Core.Tests;

/// <summary>Protects assembly discovery and ambiguous-contract diagnostics in the catalog.</summary>
public sealed class KawaUseCaseDiscoveryTests
{
    /// <summary>Assembly discovery finds concrete use cases and omits abstract/open generic declarations.</summary>
    [Fact]
    public void Discovery_FindsConcreteContractsAndDefaultErrorDescriptions()
    {
        var entries = KawaUseCaseCatalog.FromAssemblies(typeof(KawaUseCaseDiscoveryTests).Assembly);
        var entry = Assert.Single(entries, entry => entry.UseCaseType == typeof(Discoverable));
        Assert.Equal(typeof(string), entry.RequestType);
        Assert.Equal(typeof(string), entry.ResponseType);
        Assert.Contains(entry.ErrorResponses, error => error.Kind == KawaErrorKind.Validation && error.Description == "The request failed validation.");
        Assert.Contains(entry.ErrorResponses, error => (int)error.Kind == 999 && error.Description == "The use case failed.");
        Assert.DoesNotContain(entries, entry => entry.UseCaseType == typeof(Ambiguous) || entry.UseCaseType == typeof(Generic<>));
    }

    /// <summary>Catalog entries require an unambiguous unary contract.</summary>
    [Fact]
    public void Catalog_RejectsMissingAndAmbiguousContracts()
    {
        Assert.Throws<InvalidOperationException>(() => KawaUseCaseCatalog.FromUseCaseType(typeof(string)));
        Assert.Throws<InvalidOperationException>(() => KawaUseCaseCatalog.FromUseCaseType(typeof(Ambiguous)));
    }

    [KawaErrorResponse(KawaErrorKind.Validation)]
    [KawaErrorResponse((KawaErrorKind)999)]
    private sealed class Discoverable : IUseCase<string,string>
    {
        public Task<KawaResult<string>> ExecuteAsync(string request, CancellationToken cancellationToken = default) => Task.FromResult(KawaResult<string>.Success(request));
    }
    private abstract class Ambiguous : IUseCase<int,string>, IUseCase<string,string>
    {
        public abstract Task<KawaResult<string>> ExecuteAsync(int request, CancellationToken cancellationToken = default);
        public abstract Task<KawaResult<string>> ExecuteAsync(string request, CancellationToken cancellationToken = default);
    }
    private sealed class Generic<T> : IUseCase<T,T>
    {
        public Task<KawaResult<T>> ExecuteAsync(T request, CancellationToken cancellationToken = default) => Task.FromResult(KawaResult<T>.Success(request));
    }
}
