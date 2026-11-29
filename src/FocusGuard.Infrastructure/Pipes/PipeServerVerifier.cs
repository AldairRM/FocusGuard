using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace FocusGuard.Infrastructure.Pipes;

/// <summary>
/// Confere, do lado do cliente, quem está do outro lado do pipe: o processo do serviço FocusGuard
/// (registrado no SCM, o que exige administrador) ou um processo do próprio usuário (motor em modo
/// console, durante o desenvolvimento). Impede que outro usuário crie um pipe com o mesmo nome e
/// receba comandos ou senhas do painel.
/// </summary>
public static class PipeServerVerifier
{
    public const string ServiceName = "FocusGuard";

    /// <param name="isDefaultPipe">
    /// Pipe com o nome padrão: com o serviço instalado, só ele é aceito, e um motor em modo console
    /// do usuário não pode se passar pela proteção (por exemplo, enquanto o serviço reinicia). Nomes
    /// trocados por variável de ambiente (testes, desenvolvimento) aceitam o próprio usuário.
    /// </param>
    public static bool IsTrusted(NamedPipeClientStream pipe, bool isDefaultPipe, out string reason)
    {
        ArgumentNullException.ThrowIfNull(pipe);

        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var serverProcessId))
        {
            reason = $"não foi possível identificar o processo do servidor ({new Win32Exception().Message})";
            return false;
        }

        if (isDefaultPipe && QueryService(ServiceName, out var serviceProcessId))
        {
            if (serviceProcessId == serverProcessId)
            {
                reason = "serviço FocusGuard";
                return true;
            }

            reason = $"o processo {serverProcessId} não é o serviço FocusGuard";
            return false;
        }

        if (IsOwnedByCurrentUser(serverProcessId))
        {
            reason = "motor do usuário atual (modo console)";
            return true;
        }

        reason = $"o processo {serverProcessId} não é o serviço FocusGuard nem pertence ao usuário atual";
        return false;
    }

    /// <summary>
    /// Verdadeiro se o serviço está instalado; <paramref name="processId"/> é o PID dele se estiver
    /// em execução (0 caso contrário).
    /// </summary>
    public static bool QueryService(string serviceName, out uint processId)
    {
        processId = 0;
        using var manager = OpenSCManager(null, null, ScManagerConnect);
        if (manager.IsInvalid)
        {
            return false;
        }

        using var service = OpenService(manager, serviceName, ServiceQueryStatus);
        if (service.IsInvalid)
        {
            // Não instalado (ou sem permissão de consulta, o que não ocorre com o padrão do Windows).
            return false;
        }

        var buffer = new byte[Marshal.SizeOf<ServiceStatusProcess>()];
        if (QueryServiceStatusEx(service, ScStatusProcessInfo, buffer, buffer.Length, out _))
        {
            var status = MemoryMarshal.Read<ServiceStatusProcess>(buffer);
            processId = status.CurrentState == ServiceRunning ? status.ProcessId : 0;
        }

        return true;
    }

    private static bool IsOwnedByCurrentUser(uint processId)
    {
        using var process = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (process.IsInvalid || !OpenProcessToken(process, TokenQuery, out var token))
        {
            return false;
        }

        using (token)
        using (var identity = new WindowsIdentity(token.DangerousGetHandle()))
        {
            return identity.User is { } owner && owner == PipeAccess.CurrentUserSid();
        }
    }

    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const int ScStatusProcessInfo = 0;
    private const uint ServiceRunning = 0x00000004;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatusProcess
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
        public uint ProcessId;
        public uint ServiceFlags;
    }

    private sealed class SafeServiceHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
    {
        protected override bool ReleaseHandle() => CloseServiceHandle(handle);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint desiredAccess, bool inheritHandle, uint processId);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint desiredAccess, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "OpenSCManagerW")]
    private static extern SafeServiceHandle OpenSCManager(string? machineName, string? databaseName, uint desiredAccess);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "OpenServiceW")]
    private static extern SafeServiceHandle OpenService(SafeServiceHandle manager, string serviceName, uint desiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatusEx(SafeServiceHandle service, int infoLevel, [Out] byte[] buffer, int bufferSize, out int bytesNeeded);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr handle);
}
