using FocusGuard.Application.Processes;

namespace FocusGuard.UnitTests.Fakes;

internal sealed class FakeProcessMonitor : IProcessMonitor
{
    public event EventHandler<ProcessStartedEventArgs>? ProcessStarted;

    public event EventHandler<ProcessMonitorFaultedEventArgs>? Faulted;

    public bool IsRunning { get; private set; }

    public bool Unavailable { get; set; }

    /// <summary>Exceção inesperada (não documentada) lançada por Start.</summary>
    public Exception? StartException { get; set; }

    public int StartCount { get; private set; }

    public void Start()
    {
        StartCount++;
        if (Unavailable)
        {
            throw new ProcessMonitorUnavailableException("WMI indisponível (fake).");
        }

        if (StartException is not null)
        {
            throw StartException;
        }

        IsRunning = true;
    }

    public void Stop() => IsRunning = false;

    public void Dispose() => Stop();

    /// <summary>Simula um evento de criação. Ignorado se o monitor não estiver rodando, como no WMI real.</summary>
    public void RaiseStarted(int processId, string? name, string? path)
    {
        if (IsRunning)
        {
            ProcessStarted?.Invoke(this, new ProcessStartedEventArgs(processId, name, path));
        }
    }

    public void RaiseFault()
    {
        IsRunning = false;
        Faulted?.Invoke(this, new ProcessMonitorFaultedEventArgs(new InvalidOperationException("falha simulada")));
    }
}
