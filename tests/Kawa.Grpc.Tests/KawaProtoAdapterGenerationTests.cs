using System.Reflection;
using Grpc.Core;
using Kawa.Abstractions;
using Kawa.Core;
using Kawa.Grpc.BuildFixture;
using Kawa.Grpc.Generators;
using TaskItem = Microsoft.Build.Utilities.TaskItem;
using Metadata = Grpc.Core.Metadata;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Proto = Kawa.Grpc.BuildFixture.Proto;

namespace Kawa.Grpc.Tests;

/// <summary>Generates and compiles adapters inside the measured test process, then executes their public RPC surface.</summary>
public sealed class KawaProtoAdapterGenerationTests
{
    [Fact]
    public async Task SourceGeneration_ProducesExecutableAdaptersForEveryRpcModeAndCompositeDto()
    {
        using var output = new GenerationOutput();
        var root = FindRepository();
        var task = output.CreateTask();
        task.SourceFiles = new[] { "ChatContracts.cs", "CompositeContracts.cs" }
            .Select(file => new TaskItem(Path.Combine(root, "tests", "Kawa.Grpc.BuildFixture", file)))
            .Append(new TaskItem(Path.Combine(root, "tests", "Kawa.Grpc.BuildFixture", "obj",
                new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name, "net10.0", "Kawa.Grpc.BuildFixture.GlobalUsings.g.cs"))).ToArray();
        task.ReferenceFiles = References.Select(reference => new TaskItem(reference.FilePath!)).ToArray();
        Assert.True(task.Execute(), string.Join("; ", task.Diagnostics.Select(diagnostic => diagnostic.Message)));
        Assert.True(task.HasServices);
        Assert.Equal(task.OutputPath, task.GeneratedSchemaPath);
        Assert.Equal(task.AdapterOutputPath, task.GeneratedAdapterSourcePath);
        var assembly = Compile(File.ReadAllText(task.GeneratedAdapterSourcePath));
        var services = new ServiceCollection().AddKawaGrpc();
        services.AddScoped<SendUseCase>();
        services.AddScoped<RejectUseCase>();
        services.AddScoped<WatchUseCase>();
        services.AddScoped<SumUseCase>();
        services.AddScoped<EchoStreamUseCase>();
        services.AddScoped<RoundTripUseCase>();
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();
        var adapter = Activator.CreateInstance(assembly.GetType("Kawa.Grpc.BuildFixture.Generated.ChatGrpcAdapter")!, scope.ServiceProvider)!;
        using var cancellation = new CancellationTokenSource();
        var context = new CallContext(cancellation.Token);
        var response = await Invoke<Proto.SendResponse>(adapter, "Send", new Proto.SendRequest { Message = "Tenryu" }, context);
        Assert.True(response.Accepted);
        Assert.False((await Invoke<Proto.SendResponse>(adapter, "Reject", new Proto.SendRequest { Message = "Tenryu" }, context)).Accepted);
        var failure = await Assert.ThrowsAsync<RpcException>(() => Invoke<Proto.SendResponse>(adapter, "Send", new Proto.SendRequest { Message = "invalid" }, context));
        Assert.Equal(StatusCode.InvalidArgument, failure.StatusCode);
        Assert.Contains(failure.Trailers, entry => entry.Key == "kawa-error-bin");
        var watched = new Writer<Proto.WatchResponse>();
        await Invoke(adapter, "Watch", new Proto.WatchRequest { Message = "watch" }, watched, context);
        Assert.Equal(new[] { "watch-1", "watch-2" }, watched.Values.Select(value => value.Message));
        var sumInput = new Reader<Proto.SumRequest>(new[] { new Proto.SumRequest { Value = 4 }, new Proto.SumRequest { Value = 7 } });
        Assert.Equal(11, (await Invoke<Proto.SumResponse>(adapter, "Sum", sumInput, context)).Total);
        Assert.Equal(cancellation.Token, sumInput.ObservedCancellation);
        var echoed = new Writer<Proto.EchoResponse>();
        await Invoke(adapter, "EchoStream", new Reader<Proto.EchoRequest>(new[] { new Proto.EchoRequest { Message = "one" }, new Proto.EchoRequest { Message = "two" } }), echoed, context);
        Assert.Equal(new[] { "one", "two" }, echoed.Values.Select(value => value.Message));
        var composite = Activator.CreateInstance(assembly.GetType("Kawa.Grpc.BuildFixture.Generated.CompositeGrpcAdapter")!, scope.ServiceProvider)!;
        var envelope = new Proto.Envelope
        {
            Message = "all fields", Payload = Google.Protobuf.ByteString.CopyFrom(new byte[] { 0, 128, 255 }),
            State = (Proto.Delivery)3, Child = new Proto.Envelope_Detail { Name = "nested" },
        };
        envelope.Items.Add(new Proto.Envelope_Detail { Name = "list" });
        envelope.Scores.Add(new[] { 2, 5 });
        envelope.States.Add((Proto.Delivery)3);
        Assert.Equal(envelope, await Invoke<Proto.Envelope>(composite, "RoundTrip", envelope, context));
        Assert.Null((await Invoke<Proto.Envelope>(composite, "RoundTrip", new Proto.Envelope(), context)).Child);
    }

