using Cylon.Domain.Knowledge;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain.Knowledge;

public class KnowledgeAliasTests
{
    private static readonly KnowledgeMutationContext Context =
        new("human:author", new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.Zero));
    private static readonly KnowledgeAliasScope Scope = KnowledgeAliasScope.New("Cylon", "Cylon.Domain").ToValueOrThrow();
    private static readonly KnowledgeReference Target = KnowledgeReference.Concept("design/widget").ToValueOrThrow();
    private static readonly KnowledgeEvidence Evidence =
        KnowledgeEvidence.New(Target, 2, "The author supplies this name.", anchor: "name").ToValueOrThrow();

    [Theory]
    [InlineData(KnowledgeAliasOrigin.ImportedName)]
    [InlineData(KnowledgeAliasOrigin.AuthoredAssertion)]
    [InlineData(KnowledgeAliasOrigin.InferredProposal)]
    public void Create_PreservesExactUnicodeNameScopeEvidenceAndOrigin(KnowledgeAliasOrigin origin)
    {
        var (alias, events) = KnowledgeAliasOperations.Create(" Café.未解決 🧭 ", Scope, Target,
            origin, Evidence, Context).ToValueOrThrow();
        var created = Assert.IsType<KnowledgeAliasCreated>(Assert.Single(events));

        Assert.Equal(" Café.未解決 🧭 ", alias.Name);
        Assert.Equal(Scope, alias.Scope);
        Assert.Equal("Cylon", alias.Scope.Repository);
        Assert.Equal("Cylon.Domain", alias.Scope.Namespace);
        Assert.Equal(Target, alias.Target);
        Assert.Equal(origin, alias.Origin);
        Assert.Same(Evidence, alias.Evidence);
        Assert.Equal(1, alias.Revision);
        Assert.Same(alias, created.Alias);
        Assert.Equal(Context.Actor, created.Actor);
        Assert.Equal(Context.Now, created.OccurredAtUtc);
        Assert.All(typeof(KnowledgeAlias).GetProperties(), property => Assert.Null(property.SetMethod));
    }

    [Fact]
    public void Create_AllowsAmbiguousNamesUnresolvedTargetsAndDifferentScopes()
    {
        var first = KnowledgeAliasOperations.Create("Widget", Scope, Target,
            KnowledgeAliasOrigin.AuthoredAssertion, Evidence, Context).ToValueOrThrow().Item1;
        var second = KnowledgeAliasOperations.Create("Widget", Scope,
            KnowledgeReference.External("urn:unknown:widget").ToValueOrThrow(),
            KnowledgeAliasOrigin.ImportedName, Evidence, Context).ToValueOrThrow().Item1;
        var different = KnowledgeAliasOperations.Create("Widget", KnowledgeAliasScope.New("Other", "Cylon.Domain").ToValueOrThrow(),
            Target, KnowledgeAliasOrigin.AuthoredAssertion, Evidence, Context).ToValueOrThrow().Item1;

        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(first.Name, second.Name);
        Assert.Equal(first.Scope, second.Scope);
        Assert.NotEqual(first.Target, second.Target);
        Assert.NotEqual(first.Scope, different.Scope);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\n")]
    public void Create_RejectsMissingName(string? name)
    {
        Assert.True(KnowledgeAliasOperations.Create(
            name!, Scope, Target, KnowledgeAliasOrigin.AuthoredAssertion, Evidence, Context).IsFailure);
    }

    [Theory]
    [InlineData("", "Namespace")]
    [InlineData("Repo", " ")]
    [InlineData(null, "Namespace")]
    [InlineData("Repo", null)]
    public void Scope_RejectsMissingRepositoryOrNamespace(string? repository, string? nameSpace)
    {
        Assert.True(KnowledgeAliasScope.New(repository!, nameSpace!).IsFailure);
    }

    [Fact]
    public void Scope_RetainsExactStringsAndUsesOrdinalCaseSensitiveEquality()
    {
        var scope = KnowledgeAliasScope.New(" Répo ", " 名称 ").ToValueOrThrow();

        Assert.Equal(" Répo ", scope.Repository);
        Assert.Equal(" 名称 ", scope.Namespace);
        Assert.NotEqual(Scope, KnowledgeAliasScope.New("cylon", "Cylon.Domain").ToValueOrThrow());
    }

    [Fact]
    public void Create_RejectsInvalidScopeTargetOriginEvidenceAndContext()
    {
        Assert.True(KnowledgeAliasOperations.Create("Widget", default, Target,
            KnowledgeAliasOrigin.ImportedName, Evidence, Context).IsFailure);
        Assert.True(KnowledgeAliasOperations.Create("Widget", Scope, default,
            KnowledgeAliasOrigin.ImportedName, Evidence, Context).IsFailure);
        Assert.True(KnowledgeAliasOperations.Create("Widget", Scope, Target,
            (KnowledgeAliasOrigin)999, Evidence, Context).IsFailure);
        Assert.True(KnowledgeAliasOperations.Create("Widget", Scope, Target,
            KnowledgeAliasOrigin.ImportedName, null!, Context).IsFailure);
        foreach (var context in new[]
                 {
                     null!, new KnowledgeMutationContext(" ", Context.Now),
                     At(default), At(Context.Now.ToOffset(TimeSpan.FromHours(1)))
                 })
            Assert.True(KnowledgeAliasOperations.Create("Widget", Scope, Target,
                KnowledgeAliasOrigin.ImportedName, Evidence, context).IsFailure);
    }

    [Fact]
    public void Update_SupportsRenamedPathsAndRetainsPreviousMappingWithoutChangingOriginal()
    {
        var (original, creation) = KnowledgeAliasOperations.Create("design/old", Scope, Target,
            KnowledgeAliasOrigin.ImportedName, Evidence, Context).ToValueOrThrow();
        var nextTarget = KnowledgeReference.Concept("design/renamed").ToValueOrThrow();
        var nextEvidence = KnowledgeEvidence.New(nextTarget, 1, "A documented rename.", anchor: "rename").ToValueOrThrow();
        var (updated, events) = original.Update(1, "design/old", Scope, nextTarget,
            KnowledgeAliasOrigin.AuthoredAssertion, nextEvidence, At(Context.Now.AddMinutes(1))).ToValueOrThrow();
        var change = Assert.IsType<KnowledgeAliasUpdated>(Assert.Single(events));

        Assert.Equal(original.Id, updated.Id);
        Assert.Equal(2, updated.Revision);
        Assert.Equal(Context.Now.AddMinutes(1), updated.UpdatedAt);
        Assert.Equal(original.CreatedAt, updated.CreatedAt);
        Assert.Equal(Target, original.Target);
        Assert.Same(original, change.PreviousAlias);
        Assert.Same(updated, change.Alias);
        Assert.Same(Evidence, change.PreviousAlias.Evidence);
        Assert.Same(original, Assert.IsType<KnowledgeAliasCreated>(Assert.Single(creation)).Alias);
    }

    [Fact]
    public void Update_CanChangeNameAndScopeWithoutNormalizing()
    {
        var original = KnowledgeAliasOperations.Create("Widget", Scope, Target,
            KnowledgeAliasOrigin.AuthoredAssertion, Evidence, Context).ToValueOrThrow().Item1;
        var scope = KnowledgeAliasScope.New("Other", "名称").ToValueOrThrow();
        var updated = original.Update(1, " widget ", scope, Target,
            original.Origin, Evidence, Context).ToValueOrThrow().Item1;

        Assert.Equal(" widget ", updated.Name);
        Assert.Equal(scope, updated.Scope);
        Assert.Equal("Widget", original.Name);
    }

    [Fact]
    public void Update_NoOpAndFailuresPreserveOriginal()
    {
        var original = KnowledgeAliasOperations.Create("Widget", Scope, Target,
            KnowledgeAliasOrigin.AuthoredAssertion, Evidence, Context).ToValueOrThrow().Item1;
        var (noOp, events) = original.Update(1, "Widget", Scope, Target, original.Origin, Evidence,
            At(Context.Now.AddMinutes(1))).ToValueOrThrow();

        Assert.Same(original, noOp);
        Assert.Empty(events);
        Assert.Null(noOp.UpdatedAt);
        Assert.True(original.Update(0, "Widget", Scope, Target, original.Origin, Evidence, Context).IsFailure);
        Assert.True(original.Update(1, " ", Scope, Target, original.Origin, Evidence, Context).IsFailure);
        Assert.True(original.Update(1, "Widget", Scope, Target, original.Origin, Evidence,
            At(Context.Now.AddSeconds(-1))).IsFailure);
        Assert.True(KnowledgeAliasOperations.Update(null!, 1, "Widget", Scope, Target,
            original.Origin, Evidence, Context).IsFailure);
        Assert.Equal(1, original.Revision);
    }

    private static KnowledgeMutationContext At(DateTimeOffset now) => new(Context.Actor, now);

    [Fact]
    public void New_RejectsInvalidIdentityRevisionTimesAndOverflowOnChange()
    {
        Assert.True(KnowledgeAlias.New(default, "Widget", Scope, Target,
            KnowledgeAliasOrigin.ImportedName, Evidence, 1, Context.Now, null).IsFailure);
        Assert.True(KnowledgeAlias.New(new(Guid.NewGuid()), "Widget", Scope, Target,
            KnowledgeAliasOrigin.ImportedName, Evidence, 0, Context.Now, null).IsFailure);
        Assert.True(KnowledgeAlias.New(new(Guid.NewGuid()), "Widget", Scope, Target,
            KnowledgeAliasOrigin.ImportedName, Evidence, 1, default, null).IsFailure);
        Assert.True(KnowledgeAlias.New(new(Guid.NewGuid()), "Widget", Scope, Target,
            KnowledgeAliasOrigin.ImportedName, Evidence, 1, Context.Now, Context.Now.AddSeconds(-1)).IsFailure);
        var original = KnowledgeAlias.New(new(Guid.NewGuid()), "Widget", Scope, Target,
            KnowledgeAliasOrigin.ImportedName, Evidence, int.MaxValue, Context.Now, null).ToValueOrThrow();

        Assert.True(original.Update(int.MaxValue, "Renamed", Scope, Target, original.Origin, Evidence, Context).IsFailure);
        Assert.Empty(original.Update(int.MaxValue, "Widget", Scope, Target, original.Origin, Evidence, Context).ToValueOrThrow().Item2);
    }
}
