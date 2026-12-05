using System.Text;

namespace MarkeDitor.Services;

/// <summary>How a text file is encoded on disk, so it can be written back unchanged.</summary>
public sealed record TextFileFormat(Encoding Encoding, bool HasBom)
{
    public static TextFileFormat Utf8 { get; } = new(new UTF8Encoding(false), false);

    /// <summary>Short label for the status bar.</summary>
    public string DisplayName => Encoding.CodePage switch
    {
        65001 => HasBom ? "UTF-8 BOM" : "UTF-8",
        1200 => "UTF-16 LE",
        1201 => "UTF-16 BE",
        12000 => "UTF-32 LE",
        12001 => "UTF-32 BE",
        1252 => "Windows-1252",
        28591 => "ISO-8859-1",
        _ => Encoding.WebName.ToUpperInvariant(),
    };
}

/// <summary>Size and modification time of a file, to notice external changes.</summary>
public readonly record struct FileStamp(DateTime LastWriteUtc, long Length)
{
    public static FileStamp? Of(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? new FileStamp(info.LastWriteTimeUtc, info.Length) : null;
        }
        catch
        {
            return null;
        }
    }
}

public sealed record LoadedText(string Text, TextFileFormat Format, FileStamp? Stamp);

/// <summary>
/// Reads and writes text files without altering their encoding: a file that
/// is not UTF-8 is decoded with the encoding it actually uses and written
/// back the same way. Writes go through a temporary file and a rename, so a
/// crash or a full disk cannot leave a truncated document behind.
/// </summary>
public class TextFileService
{
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
    private static readonly Encoding LegacyFallback = CreateLegacyFallback();

    private static Encoding CreateLegacyFallback()
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(1252);
        }
        catch
        {
            return Encoding.Latin1;
        }
    }

    public async Task<LoadedText> ReadAsync(string path)
    {
        var bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
        var (text, format) = Decode(bytes);
        return new LoadedText(text, format, FileStamp.Of(path));
    }

    public static (string Text, TextFileFormat Format) Decode(byte[] bytes)
    {
        if (HasPrefix(bytes, 0xEF, 0xBB, 0xBF))
            return (new UTF8Encoding(true).GetString(bytes, 3, bytes.Length - 3),
                    new TextFileFormat(new UTF8Encoding(true), true));
        // UTF-32 LE starts with the UTF-16 LE mark, so it is tested first.
        if (HasPrefix(bytes, 0xFF, 0xFE, 0x00, 0x00))
            return DecodeWithBom(bytes, new UTF32Encoding(false, true), 4);
        if (HasPrefix(bytes, 0x00, 0x00, 0xFE, 0xFF))
            return DecodeWithBom(bytes, new UTF32Encoding(true, true), 4);
        if (HasPrefix(bytes, 0xFF, 0xFE))
            return DecodeWithBom(bytes, new UnicodeEncoding(false, true), 2);
        if (HasPrefix(bytes, 0xFE, 0xFF))
            return DecodeWithBom(bytes, new UnicodeEncoding(true, true), 2);

        try
        {
            return (StrictUtf8.GetString(bytes), TextFileFormat.Utf8);
        }
        catch (DecoderFallbackException)
        {
            // Not valid UTF-8: a legacy single-byte file. Every byte maps to
            // a character, so the round trip back to disk is lossless.
            return (LegacyFallback.GetString(bytes), new TextFileFormat(LegacyFallback, false));
        }
    }

    private static (string, TextFileFormat) DecodeWithBom(byte[] bytes, Encoding encoding, int bomLength) =>
        (encoding.GetString(bytes, bomLength, bytes.Length - bomLength), new TextFileFormat(encoding, true));

    private static bool HasPrefix(byte[] bytes, params byte[] prefix)
    {
        if (bytes.Length < prefix.Length) return false;
        for (var i = 0; i < prefix.Length; i++)
            if (bytes[i] != prefix[i]) return false;
        return true;
    }

    public static byte[] Encode(string text, TextFileFormat format)
    {
        var body = format.Encoding.GetBytes(text);
        if (!format.HasBom) return body;
        var bom = format.Encoding.GetPreamble();
        var all = new byte[bom.Length + body.Length];
        bom.CopyTo(all, 0);
        body.CopyTo(all, bom.Length);
        return all;
    }

    /// <summary>
    /// True when <paramref name="text"/> can be written in
    /// <paramref name="format"/> without losing characters (always true for
    /// Unicode encodings; false e.g. for an emoji in a Windows-1252 file).
    /// </summary>
    public static bool CanEncode(string text, TextFileFormat format)
    {
        if (format.Encoding.CodePage is 65001 or 1200 or 1201 or 12000 or 12001) return true;
        return format.Encoding.GetString(format.Encoding.GetBytes(text)) == text;
    }

    /// <summary>Writes the file and returns its new stamp.</summary>
    public async Task<FileStamp?> WriteAsync(string path, string text, TextFileFormat format)
    {
        var bytes = Encode(text, format);
        var target = ResolveWriteTarget(path);
        await WriteAtomicAsync(target, bytes).ConfigureAwait(false);
        return FileStamp.Of(path);
    }

    // Writing through a symlink must update the file it points to, not
    // replace the link with a regular file.
    private static string ResolveWriteTarget(string path)
    {
        try
        {
            var resolved = File.ResolveLinkTarget(path, returnFinalTarget: true);
            if (resolved != null) return resolved.FullName;
        }
        catch
        {
            // Broken link or unsupported filesystem: write to the path itself.
        }
        return path;
    }

    public static async Task WriteAtomicAsync(string path, byte[] bytes)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var tmp = Path.Combine(dir, $".{Path.GetFileName(path)}.{Environment.ProcessId}.tmp");
        try
        {
            await File.WriteAllBytesAsync(tmp, bytes).ConfigureAwait(false);
            CopyUnixMode(path, tmp);
            File.Move(tmp, path, overwrite: true);
        }
        catch (UnauthorizedAccessException) when (File.Exists(path))
        {
            // The directory refuses new files but the document itself may
            // still be writable: fall back to writing it in place.
            TryDelete(tmp);
            await File.WriteAllBytesAsync(path, bytes).ConfigureAwait(false);
        }
        catch
        {
            TryDelete(tmp);
            throw;
        }
    }

    private static void CopyUnixMode(string from, string to)
    {
        if (OperatingSystem.IsWindows() || !File.Exists(from)) return;
        try { File.SetUnixFileMode(to, File.GetUnixFileMode(from)); }
        catch { /* keep the default mode */ }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    /// <summary>Canonical form of a path, for "is this file already open" checks.</summary>
    public static string NormalizePath(string path)
    {
        try { return Path.GetFullPath(path); }
        catch { return path; }
    }

    public static StringComparison PathComparison =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    public static bool SamePath(string? a, string? b) =>
        a != null && b != null &&
        string.Equals(NormalizePath(a), NormalizePath(b), PathComparison);
}
