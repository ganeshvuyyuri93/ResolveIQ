using System.Text;

namespace ResolveIQ.Application.Logs;

public static class LogFileValidator
{
    public const long MaxBytes = 1024 * 1024;
    private static readonly string[] AllowedExtensions = [".log", ".txt"];

    /// <summary>Validates an uploaded log and decodes it as strict UTF-8. Rejects binary, oversized and unsupported files.</summary>
    public static (bool Ok, string? Text, string? Error) Validate(string? fileName, ReadOnlySpan<byte> content)
    {
        var ext = Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant();
        if (!AllowedExtensions.Contains(ext))
            return (false, null, "Only .log and .txt files are supported.");
        if (content.Length == 0)
            return (false, null, "The uploaded file is empty.");
        if (content.Length > MaxBytes)
            return (false, null, "The uploaded file exceeds the 1 MiB limit.");
        if (content.IndexOf((byte)0) >= 0)
            return (false, null, "The uploaded file appears to be binary.");

        var bytes = content;
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) bytes = bytes[3..];
        string text;
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return (false, null, "The uploaded file is not valid UTF-8 text.");
        }

        var control = text.Count(c => char.IsControl(c) && c is not '\n' and not '\r' and not '\t' and not '\x1B');
        if (text.Length > 0 && control > text.Length / 20)
            return (false, null, "The uploaded file appears to be binary.");
        return (true, text, null);
    }

    public static string? ValidatePastedText(string? text) =>
        text is not null && Encoding.UTF8.GetByteCount(text) > MaxBytes ? "Log text exceeds the 1 MiB limit." : null;
}
