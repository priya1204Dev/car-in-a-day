using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CarInADay.Infrastructure.Logging;

/// <summary>
/// Writes every log entry to a daily file: {folder}/car-in-a-day-yyyy-MM-dd.log.
/// Folder: Logging:File:Path, default the repo's git-ignored logs/ folder.
/// Levels follow the normal Logging:LogLevel settings; Logging:File:LogLevel can override them for the file only.
/// Nothing secret is logged: no passwords, tokens or connection strings are ever passed to the logger.
/// </summary>
[ProviderAlias("File")]
public sealed class FileLoggerProvider : ILoggerProvider
{
    private readonly string _folder;
    private readonly object _lock = new();

    public FileLoggerProvider(string folder)
    {
        _folder = folder;
        Directory.CreateDirectory(_folder);
    }

    public string Folder => _folder;

    public string CurrentFile => Path.Combine(_folder, $"car-in-a-day-{DateTime.Now:yyyy-MM-dd}.log");

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public void Dispose() { }

    internal void Write(string line)
    {
        lock (_lock)
        {
            File.AppendAllText(CurrentFile, line, Encoding.UTF8);
        }
    }

    private sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;

            var line = new StringBuilder()
                .Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
                .Append(' ').Append(Short(logLevel))
                .Append(' ').Append(category)
                .Append(": ").Append(formatter(state, exception))
                .AppendLine();
            if (exception is not null) line.AppendLine(exception.ToString());

            try { provider.Write(line.ToString()); }
            catch (IOException) { /* never let logging break the app */ }
        }

        private static string Short(LogLevel level) => level switch
        {
            LogLevel.Trace => "TRCE",
            LogLevel.Debug => "DBUG",
            LogLevel.Information => "INFO",
            LogLevel.Warning => "WARN",
            LogLevel.Error => "FAIL",
            LogLevel.Critical => "CRIT",
            _ => "????",
        };
    }
}

public static class FileLoggingSetup
{
    /// <summary>
    /// Log folder: Logging:File:Path if set (relative paths start at <paramref name="contentRoot"/>);
    /// otherwise the repo's logs/ folder (found by walking up to CarInADay.sln), which is git-ignored;
    /// otherwise %LOCALAPPDATA%/CarInADay/logs.
    /// </summary>
    public static ILoggingBuilder AddCarFileLog(this ILoggingBuilder logging, IConfiguration config, string contentRoot)
    {
        var folder = config["Logging:File:Path"] is { Length: > 0 } path
            ? Path.GetFullPath(path, contentRoot)
            : RepoLogs(contentRoot) ?? Path.Combine(DataSetup.DefaultDataFolder, "logs");
        logging.Services.AddSingleton<ILoggerProvider>(new FileLoggerProvider(folder));
        return logging;
    }

    private static string? RepoLogs(string start)
    {
        for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CarInADay.sln")))
                return Path.Combine(dir.FullName, "logs");
        }
        return null;
    }
}
