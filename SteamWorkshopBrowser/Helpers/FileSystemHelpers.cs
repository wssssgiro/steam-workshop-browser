using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SteamWorkshopBrowser.Helpers;

public static class FileSystemHelpers
{
    private static readonly Regex InvalidFolderChars = new(@"[\\/:*?""<>|\x00-\x1F]", RegexOptions.Compiled);
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0)
        {
            return "0 Б";
        }

        string[] units = { "Б", "КБ", "МБ", "ГБ", "ТБ" };
        var value = (double)bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        var format = value >= 100 || unit == 0 ? "0" : value >= 10 ? "0.0" : "0.00";
        return value.ToString(format, CultureInfo.CurrentCulture) + " " + units[unit];
    }

    public static string SanitizeFolderName(string name, int maxLength = 80)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "unnamed_mod";
        }

        var cleaned = InvalidFolderChars.Replace(name, " ");
        cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim().TrimEnd('.', ' ');
        if (cleaned.Length > maxLength)
        {
            cleaned = cleaned[..maxLength].TrimEnd('.', ' ');
        }

        if (cleaned.Length == 0)
        {
            return "unnamed_mod";
        }

        if (ReservedNames.Contains(cleaned))
        {
            cleaned = "_" + cleaned;
        }

        return cleaned;
    }

    public static string SafeCombine(string root, string relativePath)
    {
        var normalized = relativePath.Replace('\\', '/').TrimStart('/');
        if (normalized.Length == 0)
        {
            throw new InvalidDataException("Пустое имя файла в манифесте.");
        }

        var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            if (part is "." or ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new InvalidDataException($"Небезопасный путь в манифесте: {relativePath}");
            }
        }

        var fullRoot = Path.GetFullPath(root);
        var fullPath = Path.GetFullPath(Path.Combine(fullRoot, Path.Combine(parts)));
        var rootWithSeparator = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;

        if (!fullPath.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(fullPath, fullRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Путь выходит за пределы папки назначения: {relativePath}");
        }

        return fullPath;
    }

    public static void MoveDirectoryContents(string source, string destination)
    {
        if (!Directory.Exists(source))
        {
            return;
        }

        Directory.CreateDirectory(destination);
        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, directory);
            Directory.CreateDirectory(Path.Combine(destination, relative));
        }

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            var target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(file, target, true);
        }

        TryDeleteDirectory(source);
    }

    public static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch
        {
            // Папку мог держать Steam/антивирус — не считаем это фатальной ошибкой.
        }
    }

    public static bool IsDiskFull(Exception exception)
    {
        const int ErrorDiskFull = 112;
        const int ErrorHandleDiskFull = 39;
        var hr = exception.HResult & 0xFFFF;
        return hr is ErrorDiskFull or ErrorHandleDiskFull ||
               exception.Message.Contains("not enough space", StringComparison.OrdinalIgnoreCase) ||
               exception.Message.Contains("недостаточно места", StringComparison.OrdinalIgnoreCase) ||
               exception.Message.Contains("disk full", StringComparison.OrdinalIgnoreCase);
    }

    public static uint Adler32(ReadOnlySpan<byte> data)
    {
        const uint modAdler = 65521;
        uint a = 1, b = 0;
        foreach (var value in data)
        {
            a = (a + value) % modAdler;
            b = (b + a) % modAdler;
        }

        return (b << 16) | a;
    }

    public static string Shorten(string text, int max = 120)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= max)
        {
            return text;
        }

        return text[..Math.Max(0, max - 1)] + "…";
    }

    public static string NormalizeForLog(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            builder.Append(c is '\r' or '\n' or '\t' ? ' ' : c);
        }

        return builder.ToString();
    }
}
