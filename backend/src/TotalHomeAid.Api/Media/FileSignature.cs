namespace TotalHomeAid.Api.Media;

/// <summary>Checks a file's first bytes match its declared type, so a renamed file can't pose as an image.</summary>
public static class FileSignature
{
    public static async Task<bool> MatchesAsync(IFormFile file, string contentType, CancellationToken ct)
    {
        var header = new byte[16];
        await using var stream = file.OpenReadStream();
        var read = await stream.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, ct);
        if (read < 12) return false;

        return contentType.ToLowerInvariant() switch
        {
            "image/jpeg" => header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF,
            "image/png" => header[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }),
            "image/webp" => Ascii(header, 0, "RIFF") && Ascii(header, 8, "WEBP"),
            // HEIC, MP4 and MOV are all ISO base media files with an "ftyp" box at offset 4.
            "image/heic" or "image/heif" or "video/mp4" or "video/quicktime" => Ascii(header, 4, "ftyp"),
            _ => false,
        };
    }

    private static bool Ascii(byte[] bytes, int offset, string text) =>
        System.Text.Encoding.ASCII.GetString(bytes, offset, text.Length) == text;
}
