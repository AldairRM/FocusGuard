using System.Management;
using System.Runtime.InteropServices;
using FocusGuard.Application.Processes;
using Microsoft.Extensions.Logging;

namespace FocusGuard.Infrastructure.Windows;

/// <summary>
/// Monitor de criação de processos via WMI.
/// <list type="number">
/// <item><c>Win32_ProcessStartTrace</c>: baseado em eventos do kernel, sem polling, mas exige
/// administrador — será o caminho normal no Windows Service (Etapa 4).</item>
/// <item><c>__InstanceCreationEvent WITHIN 1</c>: funciona sem elevação; o provedor WMI verifica
/// a cada 1 s, então um processo bloqueado pode ficar aberto por até ~1–2 s.</item>
/// </list>
/// Se nenhum funcionar, <see cref="Start"/> lança <see cref="ProcessMonitorUnavailableException"/>
/// e o motor passa a usar varredura periódica.
/// </summary>
public sealed class WmiProcessMonitor(ILogger<WmiProcessMonitor> logger) : IProcessMonitor
{
    private const string TraceQuery = "SELECT ProcessID, ProcessName FROM Win32_ProcessStartTrace";
    private const string InstanceCreationQuery =
        "SELECT * FROM __InstanceCreationEvent WITHIN 1 WHERE TargetInstance ISA 'Win32_Process'";

    private readonly Lock _gate = new();
    private ManagementEventWatcher? _watcher;
    private bool _stopping;

    public event EventHandler<ProcessStartedEventArgs>? ProcessStarted;

    public event EventHandler<ProcessMonitorFaultedEventArgs>? Faulted;

    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _watcher is not null;
            }
        }
    }

    /// <summary>Fonte WMI em uso, para diagnóstico.</summary>
    public string? ActiveSource { get; private set; }

    public void Start()
    {
        lock (_gate)
        {
            if (_watcher is not null)
            {
                return;
            }

            _stopping = false;
            Exception? lastError = null;

            foreach (var (name, query, handler) in Sources())
            {
                // EventQuery aceita a consulta WQL completa; WqlEventQuery(string) a trataria como nome de classe.
                var watcher = new ManagementEventWatcher(new ManagementScope(@"\\.\root\CIMV2"), new EventQuery(query));
                watcher.EventArrived += handler;
                watcher.Stopped += OnStopped;
                try
                {
                    watcher.Start();
                    _watcher = watcher;
                    ActiveSource = name;
                    logger.LogInformation("Monitor WMI iniciado usando {Source}.", name);
                    return;
                }
                catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
                {
                    lastError = ex;
                    logger.LogDebug(ex, "Fonte WMI {Source} indisponível.", name);
                    watcher.EventArrived -= handler;
                    watcher.Stopped -= OnStopped;
                    watcher.Dispose();
                }
            }

            throw new ProcessMonitorUnavailableException("Nenhuma fonte WMI de criação de processos está disponível.", lastError);
        }
    }

    public void Stop()
    {
        ManagementEventWatcher? watcher;
        lock (_gate)
        {
            watcher = _watcher;
            _watcher = null;
            _stopping = true;
            ActiveSource = null;
        }

        if (watcher is null)
        {
            return;
        }

        try
        {
            watcher.Stop();
        }
        catch (Exception ex) when (ex is ManagementException or COMException)
        {
            logger.LogDebug(ex, "Erro ao parar o monitor WMI.");
        }
        finally
        {
            watcher.Dispose();
        }
    }

    public void Dispose() => Stop();

    private IEnumerable<(string Name, string Query, EventArrivedEventHandler Handler)> Sources()
    {
        yield return ("Win32_ProcessStartTrace", TraceQuery, OnTraceEvent);
        yield return ("__InstanceCreationEvent", InstanceCreationQuery, OnInstanceCreationEvent);
    }

    private void OnTraceEvent(object sender, EventArrivedEventArgs e)
    {
        try
        {
            var processId = Convert.ToInt32(e.NewEvent["ProcessID"], System.Globalization.CultureInfo.InvariantCulture);
            var name = e.NewEvent["ProcessName"] as string;
            ProcessStarted?.Invoke(this, new ProcessStartedEventArgs(processId, name, executablePath: null));
        }
        catch (Exception ex) when (ex is ManagementException or InvalidCastException or OverflowException)
        {
            logger.LogDebug(ex, "Evento WMI de trace ignorado.");
        }
    }

    private void OnInstanceCreationEvent(object sender, EventArrivedEventArgs e)
    {
        try
        {
            using var target = (ManagementBaseObject)e.NewEvent["TargetInstance"];
            var processId = Convert.ToInt32(target["ProcessId"], System.Globalization.CultureInfo.InvariantCulture);
            var name = target["Name"] as string;
            var path = target["ExecutablePath"] as string;
            ProcessStarted?.Invoke(this, new ProcessStartedEventArgs(processId, name, path));
        }
        catch (Exception ex) when (ex is ManagementException or InvalidCastException or OverflowException)
        {
            logger.LogDebug(ex, "Evento WMI de criação ignorado.");
        }
    }

    private void OnStopped(object sender, StoppedEventArgs e)
    {
        bool unexpected;
        lock (_gate)
        {
            unexpected = !_stopping && ReferenceEquals(sender, _watcher);
            if (unexpected)
            {
                _watcher = null;
                ActiveSource = null;
            }
        }

        if (unexpected)
        {
            logger.LogWarning("Monitor WMI parou inesperadamente: {Status}.", e.Status);
            Faulted?.Invoke(this, new ProcessMonitorFaultedEventArgs(null));
        }
    }
}
