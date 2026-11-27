using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Cylon.Api;

internal sealed class TelemetryStorageLease(TcpClient connection, string endpoint) : IDisposable
{
    public string Endpoint { get; } = endpoint;

    public static async Task<TelemetryStorageLease?> Acquire(string directory, CancellationToken cancellationToken)
    {
        var identityText = await File.ReadAllTextAsync(Path.Combine(directory, "host-identity"), cancellationToken);
        var portText = await File.ReadAllTextAsync(Path.Combine(directory, "host-endpoint"), cancellationToken);
        if (!Guid.TryParse(identityText, out var identity) || !int.TryParse(portText, out var port) || port is < 1 or > 65535)
            return null;

        var connection = new TcpClient();
        try
        {
            await connection.ConnectAsync(IPAddress.Loopback, port, cancellationToken);
            var stream = connection.GetStream();
            using var reader = new StreamReader(stream, leaveOpen: true);
            await stream.WriteAsync(Encoding.UTF8.GetBytes($"{identity:D} telemetry-lease\n"), cancellationToken);
            var response = await reader.ReadLineAsync(cancellationToken);
            var prefix = $"{identity:D} ";
            if (response?.StartsWith(prefix, StringComparison.Ordinal) == true)
            {
                var lease = new TelemetryStorageLease(connection, response[prefix.Length..]);
                connection = null;
                return lease;
            }
            return null;
        }
        finally { connection?.Dispose(); }
    }

    public void Dispose() => connection.Dispose();
}
