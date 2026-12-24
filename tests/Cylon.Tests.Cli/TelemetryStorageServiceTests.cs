using System.Text.Json;
using Cylon.Cli;

namespace Cylon.Tests.Cli;

public sealed class TelemetryStorageServiceTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("cylon-telemetry-storage-").FullName;

    [Fact]
    public void LoadConfiguration_WithNonObjectRoot_ThrowsInvalidOperationException()
    {
        WriteConfig("[]");
        using var service = new TelemetryStorageService(directory);

        var exception = Assert.Throws<InvalidOperationException>(service.LoadConfiguration);

        Assert.Equal("Telemetry configuration must be a JSON object.", exception.Message);
    }

    [Fact]
    public void LoadConfiguration_WithNonNumericReceiverPort_ThrowsInvalidOperationException()
    {
        WriteConfig("""{"receiverPort":"4318"}""");
        using var service = new TelemetryStorageService(directory);

        var exception = Assert.Throws<InvalidOperationException>(service.LoadConfiguration);

        Assert.Equal("Telemetry receiverPort must be a port from 1 through 65535.", exception.Message);
    }

    [Fact]
    public void LoadConfiguration_WithValidConfiguration_AcceptsReceiverPort()
    {
        WriteConfig("""{"receiverPort":4318,"enabled":false}""");
        using var service = new TelemetryStorageService(directory);

        service.LoadConfiguration();
    }

    [Theory]
    [InlineData("""Exporting failed. Dropping data. {"otelcol.signal":12,"dropped_items":3}""")]
    [InlineData("""Exporting failed. Dropping data. {"otelcol.signal":"traces","dropped_items":"3"}""")]
    [InlineData("""Failed to split request. {"otelcol.signal":"traces","error":12}""")]
    [InlineData("""Exporting failed. Dropping data. {"otelcol.signal":{"name":"traces"},"dropped_items":3}""")]
    public async Task RecordCollectorOutput_WithUnexpectedJsonKinds_DoesNotThrow(string line)
    {
        using var service = new TelemetryStorageService(directory);

        service.RecordCollectorOutput(line);

        var status = await service.Status(CancellationToken.None);
        Assert.Contains("Collector export loss: 0 spans.", status);
    }

    [Fact]
    public async Task RecordCollectorOutput_WithValidDroppedItems_CountsLoss()
    {
        using var service = new TelemetryStorageService(directory);

        service.RecordCollectorOutput("""Exporting failed. Dropping data. {"otelcol.signal":"traces","dropped_items":4}""");

        var status = await service.Status(CancellationToken.None);
        Assert.Contains("Collector export loss: 4 spans.", status);
    }

    [Fact]
    public async Task RecordCollectorOutput_WithDroppingItemsError_CountsLoss()
    {
        using var service = new TelemetryStorageService(directory);

        service.RecordCollectorOutput("""Failed to split request. {"otelcol.signal":"traces","error":"collector dropping items: 7"}""");

        var status = await service.Status(CancellationToken.None);
        Assert.Contains("Collector export loss: 7 spans.", status);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("""{"storageBytes":"128","rejectedSpans":"5"}""")]
    [InlineData("""{"storageBytes":{"bytes":128},"rejectedSpans":[5]}""")]
    public async Task ApplyWriterHealth_WithUnexpectedJsonKinds_DoesNotThrow(string payload)
    {
        using var document = JsonDocument.Parse(payload);
        using var service = new TelemetryStorageService(directory);

        service.ApplyWriterHealth(document.RootElement);

        var status = await service.Status(CancellationToken.None);
        Assert.Contains("Writer rejected: 0 spans.", status);
        Assert.Contains("Storage allocated: 0 bytes.", status);
        Assert.Contains("Telemetry storage degraded: False.", status);
    }

    [Fact]
    public async Task ApplyWriterHealth_WithValidPayload_UpdatesState()
    {
        using var document = JsonDocument.Parse("""{"storageBytes":128,"degraded":true,"rejectedSpans":5}""");
        using var service = new TelemetryStorageService(directory);

        service.ApplyWriterHealth(document.RootElement);

        var status = await service.Status(CancellationToken.None);
        Assert.Contains("Writer rejected: 5 spans.", status);
        Assert.Contains("Storage allocated: 128 bytes.", status);
        Assert.Contains("Telemetry storage degraded: True.", status);
    }

    public void Dispose() => Directory.Delete(directory, true);

    private void WriteConfig(string json)
    {
        var telemetry = Path.Combine(directory, "telemetry");
        Directory.CreateDirectory(telemetry);
        File.WriteAllText(Path.Combine(telemetry, "config.json"), json);
    }
}
