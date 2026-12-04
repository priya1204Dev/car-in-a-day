using System.IO.Compression;
using System.Text;

namespace CarInADay.Infrastructure.Attachments;

/// <summary>
/// Server-side file rules (ATT-01 to ATT-03). The extension must be on the allow-list and the
/// content must match it by signature, so a renamed .exe fails.
/// </summary>
public static class AttachmentRules
{
    /// <summary>25 MB exactly. 26,214,400 bytes passes; one byte more fails.</summary>
    public const long MaxBytes = 25L * 1024 * 1024;

    /// <summary>Request body limit for the upload endpoint: the file plus multipart overhead.</summary>
    public const long MaxRequestBytes = MaxBytes + 1024 * 1024;

    public const int MaxActivePerCar = 20;

    public static readonly IReadOnlyDictionary<string, string> ContentTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
        [".heic"] = "image/heic",
        [".pdf"] = "application/pdf",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        [".txt"] = "text/plain",
        [".csv"] = "text/csv",
    };

    public static string AllowedList => "jpg, jpeg, png, heic, pdf, docx, xlsx, pptx, txt, csv";

    public static bool IsAllowedExtension(string fileName) =>
        ContentTypes.ContainsKey(Path.GetExtension(fileName));

    /// <summary>True if the file's bytes match what its extension claims.</summary>
    public static bool ContentMatches(string extension, Stream content)
    {
        content.Position = 0;
        var head = new byte[8192];
        var read = content.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        var bytes = head.AsSpan(0, read);
        content.Position = 0;

        switch (extension.ToLowerInvariant())
        {
            case ".jpg" or ".jpeg":
                return bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]);
            case ".png":
                return bytes.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
            case ".pdf":
                return bytes.StartsWith("%PDF-"u8);
            case ".heic":
                if (read < 12 || !bytes[4..8].SequenceEqual("ftyp"u8)) return false;
                var brand = Encoding.ASCII.GetString(bytes[8..12]);
                return brand is "heic" or "heix" or "heim" or "heis" or "hevc" or "hevx" or "mif1" or "msf1";
            case ".docx":
                return IsOfficeZip(content, "word/");
            case ".xlsx":
                return IsOfficeZip(content, "xl/");
            case ".pptx":
                return IsOfficeZip(content, "ppt/");
            case ".txt" or ".csv":
                return IsUtf8Text(bytes, complete: read < head.Length);
            default:
                return false;
        }
    }

    private static bool IsOfficeZip(Stream content, string folder)
    {
        try
        {
            content.Position = 0;
            Span<byte> sig = stackalloc byte[4];
            if (content.ReadAtLeast(sig, 4, throwOnEndOfStream: false) < 4 || !sig.SequenceEqual("PK\x03\x04"u8)) return false;
            content.Position = 0;

            using var zip = new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true);
            return zip.GetEntry("[Content_Types].xml") is not null
                && zip.Entries.Any(e => e.FullName.StartsWith(folder, StringComparison.Ordinal));
        }
        catch (InvalidDataException)
        {
            return false;
        }
        finally
        {
            content.Position = 0;
        }
    }

    /// <summary>Valid UTF-8 with no NUL bytes in the first 8 KB.</summary>
    private static bool IsUtf8Text(ReadOnlySpan<byte> bytes, bool complete)
    {
        if (bytes.Contains((byte)0)) return false;
        try
        {
            var decoder = new UTF8Encoding(false, throwOnInvalidBytes: true).GetDecoder();
            var chars = new char[bytes.Length];
            // When the file is longer than 8 KB the last character may be cut; flush only if we read it all.
            decoder.GetChars(bytes, chars, flush: complete);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }
}
