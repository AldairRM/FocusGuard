namespace FocusGuard.Desktop.Services;

/// <summary>
/// Garante uma única instância por sessão de usuário (e por motor: com o pipe trocado por variável
/// de ambiente, em testes, o painel é outro). Uma segunda execução apenas sinaliza a primeira para
/// mostrar o painel e encerra.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private static readonly string Suffix =
        Environment.GetEnvironmentVariable(Application.Control.ControlProtocol.PipeNameVariable) is { Length: > 0 } pipe ? "." + pipe : "";

    private static readonly string MutexName = @"Local\FocusGuard.Desktop.Instance" + Suffix;
    private static readonly string ActivationEventName = @"Local\FocusGuard.Desktop.Activate" + Suffix;

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activation;
    private readonly RegisteredWaitHandle _registration;

    private SingleInstance(Mutex mutex)
    {
        _mutex = mutex;
        _activation = new EventWaitHandle(false, EventResetMode.AutoReset, ActivationEventName);
        _registration = ThreadPool.RegisterWaitForSingleObject(
            _activation, (_, _) => ActivationRequested?.Invoke(this, EventArgs.Empty), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <summary>Outra execução pediu para mostrar o painel. Disparado fora da thread de UI.</summary>
    public event EventHandler? ActivationRequested;

    public static SingleInstance? TryAcquire()
    {
        var mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        if (createdNew)
        {
            return new SingleInstance(mutex);
        }

        mutex.Dispose();
        try
        {
            using var activation = EventWaitHandle.OpenExisting(ActivationEventName);
            activation.Set();
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            // A outra instância ainda está iniciando.
        }

        return null;
    }

    public void Dispose()
    {
        _registration.Unregister(null);
        _activation.Dispose();
        _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}
