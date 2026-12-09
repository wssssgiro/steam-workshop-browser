using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using SteamWorkshopBrowser.Helpers;
using SteamWorkshopBrowser.Models;

namespace SteamWorkshopBrowser.Services;

public sealed class LogService : IDisposable
{
    private readonly object _fileLock = new();
    private readonly System.Windows.Threading.Dispatcher? _dispatcher;
    private const int MaxEntries = 5000;
    private StreamWriter? _writer;
    private DateOnly _writerDate;

    public LogService(AppPaths paths)
    {
        LogFilePath = paths.TodayLogFile;
        _dispatcher = System.Windows.Application.Current?.Dispatcher;
        OpenWriterForToday();
    }

    private string FilePathFor(DateOnly date)
        => Path.Combine(
            Path.GetDirectoryName(LogFilePath) ?? string.Empty,
            $"app-{date:yyyyMMdd}.log");

    /// <summary>Открывает (или переоткрывает) writer для файла текущего дня. Вызывается под _fileLock.</summary>
    private void OpenWriterForToday()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        if (_writer is not null && _writerDate == today)
        {
            return;
        }

        try
        {
            _writer?.Dispose();
            _writer = null;
            var path = FilePathFor(today);
            _writer = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), Encoding.UTF8)
            {
                AutoFlush = true
            };
            _writerDate = today;
            LogFilePath = path;
        }
        catch
        {
            // Лог не должен ронять приложение.
            _writer = null;
        }
    }

    public ObservableCollection<LogEntry> Entries { get; } = new();
    public string LogFilePath { get; private set; }

    public event Action<LogEntry>? EntryAdded;

    public void Debug(string message) => Write(LogLevel.Debug, message);
    public void Info(string message) => Write(LogLevel.Info, message);
    public void Warn(string message) => Write(LogLevel.Warning, message);

    public void Error(string message, Exception? exception = null)
        => Write(LogLevel.Error, exception is null ? message : $"{message}: {exception.GetType().Name}: {exception.Message}");

    public void Write(LogLevel level, string message)
    {
        var entry = new LogEntry
        {
            Level = level,
            Message = FileSystemHelpers.NormalizeForLog(message)
        };

        lock (_fileLock)
        {
            OpenWriterForToday();
            try
            {
                _writer?.WriteLine(entry.Line);
            }
            catch
            {
                // Лог не должен ронять приложение.
            }
        }

        void AddEntry()
        {
            Entries.Add(entry);
            while (Entries.Count > MaxEntries)
            {
                Entries.RemoveAt(0);
            }

            EntryAdded?.Invoke(entry);
        }

        if (_dispatcher is null || _dispatcher.CheckAccess())
        {
            AddEntry();
        }
        else
        {
            _dispatcher.BeginInvoke(AddEntry);
        }
    }

    public void Dispose()
    {
        lock (_fileLock)
        {
            _writer?.Dispose();
        }
    }
}
