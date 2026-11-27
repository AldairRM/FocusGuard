namespace FocusGuard.Application.Processes;

/// <summary>Fonte de eventos de criação de processos (WMI no Windows, fake nos testes).</summary>
public interface IProcessMonitor : IDisposable
{
    /// <summary>Disparado em thread de segundo plano para cada processo criado.</summary>
    event EventHandler<ProcessStartedEventArgs>? ProcessStarted;

    /// <summary>Disparado quando o monitor deixa de funcionar depois de iniciado.</summary>
    event EventHandler<ProcessMonitorFaultedEventArgs>? Faulted;

    bool IsRunning { get; }

    /// <summary>Inicia a escuta. Lança <see cref="ProcessMonitorUnavailableException"/> se não for possível.</summary>
    void Start();

    void Stop();
}

public sealed class ProcessStartedEventArgs(int processId, string? processName, string? executablePath) : EventArgs
{
    public int ProcessId { get; } = processId;

    /// <summary>Nome informado pela fonte, por exemplo <c>steam.exe</c>.</summary>
    public string? ProcessName { get; } = processName;

    /// <summary>Caminho informado pela fonte; pode ser nulo (processos elevados, eventos de trace).</summary>
    public string? ExecutablePath { get; } = executablePath;
}

public sealed class ProcessMonitorFaultedEventArgs(Exception? error) : EventArgs
{
    public Exception? Error { get; } = error;
}

public sealed class ProcessMonitorUnavailableException(string message, Exception? innerException = null)
    : Exception(message, innerException);
