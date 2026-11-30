using Cylon.Api;
using Microsoft.Extensions.Configuration;

namespace Cylon.Tests.Api;

public sealed class LocalApiConfigurationTests
{
    [Fact]
    public void GetPorts_WithIpv4LoopbackEphemeralUrl_ReturnsEphemeralPort()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["urls"] = "http://127.0.0.1:0" })
            .Build();

        Assert.Equal([0], LocalApiConfiguration.GetPorts(configuration));
    }

    [Fact]
    public void GetPorts_WithDefaultConfiguration_ReturnsExistingPort()
    {
        var configuration = new ConfigurationBuilder().Build();

        Assert.Equal([5280], LocalApiConfiguration.GetPorts(configuration));
    }

    [Fact]
    public void GetPorts_WithFixedLoopbackUrl_ReturnsConfiguredPort()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["urls"] = "http://localhost:5281" })
            .Build();

        Assert.Equal([5281], LocalApiConfiguration.GetPorts(configuration));
    }

    [Theory]
    [InlineData("http://localhost:0")]
    [InlineData("http://[::1]:0")]
    public void GetPorts_WithNonIpv4EphemeralUrl_Throws(string url)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["urls"] = url })
            .Build();

        Assert.Throws<InvalidOperationException>(() => LocalApiConfiguration.GetPorts(configuration));
    }
}
