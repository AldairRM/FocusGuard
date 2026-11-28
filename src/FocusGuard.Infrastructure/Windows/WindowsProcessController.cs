using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using FocusGuard.Application.Processes;
using FocusGuard.Domain.Applications;
using Microsoft.Extensions.Logging;

namespace FocusGuard.Infrastructure.Windows;

/// <summary>
/// Consulta e encerramento de processos via Win32. O encerramento abre um único handle com
/// PROCESS_TERMINATE | PROCESS_QUERY_LIMITED_INFORMATION e confirma o caminho do executável
/// nesse mesmo handle antes de chamar TerminateProcess: um PID reutilizado nunca é encerrado.
/// </summary>
public sealed class WindowsProcessController(ILogger<WindowsProcessController> logger) : IProcessController
{
    // Código de saída usado para processos encerrados pelo FocusGuard (ajuda no diagnóstico).
    private const uint FocusGuardExitCode = 0xF0C5;

    private static readonly HashSet<int> NeverTerminate = [0, 4, Environment.ProcessId];

    public IReadOnlyList<RunningProcess> GetRunningProcesses()
    {
        var processes = Process.GetProcesses();
        var result = new List<RunningProcess>(processes.Length);
        foreach (var process in processes)
        {
            using (process)
            {
                try
                {
                    result.Add(new RunningProcess(process.Id, process.ProcessName));
                }
                catch (InvalidOperationException)
                {
                    // O processo saiu durante a enumeração.
                }
            }
        }

        return result;
    }

    public IReadOnlyList<RunningApplication> GetRunningApplications()
    {
        var windowed = NativeMethods.GetProcessIdsWithVisibleWindows();
        var result = new List<RunningApplication>();
        foreach (var process in GetRunningProcesses())
        {
            // Processos de outros usuários ou elevados não expõem o caminho; ficam de fora.
            var path = TryGetExecutablePath(process.ProcessId);
            if (path is not null)
            {
                result.Add(new RunningApplication(process.ProcessId, path, windowed.Contains(process.ProcessId)));
            }
        }

        return result;
    }

    public string? TryGetExecutablePath(int processId)
    {
        if (processId <= 4)
        {
            return null;
        }

        using var handle = NativeMethods.OpenProcess(NativeMethods.ProcessQueryLimitedInformation, false, processId);
        return handle.IsInvalid ? null : NativeMethods.QueryImagePath(handle);
    }

    public TerminationResult TryTerminate(int processId, string expectedExecutablePath)
    {
        if (NeverTerminate.Contains(processId))
        {
            return TerminationResult.Protected;
        }

        if (!ExecutablePath.TryCreate(expectedExecutablePath, out var expected))
        {
            return TerminationResult.IdentityMismatch;
        }

        using var handle = NativeMethods.OpenProcess(
            NativeMethods.ProcessTerminate | NativeMethods.ProcessQueryLimitedInformation | NativeMethods.Synchronize,
            false,
            processId);

        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            return error switch
            {
                NativeMethods.ErrorInvalidParameter => TerminationResult.NotFound,
                NativeMethods.ErrorAccessDenied => TerminationResult.AccessDenied,
                _ => LogFailure(processId, error),
            };
        }

        if (NativeMethods.GetExitCodeProcess(handle, out var exitCode) && exitCode != NativeMethods.StillActive)
        {
            return TerminationResult.NotFound;
        }

        if (!ExecutablePath.TryCreate(NativeMethods.QueryImagePath(handle), out var actual) || actual != expected)
        {
            return TerminationResult.IdentityMismatch;
        }

        if (!NativeMethods.TerminateProcess(handle, FocusGuardExitCode))
        {
            var error = Marshal.GetLastPInvokeError();
            // TerminateProcess falha com acesso negado se o processo já está terminando.
            if (NativeMethods.GetExitCodeProcess(handle, out exitCode) && exitCode != NativeMethods.StillActive)
            {
                return TerminationResult.NotFound;
            }

            return error == NativeMethods.ErrorAccessDenied ? TerminationResult.AccessDenied : LogFailure(processId, error);
        }

        // Espera curta e limitada para que o chamador observe o processo já encerrado. Se expirar,
        // o encerramento já foi solicitado ao kernel e conclui de forma assíncrona.
        _ = NativeMethods.WaitForSingleObject(handle, 500);
        return TerminationResult.Terminated;
    }

    private TerminationResult LogFailure(int processId, int error)
    {
        logger.LogWarning("Falha Win32 ao encerrar o processo {ProcessId}: {Error}.", processId, new Win32Exception(error).Message);
        return TerminationResult.Failed;
    }
}
