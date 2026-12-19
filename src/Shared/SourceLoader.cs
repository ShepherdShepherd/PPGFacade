using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace PPGModCompiler.Shared;

public sealed record LoadedSource(string OriginalPath, string DisplayName, string Text, string Sha256, string EncodingName);

public static class SourceLoader
{
    static SourceLoader()
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }
        catch
        {
            // GB18030 fallback is optional; UTF-8 remains supported.
        }
    }

    public static bool TryLoad(string fullPath, long maxBytes, out LoadedSource source, out string error)
    {
        source = null!;
        error = string.Empty;

        try
        {
            var info = new FileInfo(fullPath);
            if (!info.Exists)
            {
                error = "file does not exist";
                return false;
            }

            if (info.Length <= 0)
            {
                error = "file is empty";
                return false;
            }

            if (info.Length > maxBytes)
            {
                error = $"file is too large ({info.Length} bytes; limit {maxBytes})";
                return false;
            }

            byte[] bytes;
            using (var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan))
            {
                if (fs.Length > maxBytes)
                {
                    error = $"file is too large ({fs.Length} bytes; limit {maxBytes})";
                    return false;
                }

                bytes = new byte[fs.Length];
                var read = 0;
                while (read < bytes.Length)
                {
                    var n = fs.Read(bytes, read, bytes.Length - read);
                    if (n <= 0) break;
                    read += n;
                }

                if (read != bytes.Length)
                {
                    error = "file length changed while reading";
                    return false;
                }
            }

            if (Array.IndexOf(bytes, (byte)0) >= 0 && !LooksLikeUtf16(bytes))
            {
                error = "source contains a NUL character";
                return false;
            }

            var (text, encodingName) = Decode(bytes);
            if (text.IndexOf('\0') >= 0)
            {
                error = "source contains a NUL character";
                return false;
            }

            source = new LoadedSource(
                fullPath,
                Path.GetFileName(fullPath),
                text,
                Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                encodingName);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool LooksLikeUtf16(byte[] bytes)
    {
        return bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF));
    }

    private static (string Text, string EncodingName) Decode(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return (new UTF8Encoding(false, true).GetString(bytes, 3, bytes.Length - 3), "utf-8-bom");
        }

        if (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0x00 && bytes[3] == 0x00)
        {
            return (new UTF32Encoding(false, false, true).GetString(bytes, 4, bytes.Length - 4), "utf-32-le");
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return (new UnicodeEncoding(false, false, true).GetString(bytes, 2, bytes.Length - 2), "utf-16-le");
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return (new UnicodeEncoding(true, false, true).GetString(bytes, 2, bytes.Length - 2), "utf-16-be");
        }

        try
        {
            return (new UTF8Encoding(false, true).GetString(bytes), "utf-8");
        }
        catch (DecoderFallbackException)
        {
            // Legacy Chinese mods are commonly GBK/GB18030 encoded.
            try
            {
                var gb = Encoding.GetEncoding(54936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                return (gb.GetString(bytes), "gb18030");
            }
            catch
            {
                throw new InvalidDataException("source is neither valid UTF-8 nor valid GB18030");
            }
        }
    }
}
