using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

try
{
    if (args.Length != 1) throw new ArgumentException("Specify the probe output directory.");
    if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
        throw new PlatformNotSupportedException("The bundled Collector supports x64 only.");

    var (platform, executable, digest) = OperatingSystem.IsLinux()
        ? ("linux-amd64", "otelcol", "b2feb1185c156dc9def40d800afe58977bc2c85b2560274147a4f631f3e0deda")
        : OperatingSystem.IsWindows()
            ? ("windows-amd64", "otelcol.exe", "20462a8d1dc069c5e2727c71ba0fe03370a63edb16f66c4de405696241f6c37c")
            : throw new PlatformNotSupportedException("The bundled Collector supports Linux and Windows only.");
    var archiveName = $"otelcol_0.166.0_{platform.Replace('-', '_')}.tar.gz";
    var cache = Environment.GetEnvironmentVariable("CYLON_COLLECTOR_ARCHIVES")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cylon", "collector");
    Directory.CreateDirectory(cache);
    var archive = Path.Combine(cache, archiveName);
    using var cacheLock = await LockPreparation(archive + ".lock");
    if (!File.Exists(archive))
    {
        var temporary = archive + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using var client = new HttpClient();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            await using var source = await client.GetStreamAsync($"https://github.com/open-telemetry/opentelemetry-collector-releases/releases/download/v0.166.0/{archiveName}", timeout.Token);
            await using (var output = File.Create(temporary)) await source.CopyToAsync(output, timeout.Token);
            Verify(temporary, digest);
            File.Move(temporary, archive, true);
        }
        finally { File.Delete(temporary); }
    }
    Verify(archive, digest);
    var destination = Path.Combine(args[0], "collector", platform, executable);
    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
    using var preparationLock = await LockPreparation(destination + ".lock");
    var extracted = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
    try
    {
        await using var input = File.OpenRead(archive);
        await using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var tar = new TarReader(gzip);
        TarEntry? entry;
        while ((entry = tar.GetNextEntry()) is not null && entry.Name != executable) { }
        if (entry?.DataStream is null) throw new InvalidDataException($"{archiveName} does not contain {executable}.");
        await using (var output = File.Create(extracted)) await entry.DataStream.CopyToAsync(output);
        if (!File.Exists(destination) || !Hash(destination).SequenceEqual(Hash(extracted)))
            File.Move(extracted, destination, true);
    }
    finally { File.Delete(extracted); }
}
catch (Exception exception)
{
    var message = exception is OperationCanceledException ? "Collector archive download timed out after two minutes." : exception.Message;
    Console.Error.WriteLine($"Collector test setup failed: {message}");
    return 1;
}
return 0;

static void Verify(string archive, string expected)
{
    var actual = Convert.ToHexString(Hash(archive));
    if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
        throw new InvalidDataException($"Collector archive checksum failed: {archive}. Remove it or supply a verified archive.");
}

static byte[] Hash(string path)
{
    using var stream = File.OpenRead(path);
    return SHA256.HashData(stream);
}

static async Task<FileStream> LockPreparation(string path)
{
    var deadline = DateTime.UtcNow.AddMinutes(2);
    while (true)
    {
        try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) when (DateTime.UtcNow < deadline) { await Task.Delay(100); }
    }
}
