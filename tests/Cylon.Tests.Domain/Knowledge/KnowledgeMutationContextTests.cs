using Cylon.Domain;
using Cylon.Domain.Knowledge;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain.Knowledge;

public sealed class KnowledgeMutationContextTests
{
    [Theory]
    [InlineData(AttributionKind.Human, "requester")]
    [InlineData(AttributionKind.Agent, "copilot-agent")]
    public void CallerContext_UsesUnknownLegacyActorAndCannotBeRewritten(
        AttributionKind kind,
        string label)
    {
        var claim = CallerAttribution.CreateCaller(kind, label).ToValueOrThrow();
        var now = new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.Zero);
        var context = KnowledgeMutationContext.FromMutationContext(MutationContext.ForCaller(claim, now));

        Assert.Equal("unknown", context.Actor);
        Assert.Same(claim, context.Attribution);
        Assert.Equal(now, context.Now);
        var actor = typeof(KnowledgeMutationContext).GetProperty(nameof(context.Actor))!;
        Assert.Null(actor.SetMethod);
        Assert.Throws<ArgumentException>(() => actor.SetValue(context, "tampered caller actor"));
        Assert.Null(typeof(KnowledgeMutationContext).GetProperty(nameof(context.Attribution))!.SetMethod);
        Assert.Null(typeof(KnowledgeMutationContext).GetProperty(nameof(context.Now))!.SetMethod);
        Assert.Equal("unknown", context.Actor);
        Assert.Null(KnowledgeAssertionValidation.Context(context));
    }

    [Fact]
    public void LegacyContext_PreservesTheSuppliedActor()
    {
        const string actor = "legacy actor from stored history";
        var now = new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.Zero);

        var context = new KnowledgeMutationContext(actor, now);

        Assert.Equal(actor, context.Actor);
        Assert.Null(context.Attribution);
    }
}
