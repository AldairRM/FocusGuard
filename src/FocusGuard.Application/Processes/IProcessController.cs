namespace FocusGuard.Application.Processes;

/// <summary>Consulta e encerramento de processos do sistema operacional.</summary>
public interface IProcessController
{
    /// <summary>Lista processos em execução (somente ID e nome, operação barata).</summary>
    IReadOnlyList<RunningProcess> GetRunningProcesses();

    /// <summary>Caminho completo do executável do processo, ou <c>null</c> se não puder ser lido.</summary>
    string? TryGetExecutablePath(int processId);

    /// <summary>
    /// Encerra o processo somente se, no momento do encerramento, o caminho do executável
    /// for igual a <paramref name="expectedExecutablePath"/> (protege contra reutilização de PID).
    /// </summary>
    TerminationResult TryTerminate(int processId, string expectedExecutablePath);

    /// <summary>
    /// Processos do usuário com caminho legível, para o cadastro por "programas em execução".
    /// Mais caro que <see cref="GetRunningProcesses"/>; não usar no laço de bloqueio.
    /// </summary>
    IReadOnlyList<RunningApplication> GetRunningApplications();
}

/// <param name="ProcessName">Nome sem extensão, como em <c>Process.ProcessName</c>.</param>
public readonly record struct RunningProcess(int ProcessId, string ProcessName);

/// <param name="HasVisibleWindow">Possui janela visível de nível superior (provável programa interativo).</param>
public sealed record RunningApplication(int ProcessId, string ExecutablePath, bool HasVisibleWindow);

public enum TerminationResult
{
    Terminated,

    /// <summary>O processo já tinha saído.</summary>
    NotFound,

    /// <summary>O PID agora pertence a outro executável; nada foi encerrado.</summary>
    IdentityMismatch,

    /// <summary>Sem permissão (por exemplo, processo elevado).</summary>
    AccessDenied,

    /// <summary>Recusado por proteção (próprio processo ou processo crítico).</summary>
    Protected,

    Failed,
}
