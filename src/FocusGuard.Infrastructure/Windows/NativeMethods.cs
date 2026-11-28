using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FocusGuard.Infrastructure.Windows;

internal static class NativeMethods
{
    public const uint ProcessTerminate = 0x0001;
    public const uint ProcessQueryLimitedInformation = 0x1000;
    public const uint Synchronize = 0x00100000;
    public const uint StillActive = 259;

    public const int ErrorAccessDenied = 5;
    public const int ErrorInvalidParameter = 87;
    private const int ErrorInsufficientBuffer = 122;

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern SafeProcessHandle OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, [Out] char[] exeName, ref int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "GetLongPathNameW")]
    private static extern uint GetLongPathName(string shortPath, [Out] char[] longPath, uint bufferLength);

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);

    [DllImport("user32.dll", EntryPoint = "GetWindowTextLengthW")]
    private static extern int GetWindowTextLength(IntPtr window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);

    private const uint GwOwner = 4;

    /// <summary>PIDs com janela de nível superior visível, com título e sem dono (janelas "de aplicativo").</summary>
    public static HashSet<int> GetProcessIdsWithVisibleWindows()
    {
        var result = new HashSet<int>();
        EnumWindowsProc callback = (window, parameter) =>
        {
            if (IsWindowVisible(window) && GetWindow(window, GwOwner) == IntPtr.Zero && GetWindowTextLength(window) > 0
                && GetWindowThreadProcessId(window, out var processId) != 0)
            {
                result.Add(processId);
            }

            return true;
        };

        _ = EnumWindows(callback, IntPtr.Zero);
        GC.KeepAlive(callback);
        return result;
    }

    public static string? QueryImagePath(SafeProcessHandle process)
    {
        for (var capacity = 1024; capacity <= 32768; capacity *= 4)
        {
            var buffer = new char[capacity];
            var size = buffer.Length;
            if (QueryFullProcessImageName(process, 0, buffer, ref size))
            {
                return new string(buffer, 0, size);
            }

            if (Marshal.GetLastPInvokeError() != ErrorInsufficientBuffer)
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>Expande nomes curtos 8.3. Se o arquivo não existir, devolve o caminho original.</summary>
    public static string ToLongPath(string path)
    {
        var buffer = new char[1024];
        var length = GetLongPathName(path, buffer, (uint)buffer.Length);
        if (length > buffer.Length)
        {
            buffer = new char[length];
            length = GetLongPathName(path, buffer, (uint)buffer.Length);
        }

        return length == 0 || length > buffer.Length ? path : new string(buffer, 0, (int)length);
    }
}
