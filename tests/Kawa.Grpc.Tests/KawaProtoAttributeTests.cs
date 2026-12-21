using Kawa.Grpc;
using Xunit;

namespace Kawa.Grpc.Tests;

/// <summary>
/// Verifies the stable schema annotations used by Kawa-originated protobuf contracts.
/// </summary>
public sealed class KawaProtoAttributeTests
{
    /// <summary>
    /// Ensures an explicitly assigned protobuf field number is retained by reflection.
    /// </summary>
    [Fact]
    public void ProtoFieldAttribute_PreservesStableFieldNumber()
    {
        var property = typeof(ChatRequest).GetProperty(nameof(ChatRequest.Message));
        var attribute = property!.GetCustomAttributes(typeof(KawaProtoFieldAttribute), inherit: false)
            .Cast<KawaProtoFieldAttribute>()
            .Single();

        Assert.Equal(1, attribute.Number);
    }

    /// <summary>Service annotations retain names when consumed through reflection.</summary>
    [Fact]
    public void ServiceAttribute_RetainsDeclaredName()
    {
        var attribute = Assert.Single(typeof(ChatService).GetCustomAttributes(typeof(KawaProtoServiceAttribute), false).Cast<KawaProtoServiceAttribute>());
        Assert.Equal("chat", attribute.Name);
    }

    /// <summary>Invalid protocol identifiers are rejected at the public annotation boundary.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void FieldAttribute_RejectsNonPositiveNumbers(int number) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new KawaProtoFieldAttribute(number));

    [KawaProtoService("chat")]
    private sealed class ChatService;

    private sealed class ChatRequest
    {
        [KawaProtoField(1)]
        public string Message { get; init; } = string.Empty;
    }
}
