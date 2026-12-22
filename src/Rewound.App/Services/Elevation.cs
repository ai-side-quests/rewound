using System.ComponentModel;
using System.Runtime.InteropServices;
using Rewound.Core.Text;

namespace Rewound.App.Services;

/// <summary>
/// Rewound never needs admin rights, and with them it can't reach the Microsoft Store's iTunes (NOTES §4). Started as
/// administrator (from an administrator console, say), it starts itself again as the person signed in to the desktop.
/// </summary>
static class Elevation
{
    /// <summary>Passed to the copy that's started again, so it never happens twice.</summary>
    public const string ReopenedArgument = "--reopened";

    /// <summary>
    /// Starts Rewound again without admin rights, with the same arguments. True: it's running, so this copy should end.
    /// False with no <paramref name="problem"/>: there's nothing to do. False with one: carry on as administrator.
    /// </summary>
    public static bool ReopenNormally(string[] args, out string? problem)
    {
        problem = null;
        if (!Environment.IsPrivilegedProcess || args.Contains(ReopenedArgument)) return false;
        try
        {
            // With UAC turned off everything is an administrator, the desktop too: there's no normal way to run.
            if (StartLikeDesktop(Environment.ProcessPath!, [.. args, ReopenedArgument])) return true;
            problem = "the desktop runs as administrator too";
        }
        catch (Win32Exception e) { problem = e.Message; }
        return false;
    }

    /// <summary>Starts a program with the desktop's (Explorer's) token. False if that one has admin rights as well.</summary>
    static bool StartLikeDesktop(string exe, string[] args)
    {
        IntPtr process = 0, token = 0, copy = 0;
        try
        {
            var desktop = GetShellWindow();
            if (desktop == 0) throw new Win32Exception("There's no desktop to start it from.");
            GetWindowThreadProcessId(desktop, out uint pid);
            process = Check(OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid));
            Check(OpenProcessToken(process, TOKEN_QUERY | TOKEN_DUPLICATE, out token));
            Check(GetTokenInformation(token, TokenElevation, out int elevated, sizeof(int), out _));
            if (elevated != 0) return false;
            Check(DuplicateTokenEx(token, TOKEN_QUERY | TOKEN_DUPLICATE | TOKEN_ASSIGN_PRIMARY | TOKEN_ADJUST_DEFAULT | TOKEN_ADJUST_SESSIONID,
                0, SecurityImpersonation, TokenPrimary, out copy));
            var startup = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>() };
            var line = new System.Text.StringBuilder(CommandLine.Join([exe, .. args]));
            Check(CreateProcessWithTokenW(copy, 0, exe, line, 0, 0, Environment.CurrentDirectory, ref startup, out var started));
            CloseHandle(started.hThread);
            CloseHandle(started.hProcess);
            return true;
        }
        finally
        {
            if (copy != 0) CloseHandle(copy);
            if (token != 0) CloseHandle(token);
            if (process != 0) CloseHandle(process);
        }
    }

    static IntPtr Check(IntPtr handle) => handle != 0 ? handle : throw new Win32Exception(Marshal.GetLastPInvokeError());
    static void Check(bool worked) { if (!worked) throw new Win32Exception(Marshal.GetLastPInvokeError()); }

    const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    const uint TOKEN_ASSIGN_PRIMARY = 0x1, TOKEN_DUPLICATE = 0x2, TOKEN_QUERY = 0x8, TOKEN_ADJUST_DEFAULT = 0x80, TOKEN_ADJUST_SESSIONID = 0x100;
    const int TokenElevation = 20, SecurityImpersonation = 2, TokenPrimary = 1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool GetTokenInformation(IntPtr token, int kind, out int value, int size, out int needed);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attributes, int level, int type, out IntPtr copy);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcessWithTokenW(IntPtr token, uint logonFlags, string application, System.Text.StringBuilder commandLine,
        uint creationFlags, IntPtr environment, string? directory, ref STARTUPINFO startup, out PROCESS_INFORMATION process);
}
