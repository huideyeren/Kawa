using Kawa.Abstractions;
using Kawa.Grpc.Generators;
using Microsoft.Build.Utilities;
using Xunit;

namespace Kawa.Grpc.Tests;

/// <summary>Rejects unsupported contracts before protoc can emit an incomplete wire schema.</summary>
public sealed class KawaProtoSourceDiagnosticsTests
{
    [Theory]
    [InlineData("[KawaProtoField(1)] public readonly int Value;", "", "KAWA5103")]
    [InlineData("[KawaProtoField(1)] public int Value { get; private set; }", "", "KAWA5103")]
    [InlineData("[KawaProtoField(1)] public int this[int index] { get => index; set {} }", "", "KAWA5103")]
    [InlineData("[KawaProtoField(1)] public int[,] Values { get; set; } = new int[1,1];", "", "KAWA5103")]
    [InlineData("[KawaProtoField(1)] public Large Value { get; set; }", "public enum Large : ulong { Huge = ulong.MaxValue }", "KAWA5103")]
    [InlineData("[KawaProtoField(0)] public int Value { get; set; }", "", "KAWA5101")]
    [InlineData("[KawaProtoField(536870912)] public int Value { get; set; }", "", "KAWA5101")]
    public void UnsupportedMembers_ProduceDiagnosticsAndNoSchema(string members, string extra, string expected)
    {
        using var input = new SourceInput(Contract(members) + extra);
        var task = input.Task;
        Assert.False(task.Execute());
        Assert.Contains(task.Diagnostics, diagnostic => diagnostic.Id == expected);
        Assert.False(File.Exists(task.OutputPath));
        Assert.Empty(task.GeneratedSchemaPath);
    }

    [Theory]
    [InlineData("[KawaProtoService(\"bad-name\")] public class Send : IUseCase<Request,Request> {}", "KAWA5103")]
    [InlineData("[KawaProtoService(\"Chat\")] public abstract class Send : IUseCase<Request,Request> {}", "KAWA5103")]
    [InlineData("[KawaProtoService(\"Chat\")] public class UseCase : IUseCase<Request,Request> {}", "KAWA5103")]
    [InlineData("[KawaProtoService(\"Chat\")] public class Send {}", "KAWA5103")]
    [InlineData("namespace A { [KawaProtoService(\"Chat\")] public class SendUseCase : IUseCase<Request,Request> {} } namespace B { [KawaProtoService(\"Chat\")] public class SendUseCase : IUseCase<Request,Request> {} }", "KAWA5104")]
    public void InvalidServiceDeclarations_FailExplicitly(string declaration, string expected)
    {
        using var input = new SourceInput(declaration + " public class Request {} ");
        Assert.False(input.Task.Execute());
        Assert.Contains(input.Task.Diagnostics, diagnostic => diagnostic.Id == expected);
        Assert.False(File.Exists(input.Task.OutputPath));
    }

    [Fact]
    public void SourceGraph_HandlesFieldsInheritanceEnumsAndNamespaceCollisions()
    {
        const string source = """
            [KawaProtoService("Chat")] public class Send : IUseCase<Request,Request> {}
            public class Base { [KawaProtoField(1)] public bool Enabled; }
            public class Request : Base
            {
                [KawaProtoField(2)] public long Signed { get; init; }
                [KawaProtoField(3)] public uint Unsigned { get; init; }
                [KawaProtoField(4)] public ulong Large { get; init; }
                [KawaProtoField(5)] public float Single { get; init; }
                [KawaProtoField(6)] public double Double { get; init; }
                [KawaProtoField(7)] public State State { get; init; }
                [KawaProtoField(8)] public A.Detail First { get; init; } = new();
                [KawaProtoField(9)] public B.Detail Second { get; init; } = new();
                [KawaProtoField(10)] public Request? Next { get; init; }
                public const int NotSerialized = 99;
            }
            public enum State { First = 1, Alias = 1, Other = 2 }
            namespace A { public class Detail {} }
            namespace B { public class Detail {} }
            """;
        using var input = new SourceInput(source);
        Assert.True(input.Task.Execute());
        var schema = File.ReadAllText(input.Task.GeneratedSchemaPath);
        Assert.Contains("bool enabled = 1;", schema);
        Assert.Contains("int64 signed = 2;", schema);
        Assert.Contains("uint32 unsigned = 3;", schema);
        Assert.Contains("uint64 large = 4;", schema);
        Assert.Contains("float single = 5;", schema);
        Assert.Contains("double double = 6;", schema);
        Assert.Contains("State_UNSPECIFIED = 0;", schema);
        Assert.Contains("option allow_alias = true;", schema);
        Assert.Contains("message B_Detail", schema);
        Assert.Contains("Request next = 10;", schema);
        Assert.DoesNotContain("notSerialized", schema);
    }

    [Fact]
    public void EmptyInput_ProducesNoArtifacts()
    {
        using var input = new SourceInput("public class Settings { public string Name { get; init; } = \"\"; }");
        Assert.True(input.Task.Execute());
        Assert.False(input.Task.HasServices);
        Assert.Empty(input.Task.GeneratedSchemaPath);
        Assert.Empty(input.Task.GeneratedAdapterSourcePath);
        Assert.False(File.Exists(input.Task.OutputPath));
    }

    private static string Contract(string members) => "[KawaProtoService(\"Chat\")] public class Send : IUseCase<Request,Request> {} public class Request { " + members + " }";

    private sealed class SourceInput : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "kawa-source-test-" + Guid.NewGuid().ToString("N"));
        public KawaProtoSchemaGenerationTask Task { get; }
        public SourceInput(string source)
        {
            Directory.CreateDirectory(root);
            var path = Path.Combine(root, "Contract.cs");
            File.WriteAllText(path, "using System; using System.Collections.Generic; using Kawa.Abstractions; using Kawa.Grpc; " + source);
            Task = new KawaProtoSchemaGenerationTask
            {
                PackageName = "test", OutputPath = Path.Combine(root, "output", "schema.proto"),
                SourceFiles = new[] { new TaskItem(path) },
                ReferenceFiles = new[] { new TaskItem(typeof(IUseCase<,>).Assembly.Location), new TaskItem(typeof(KawaProtoServiceAttribute).Assembly.Location) },
            };
        }
        public void Dispose() => Directory.Delete(root, true);
    }
}
