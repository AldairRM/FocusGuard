using FocusGuard.Application.Processes;

namespace FocusGuard.UnitTests.Fakes;

/// <summary>Tabela de processos em memória. Nenhum processo real é tocado.</summary>
internal sealed class FakeProcessController : IProcessController
{
    private readonly Dictionary<int, (string Name, string? Path)> _processes = [];

    public HashSet<int> AccessDenied { get; } = [];

    public HashSet<int> WithVisibleWindow { get; } = [];

    public List<int> Terminated { get; } = [];

    public int TerminateAttempts { get; private set; }

    /// <summary>Adiciona um processo "em execução". O nome segue Process.ProcessName (sem .exe).</summary>
    public void Add(int processId, string? path, string? name = null)
    {
        name ??= Path.GetFileNameWithoutExtension(path) ?? "unknown";
        _processes[processId] = (name, path);
    }

    public bool IsRunning(int processId) => _processes.ContainsKey(processId);

    public IReadOnlyList<RunningProcess> GetRunningProcesses() =>
        [.. _processes.Select(p => new RunningProcess(p.Key, p.Value.Name))];

    public IReadOnlyList<RunningApplication> GetRunningApplications() =>
        [.. _processes.Where(p => p.Value.Path is not null).Select(p => new RunningApplication(p.Key, p.Value.Path!, WithVisibleWindow.Contains(p.Key)))];

    public string? TryGetExecutablePath(int processId) =>
        _processes.TryGetValue(processId, out var p) ? p.Path : null;

    public TerminationResult TryTerminate(int processId, string expectedExecutablePath)
    {
        TerminateAttempts++;
        if (!_processes.TryGetValue(processId, out var process))
        {
            return TerminationResult.NotFound;
        }

        if (!string.Equals(process.Path, expectedExecutablePath, StringComparison.OrdinalIgnoreCase))
        {
            return TerminationResult.IdentityMismatch;
        }

        if (AccessDenied.Contains(processId))
        {
            return TerminationResult.AccessDenied;
        }

        _processes.Remove(processId);
        Terminated.Add(processId);
        return TerminationResult.Terminated;
    }
}
