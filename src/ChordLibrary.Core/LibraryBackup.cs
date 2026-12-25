using System.Text;

namespace ChordLibrary.Core;

/// <summary>One byte limit for portable JSON at file, interop and import boundaries.</summary>
public static class LibraryBackup
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static void EnsureSize(string json)
    {
        try { CheckLength(Utf8.GetByteCount(json)); }
        catch (EncoderFallbackException)
        {
            throw new LibraryValidationException("The backup contains invalid text. Save it as UTF-8 JSON and try again.");
        }
    }

    private static void CheckLength(long bytes)
    {
        if (bytes > LibraryValidation.MaximumImportBytes)
            throw new LibraryValidationException($"The backup exceeds {LibraryValidation.MaximumImportBytes:N0} bytes. Split it into smaller backups first.");
    }

    public static async Task<string> ReadAsync(Stream source, CancellationToken cancellationToken = default)
    {
        // Some Android file providers cannot report a length. Bound reads even for those
        // providers and for files whose length changes after they are opened.
        const int limit = LibraryValidation.MaximumImportBytes;
        var length = source.CanSeek ? Math.Max(0, source.Length - source.Position) : 0;
        CheckLength(length);
        using var data = new MemoryStream((int)length);
        var chunk = new byte[8192];
        while (true)
        {
            var count = await source.ReadAsync(chunk.AsMemory(0, Math.Min(chunk.Length, limit + 1 - (int)data.Length)),
                cancellationToken).ConfigureAwait(false);
            if (count == 0) break;
            CheckLength(data.Length + count);
            data.Write(chunk, 0, count);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var bytes = data.GetBuffer().AsSpan(0, (int)data.Length);
        // Check UTF-32 before UTF-16 because the little-endian BOMs share a prefix.
        // StreamReader's automatic BOM detection can replace malformed text silently.
        Encoding encoding = Utf8;
        if (bytes.StartsWith(Encoding.UTF32.Preamble)) encoding = new UTF32Encoding(false, true, true);
        else if (bytes.StartsWith(new byte[] { 0, 0, 0xfe, 0xff })) encoding = new UTF32Encoding(true, true, true);
        else if (bytes.StartsWith(Encoding.Unicode.Preamble)) encoding = new UnicodeEncoding(false, true, true);
        else if (bytes.StartsWith(Encoding.BigEndianUnicode.Preamble)) encoding = new UnicodeEncoding(true, true, true);
        else if (bytes.StartsWith(Encoding.UTF8.Preamble)) bytes = bytes[Encoding.UTF8.Preamble.Length..];
        try
        {
            var text = encoding.GetString(bytes[encoding.Preamble.Length..]);
            if (encoding != Utf8) EnsureSize(text);
            return text;
        }
        catch (DecoderFallbackException)
        {
            throw new LibraryValidationException("The backup contains invalid text. Save it as UTF-8 JSON and try again.");
        }
    }
}
