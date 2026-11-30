using Cylon.Domain;
using Cylon.Domain.WorkActors;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain.WorkActors;

public class AgentProfileTests
{
    private static readonly MutationContext Context = new(
        new WorkActorId(Guid.Parse("00000000-0000-0000-0000-000000000010")),
        new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public void Create_WithValidValues_ReturnsProfileAndRichCreatedEvent()
    {
        var (profile, events) = AgentProfileMutations.Create(
            "Code agent", "Provider", "Model", Context).ToValueOrThrow();

        Assert.NotEqual(Guid.Empty, profile.Id.Value);
        Assert.Equal("Code agent", profile.Name);
        Assert.Equal("Provider", profile.Provider);
        Assert.Equal("Model", profile.Model);
        var created = Assert.IsType<AgentProfileCreated>(Assert.Single(events));
        Assert.Equal(profile.Id.Value, created.AggregateId);
        Assert.Equal(nameof(AgentProfile), created.AggregateType);
        Assert.Equal(Context.ActorId, created.ActorId);
        Assert.Equal(1, created.Version);
        Assert.Equal(Context.Now, created.OccurredAtUtc);
        Assert.Equal(profile.Name, created.Name);
        Assert.Equal(profile.Provider, created.Provider);
        Assert.Equal(profile.Model, created.Model);
    }

    [Theory]
    [InlineData(null, "Provider", "Model")]
    [InlineData("", "Provider", "Model")]
    [InlineData(" ", "Provider", "Model")]
    [InlineData("Name", null, "Model")]
    [InlineData("Name", "", "Model")]
    [InlineData("Name", " ", "Model")]
    [InlineData("Name", "Provider", null)]
    [InlineData("Name", "Provider", "")]
    [InlineData("Name", "Provider", " ")]
    public void New_WithInvalidValues_ReturnsValidationError(
        string? name, string? provider, string? model)
    {
        var result = AgentProfile.New(
            new AgentProfileId(Guid.NewGuid()), name!, provider!, model!);

        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Null(result.Value);
    }

    [Fact]
    public void New_WithEmptyIdentity_ReturnsValidationError()
    {
        var result = AgentProfile.New(default, "Name", "Provider", "Model");

        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
    }

    [Fact]
    public void New_WithValidValues_PreservesStoredIdentityAndConfiguration()
    {
        var id = new AgentProfileId(Guid.Parse("00000000-0000-0000-0000-000000000021"));

        var profile = AgentProfile.New(id, "Name", "Provider", "Model").ToValueOrThrow();

        Assert.Equal(id, profile.Id);
        Assert.Equal("Name", profile.Name);
        Assert.Equal("Provider", profile.Provider);
        Assert.Equal("Model", profile.Model);
    }

    [Fact]
    public void Create_WithInvalidConfiguration_ReturnsValidationErrorWithoutProfileOrEvents()
    {
        var result = AgentProfileMutations.Create("Name", "Provider", " ", Context);

        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Null(result.Value.Item1);
        Assert.Null(result.Value.Item2);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Create_WithInvalidContext_ReturnsValidationErrorWithoutProfileOrEvents(int invalidContext)
    {
        var context = invalidContext switch
        {
            0 => null!,
            1 => Context with { ActorId = default },
            _ => Context with { Now = default }
        };

        var result = AgentProfileMutations.Create("Name", "Provider", "Model", context);

        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Null(result.Value.Item1);
        Assert.Null(result.Value.Item2);
    }
}
