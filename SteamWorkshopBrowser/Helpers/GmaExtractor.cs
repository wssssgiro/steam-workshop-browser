using System.IO;
using System.Text;

namespace SteamWorkshopBrowser.Helpers;

/// <summary>
/// Чистая реализация распаковщика Garry's Mod Addon (.gma / .bin).
/// Формат GMA — открытый бинарный несжатый контейнер со структурой:
/// [Header: GMAD + meta] -> [File Table: entries ending in 0] -> [Raw File Streams].
/// </summary>
public static class GmaExtractor
{
    private static readonly byte[] GmaMagic = { (byte)'G', (byte)'M', (byte)'A', (byte)'D' };

    /// <summary>
    /// Проверяет, является ли файл архивом GMA (включая переименованные .bin от Steam Workshop).
    /// </summary>
    public static bool IsGmaFile(string filePath)
    {
        try
        {
            if (!File.Exists(filePath))
            {
                return false;
            }

            using var stream = File.OpenRead(filePath);
            if (stream.Length < 22)
            {
                return false;
            }

            Span<byte> magic = stackalloc byte[4];
            if (stream.Read(magic) != 4)
            {
                return false;
            }

            return magic[0] == GmaMagic[0] &&
                   magic[1] == GmaMagic[1] &&
                   magic[2] == GmaMagic[2] &&
                   magic[3] == GmaMagic[3];
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Распаковывает GMA архив в указанную директорию.
    /// Возвращает количество извлечённых файлов.
    /// </summary>
    public static int Extract(string gmaFilePath, string targetDirectory)
    {
        if (!IsGmaFile(gmaFilePath))
        {
            return 0;
        }

        Directory.CreateDirectory(targetDirectory);
        using var stream = File.OpenRead(gmaFilePath);
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

        // Header
        reader.ReadBytes(4); // GMAD
        var version = reader.ReadByte();
        var steamId = reader.ReadUInt64();
        var timestamp = reader.ReadUInt64();

        if (version > 1)
        {
            ReadNullTerminatedString(reader); // Required content (может быть пустым)
        }

        var addonName = ReadNullTerminatedString(reader);
        var addonDesc = ReadNullTerminatedString(reader);
        var authorName = ReadNullTerminatedString(reader);
        var addonVersion = reader.ReadInt32();

        // File table
        var files = new List<(string RelativePath, long Size)>();
        while (true)
        {
            var fileNum = reader.ReadUInt32();
            if (fileNum == 0)
            {
                break;
            }

            var relPath = ReadNullTerminatedString(reader);
            var size = reader.ReadInt64();
            var crc = reader.ReadUInt32();

            files.Add((relPath, size));
        }

        // File payloads
        var buffer = new byte[81920]; // 80 KB буфер
        var extractedCount = 0;

        foreach (var (relPath, size) in files)
        {
            var safePath = FileSystemHelpers.SafeCombine(targetDirectory, relPath);
            var dir = Path.GetDirectoryName(safePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            using var outStream = File.Create(safePath);
            var remaining = size;
            while (remaining > 0)
            {
                var toRead = (int)Math.Min(remaining, buffer.Length);
                var read = stream.Read(buffer, 0, toRead);
                if (read <= 0)
                {
                    break;
                }

                outStream.Write(buffer, 0, read);
                remaining -= read;
            }

            extractedCount++;
        }

        return extractedCount;
    }

    /// <summary>
    /// Ищет любые .gma или .bin (с сигнатурой GMAD) внутри директории и распаковывает их на месте.
    /// После успешной распаковки исходные контейнеры удаляются.
    /// </summary>
    public static bool TryExtractAllInDirectory(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return false;
        }

        var candidates = Directory.EnumerateFiles(directory, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".gma", StringComparison.OrdinalIgnoreCase) ||
                        f.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) ||
                        Path.GetFileName(f).All(char.IsDigit))
            .ToList();

        var anyExtracted = false;
        foreach (var file in candidates)
        {
            if (IsGmaFile(file))
            {
                var targetDir = Path.GetDirectoryName(file) ?? directory;
                var count = Extract(file, targetDir);
                if (count > 0)
                {
                    anyExtracted = true;
                    try
                    {
                        File.Delete(file);
                    }
                    catch
                    {
                        // Игнорируем блокировки
                    }
                }
            }
        }

        return anyExtracted;
    }

    private static string ReadNullTerminatedString(BinaryReader reader)
    {
        var bytes = new List<byte>(64);
        while (true)
        {
            var b = reader.ReadByte();
            if (b == 0)
            {
                break;
            }
            bytes.Add(b);
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }
}
