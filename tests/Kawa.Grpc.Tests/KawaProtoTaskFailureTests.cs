using System.Collections;
using Kawa.Grpc.Generators;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Xunit;

namespace Kawa.Grpc.Tests;

/// <summary>MSBuild task failures must report actionable diagnostics without publishing invalid output paths.</summary>
public sealed class KawaProtoTaskFailureTests
{
    [Fact]
    public void DuplicateFieldNumbers_AreReportedThroughBuildEngineAndNoFilesAreWritten()
    {
        using var output = new TaskOutput();
        var task = output.Task;
        var logger = new BuildEngine();
        task.BuildEngine = logger;
        task.Services = new[] { Service(new[] { new KawaProtoFieldDefinition("first", "string", 1), new KawaProtoFieldDefinition("second", "string", 1) }) };
        Assert.False(task.Execute());
        Assert.Contains(logger.Errors, error => error.Contains("KAWA5101", StringComparison.Ordinal));
        Assert.False(File.Exists(task.OutputPath));
        Assert.Empty(task.GeneratedSchemaPath);
    }

    [Theory]
    [InlineData("OperationName", "")]
    [InlineData("RequestFields", "message:string:not-a-number")]
    [InlineData("ResponseFields", "missing-parts")]
    public void InvalidServiceItem_RejectsMetadataWithoutWritingOutput(string metadata, string value)
    {
        using var output = new TaskOutput();
        var item = new TaskItem("Chat");
        item.SetMetadata("OperationName", "Send");
        item.SetMetadata("RequestName", "Request");
        item.SetMetadata("ResponseName", "Response");
        item.SetMetadata("RequestFields", "message:string:1");
        item.SetMetadata("ResponseFields", "message:string:1");
        item.SetMetadata(metadata, value);
        output.Task.ServiceDefinitions = new[] { item };
        Assert.Throws<ArgumentException>(() => output.Task.Execute());
        Assert.False(File.Exists(output.Task.OutputPath));
        Assert.Empty(output.Task.GeneratedSchemaPath);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void OutputMustIncludeDirectory(bool adapter)
    {
        using var output = new TaskOutput();
        output.Task.Services = new[] { Service(new[] { new KawaProtoFieldDefinition("message", "string", 1) }) };
        var file = "kawa-invalid-output-" + Guid.NewGuid().ToString("N");
        if (adapter) output.Task.AdapterOutputPath = file;
        else output.Task.OutputPath = file;
        Assert.Throws<ArgumentException>(() => output.Task.Execute());
        Assert.Empty(output.Task.GeneratedAdapterSourcePath);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void UnsupportedOperationKind_FailsBeforeAnAdapterIsPublished()
    {
        using var output = new TaskOutput();
        output.Task.Services = new[] { Service(Array.Empty<KawaProtoFieldDefinition>()) with { Kind = (KawaGrpcOperationKind)999 } };
        Assert.Throws<ArgumentOutOfRangeException>(() => output.Task.Execute());
        Assert.False(File.Exists(output.Task.AdapterOutputPath));
        Assert.Empty(output.Task.GeneratedAdapterSourcePath);
    }

    private static KawaProtoServiceDefinition Service(IReadOnlyList<KawaProtoFieldDefinition> fields) => new("Chat", "Send", new("Request", fields), new("Response", Array.Empty<KawaProtoFieldDefinition>()));
    private sealed class TaskOutput : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "kawa-task-test-" + Guid.NewGuid().ToString("N"));
        public KawaProtoSchemaGenerationTask Task { get; }
        public TaskOutput() => Task = new()
        {
            PackageName = "test", ProjectNamespace = "Contracts", CSharpNamespace = "Proto",
            OutputPath = Path.Combine(root, "schema.proto"), AdapterOutputPath = Path.Combine(root, "Adapters.cs"),
        };
        public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    private sealed class BuildEngine : IBuildEngine
    {
        public List<string> Errors { get; } = new();
        public void LogErrorEvent(BuildErrorEventArgs args) => Errors.Add(args.Message ?? "");
        public void LogWarningEvent(BuildWarningEventArgs args) { }
        public void LogMessageEvent(BuildMessageEventArgs args) { }
        public void LogCustomEvent(CustomBuildEventArgs args) { }
        public bool ContinueOnError => false;
        public int LineNumberOfTaskNode => 0;
        public int ColumnNumberOfTaskNode => 0;
        public string ProjectFileOfTaskNode => "test.proj";
        public bool BuildProjectFile(string projectFileName, string[] targetNames, IDictionary globalProperties, IDictionary targetOutputs) => throw new NotSupportedException();
    }
}
