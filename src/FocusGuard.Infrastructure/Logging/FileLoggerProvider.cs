using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;

namespace FocusGuard.Infrastructure.Logging;

public sealed class FileLoggerOptions
{
    public required string Directory { get; init; }

    public string FileName { get; init; } = "focusguard.log";

    /// <summary>Ao ultrapassar este tamanho, o arquivo é rotacionado (focusguard.1.log, .2.log…).</summary>
    public long MaxFileSizeBytes { get; init; } = 1024 * 1024;

    /// <summary>Arquivos antigos mantidos além do atual.</summary>
    public int MaxRetainedFiles { get; init; } = 5;

    public LogLevel MinimumLevel { get; init; } = LogLevel.Information;
}

/// <summary>
/// Log local em arquivo com rotação por tamanho. Falhas de escrita são ignoradas: o log nunca
/// derruba o aplicativo. Não registre senhas, textos de desbloqueio ou URLs sensíveis.
/// </summary>
[ProviderAlias("File")]
public sealed class FileLoggerProvider : ILoggerProvider
{
    private readonly FileLoggerOptions _options;
    private readonly Lock _gate = new();
    private readonly string _path;
    private StreamWriter? _writer;
    private bool _disposed;

    public FileLoggerProvider(FileLoggerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _path = Path.Combine(options.Directory, options.FileName);
    }

    public string FilePath => _path;

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    internal bool IsEnabled(LogLevel level) => level != LogLevel.None && level >= _options.MinimumLevel;

    internal void Write(LogLevel level, string category, string message, Exception? exception)
    {
        var line = new StringBuilder()
            .Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture))
            .Append(" [").Append(LevelName(level)).Append("] ")
            .Append(ShortCategory(category)).Append(": ")
            .Append(message);
        if (exception is not null)
        {
            line.AppendLine().Append(exception);
        }

        var text = line.AppendLine().ToString();

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                var writer = EnsureWriter();
                if (writer.BaseStream.Length + Encoding.UTF8.GetByteCount(text) > _options.MaxFileSizeBytes && writer.BaseStream.Length > 0)
                {
                    Rotate();
                    writer = EnsureWriter();
                }

                writer.Write(text);
                writer.Flush();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                CloseWriter();
            }
        }
    }

    // Chamado sob _gate.
    private StreamWriter EnsureWriter()
    {
        if (_writer is null)
        {
            System.IO.Directory.CreateDirectory(_options.Directory);
            var stream = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            _writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        return _writer;
    }

    // Chamado sob _gate. focusguard.log → focusguard.1.log → … → descartado após MaxRetainedFiles.
    private void Rotate()
    {
        CloseWriter();

        var name = Path.GetFileNameWithoutExtension(_options.FileName);
        var extension = Path.GetExtension(_options.FileName);
        string Numbered(int n) => Path.Combine(_options.Directory, string.Create(CultureInfo.InvariantCulture, $"{name}.{n}{extension}"));

        var oldest = Numbered(_options.MaxRetainedFiles);
        if (File.Exists(oldest))
        {
            File.Delete(oldest);
        }

        for (var n = _options.MaxRetainedFiles - 1; n >= 1; n--)
        {
            if (File.Exists(Numbered(n)))
            {
                File.Move(Numbered(n), Numbered(n + 1));
            }
        }

        if (_options.MaxRetainedFiles >= 1)
        {
            File.Move(_path, Numbered(1));
        }
        else
        {
            File.Delete(_path);
        }
    }

    private void CloseWriter()
    {
        try
        {
            _writer?.Dispose();
        }
        catch (IOException)
        {
        }

        _writer = null;
    }

    private static string LevelName(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRC",
        LogLevel.Debug => "DBG",
        LogLevel.Information => "INF",
        LogLevel.Warning => "WRN",
        LogLevel.Error => "ERR",
        LogLevel.Critical => "CRT",
        _ => "???",
    };

    private static string ShortCategory(string category)
    {
        var index = category.LastIndexOf('.');
        return index >= 0 ? category[(index + 1)..] : category;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            CloseWriter();
        }
    }

    private sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => provider.IsEnabled(logLevel);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            if (IsEnabled(logLevel))
            {
                provider.Write(logLevel, category, formatter(state, exception), exception);
            }
        }
    }
}