    [Fact]
    public async Task ExplicitServiceItems_ProduceCompilableContractBasedAdapters()
    {
        using var output = new GenerationOutput();
        var task = output.CreateTask();
        var item = new TaskItem("Chat");
        item.SetMetadata("OperationName", "Send");
        item.SetMetadata("RequestName", "SendRequest");
        item.SetMetadata("ResponseName", "SendResponse");
        item.SetMetadata("RequestFields", "message:string:1");
        item.SetMetadata("ResponseFields", "accepted:bool:1");
        task.ServiceDefinitions = new[] { item };
        Assert.True(task.Execute());
        var assembly = Compile(File.ReadAllText(task.GeneratedAdapterSourcePath));
        using var provider = new ServiceCollection().AddKawaGrpc()
            .AddSingleton<IUseCase<SendRequest, SendResponse>, SendUseCase>().BuildServiceProvider();
        var adapter = Activator.CreateInstance(assembly.GetType("Kawa.Grpc.BuildFixture.Generated.ChatGrpcAdapter")!, provider)!;
        Assert.True((await Invoke<Proto.SendResponse>(adapter, "Send", new Proto.SendRequest { Message = "Tenryu" }, new CallContext(CancellationToken.None))).Accepted);
        item.SetMetadata("ImplementationType", "SendUseCase");
        Assert.True(task.Execute());
        Assert.NotNull(Compile(File.ReadAllText(task.GeneratedAdapterSourcePath)).GetType("Kawa.Grpc.BuildFixture.Generated.ChatGrpcAdapter"));
    }

    private static async Task<T> Invoke<T>(object target, string method, params object[] args) =>
        await (Task<T>)target.GetType().GetMethod(method)!.Invoke(target, args)!;
    private static async Task Invoke(object target, string method, params object[] args) =>
        await (Task)target.GetType().GetMethod(method)!.Invoke(target, args)!;

    private static Assembly Compile(string source)
    {
        var compilation = CSharpCompilation.Create("KawaGeneratedTest_" + Guid.NewGuid().ToString("N"),
            new[] { CSharpSyntaxTree.ParseText(source) }, References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var bytes = new MemoryStream();
        var result = compilation.Emit(bytes);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));
        return Assembly.Load(bytes.ToArray());
    }

    private static IReadOnlyList<PortableExecutableReference> References =>
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Concat(new[] { typeof(SendUseCase).Assembly.Location, typeof(UseCaseExecutor).Assembly.Location, typeof(KawaProtoServiceAttribute).Assembly.Location })
            .Distinct(StringComparer.OrdinalIgnoreCase).Select(path => MetadataReference.CreateFromFile(path)).ToArray();

    private static string FindRepository()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Kawa.sln"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private sealed class GenerationOutput : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "kawa-generated-test-" + Guid.NewGuid().ToString("N"));
        public KawaProtoSchemaGenerationTask CreateTask() => new()
        {
            PackageName = "test", ProjectNamespace = "Kawa.Grpc.BuildFixture", CSharpNamespace = "Kawa.Grpc.BuildFixture.Proto",
            OutputPath = Path.Combine(root, "generated.proto"), AdapterOutputPath = Path.Combine(root, "Adapters.cs"),
        };
        public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }
    private sealed class Reader<T>(IEnumerable<T> input) : IAsyncStreamReader<T>
    {
        private readonly IEnumerator<T> values = input.GetEnumerator();
        public CancellationToken ObservedCancellation;
        public T Current => values.Current;
        public Task<bool> MoveNext(CancellationToken token) { ObservedCancellation = token; token.ThrowIfCancellationRequested(); return Task.FromResult(values.MoveNext()); }
    }
    private sealed class Writer<T> : IServerStreamWriter<T>
    {
        public List<T> Values { get; } = new();
        public WriteOptions? WriteOptions { get; set; }
        public Task WriteAsync(T message) { Values.Add(message); return Task.CompletedTask; }
    }
    private sealed class CallContext(CancellationToken cancellationToken) : ServerCallContext
    {
        protected override string MethodCore => "test";
        protected override string HostCore => "localhost";
        protected override string PeerCore => "test";
        protected override DateTime DeadlineCore => DateTime.MaxValue;
        protected override Metadata RequestHeadersCore { get; } = new();
        protected override CancellationToken CancellationTokenCore => cancellationToken;
        protected override Metadata ResponseTrailersCore { get; } = new();
        protected override Status StatusCore { get; set; }
        protected override WriteOptions? WriteOptionsCore { get; set; }
        protected override AuthContext AuthContextCore => new("test", new Dictionary<string, List<AuthProperty>>());
        protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options) => throw new NotSupportedException();
        protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders) => Task.CompletedTask;
    }
}
