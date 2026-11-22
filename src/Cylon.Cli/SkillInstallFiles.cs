using System.Security.Cryptography;
using System.Text;

namespace Cylon.Cli;

internal static class SkillInstallFiles
{
    internal static readonly UTF8Encoding Utf8 = new(false, true);

    internal static string CheckedPath(string root, string relative)
    {
        var path = root;
        var parts = relative.Split('/');
        for (var index = 0; index < parts.Length; index++)
        {
            path = Path.Combine(path, parts[index]);
            var info = new FileInfo(path);
            if (info.LinkTarget != null || info.Attributes != (FileAttributes)(-1)
                && info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException($"Destination '{path}' is a link.");
            if (index == parts.Length - 1 ? Directory.Exists(path) : info.Exists)
                throw new IOException($"Unexpected destination type at '{path}'.");
        }
        return path;
    }

    internal static byte[]? Read(string root, string relative)
    {
        var path = CheckedPath(root, relative);
        try { return File.ReadAllBytes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal static string Hash(string path, byte[] bytes)
    {
        if (IsText(path))
        {
            try { bytes = Utf8.GetBytes(Utf8.GetString(bytes).ReplaceLineEndings("\n")); }
            catch (DecoderFallbackException) { /* Local binary edits retain their byte identity. */ }
        }
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static bool IsText(string path) => Path.GetExtension(path) is ".md" or ".yaml" or ".sh"
        || Path.GetFileName(path) == "LICENSE";

    internal static byte[] PreserveEndings(string path, byte[]? current, byte[] target)
    {
        if (current == null || !IsText(path))
            return target;
        return Utf8.GetBytes(Utf8.GetString(target).ReplaceLineEndings(Newline(Utf8.GetString(current))));
    }

    internal static string Newline(string text) => text.Contains("\r\n") ? "\r\n" : text.Contains('\r') ? "\r" : "\n";

    internal sealed record Change(string Path, byte[]? Before, byte[]? After)
    {
        internal void Verify(string root)
        {
            var actual = Read(root, Path);
            if ((Before is null) != (actual is null) || !actual.AsSpan().SequenceEqual(Before))
                throw new IOException($"Destination changed during setup: '{Path}'. Rerun initialization.");
        }

        internal void Apply(string root)
        {
            Verify(root);
            var destination = CheckedPath(root, Path);
            if (After == null)
            {
                File.Delete(destination);
                return;
            }

            var directory = System.IO.Path.GetDirectoryName(destination)!;
            Directory.CreateDirectory(directory);
            var temporary = System.IO.Path.Combine(directory, $".cylon-{Guid.NewGuid():N}.tmp");
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    stream.Write(After);
                if (!OperatingSystem.IsWindows() && Before != null)
                    File.SetUnixFileMode(temporary, File.GetUnixFileMode(destination));
                Verify(root);
                File.Move(temporary, destination, overwrite: Before != null);
            }
            finally { File.Delete(temporary); }
        }
    }
}
