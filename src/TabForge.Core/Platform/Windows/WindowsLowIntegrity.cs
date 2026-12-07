using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace TabForge.Platform.Windows;

// Owns: the Win32 calls that start a process at Low integrity (this process's token, restricted and labelled Low, CreateProcessAsUserW, suspended),
//   read a process's integrity level, and label a pipe so a Low process may write to it.
// Does not own: the job the process is held in (ChildProcessJob) or the import protocol (ImportWorker).
// Tests: ImportWorkerLowIntegrityTests.
/// <summary>
/// Low integrity (S-1-16-4096) for the import worker, which parses untrusted files with native decoders: Windows denies a Low process write
/// access to every file, folder, registry key and process labelled Medium (the user's whole profile), while reading stays allowed.
/// </summary>
internal static class WindowsLowIntegrity
{
    /// <summary>The relative id of the Low mandatory level; Medium is 0x2000.</summary>
    public const int LowRid = 0x1000;

    /// <summary>A process created suspended at Low integrity: it runs nothing until <see cref="Resume"/>. Dispose closes the held handles.</summary>
    public sealed class Started : IDisposable
    {
        private IntPtr _process, _thread;

        internal Started(Process process, IntPtr processHandle, IntPtr threadHandle)
        {
            Process = process;
            _process = processHandle;
            _thread = threadHandle;
        }

        public Process Process { get; }

        /// <summary>Lets the process run; false when it could not be resumed.</summary>
        public bool Resume()
        {
            var thread = Interlocked.Exchange(ref _thread, IntPtr.Zero);
            if (thread == IntPtr.Zero) return false;
            var resumed = ResumeThread(thread) != uint.MaxValue;
            CloseHandle(thread);
            return resumed;
        }

        public void Dispose()
        {
            var thread = Interlocked.Exchange(ref _thread, IntPtr.Zero);
            if (thread != IntPtr.Zero) CloseHandle(thread);
            var process = Interlocked.Exchange(ref _process, IntPtr.Zero);
            if (process != IntPtr.Zero) CloseHandle(process);
        }
    }

    /// <summary>
    /// Starts <paramref name="exe"/> with <paramref name="arguments"/> suspended, with no window and no inherited handles, under a copy of this
    /// process's token that has no privileges beyond the basic one and the Low label. Throws <see cref="Win32Exception"/> when Windows refuses.
    /// </summary>
    public static Started Start(string exe, IReadOnlyList<string> arguments)
    {
        var token = LowToken();
        try
        {
            var commandLine = new StringBuilder(Quote(exe));
            foreach (var argument in arguments) commandLine.Append(' ').Append(Quote(argument));
            var startup = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>() };
            var line = (commandLine + "\0").ToCharArray();   // writable, as CreateProcessAsUserW wants
            if (!CreateProcessAsUserW(token, exe, line, IntPtr.Zero, IntPtr.Zero, false, CreateSuspended | CreateNoWindow, IntPtr.Zero, null,
                    ref startup, out var info))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            try { return new Started(Process.GetProcessById(info.dwProcessId), info.hProcess, info.hThread); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                TerminateProcess(info.hProcess, 1);
                CloseHandle(info.hThread);
                CloseHandle(info.hProcess);
                throw new Win32Exception("the started process could not be opened: " + ex.Message);
            }
        }
        finally
        {
            CloseHandle(token);
        }
    }

    /// <summary>This process's token without its privileges (DISABLE_MAX_PRIVILEGE) and labelled Low, as a primary token.</summary>
    private static IntPtr LowToken()
    {
        if (!OpenProcessToken(GetCurrentProcess(), TokenDuplicate | TokenQuery | TokenAssignPrimary | TokenAdjustDefault, out var own))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        var low = IntPtr.Zero;
        var sid = IntPtr.Zero;
        try
        {
            if (!CreateRestrictedToken(own, DisableMaxPrivilege, 0, IntPtr.Zero, 0, IntPtr.Zero, 0, IntPtr.Zero, out low))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!ConvertStringSidToSidW("S-1-16-4096", out sid)) throw new Win32Exception(Marshal.GetLastWin32Error());
            var label = new TOKEN_MANDATORY_LABEL { Sid = sid, Attributes = SeGroupIntegrity };
            if (!SetTokenInformation(low, TokenIntegrityLevel, ref label, Marshal.SizeOf<TOKEN_MANDATORY_LABEL>() + GetLengthSid(sid)))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            var result = low;
            low = IntPtr.Zero;
            return result;
        }
        finally
        {
            if (sid != IntPtr.Zero) LocalFree(sid);
            if (low != IntPtr.Zero) CloseHandle(low);
            CloseHandle(own);
        }
    }

    /// <summary>The mandatory level of <paramref name="process"/>'s token (<see cref="LowRid"/>, 0x2000 Medium, ...); null when it cannot be read.</summary>
    public static int? IntegrityRid(Process process)
    {
        var token = IntPtr.Zero;
        var buffer = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(process.Handle, TokenQuery, out token)) return null;
            GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out var needed);
            if (needed <= 0) return null;
            buffer = Marshal.AllocHGlobal(needed);
            if (!GetTokenInformation(token, TokenIntegrityLevel, buffer, needed, out _)) return null;
            var sid = Marshal.ReadIntPtr(buffer);   // TOKEN_MANDATORY_LABEL.Label.Sid
            int count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
            return count == 0 ? null : Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(count - 1)));
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return null;   // the process is gone or cannot be opened: unknown, which the caller treats as "not Low"
        }
        finally
        {
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            if (token != IntPtr.Zero) CloseHandle(token);
        }
    }

    /// <summary>
    /// Labels the pipe Low (no-write-up from Low only), so the Low worker may open it for writing; its access list (this user only) is unchanged.
    /// Needs WRITE_OWNER on the handle, which a first-instance server handle has (FILE_FLAG_FIRST_PIPE_INSTANCE is the WRITE_OWNER bit).
    /// </summary>
    public static bool LetLowOpen(NamedPipeServerStream pipe)
    {
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW("S:(ML;;NW;;;LW)", 1, out var descriptor, IntPtr.Zero)) return false;
        try
        {
            if (!GetSecurityDescriptorSacl(descriptor, out var present, out var sacl, out _) || !present) return false;
            return SetSecurityInfo(pipe.SafePipeHandle, SeKernelObject, LabelSecurityInformation, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, sacl) == 0;
        }
        finally
        {
            LocalFree(descriptor);
        }
    }

    /// <summary>One command-line argument quoted the way the C runtime parses it back.</summary>
    internal static string Quote(string argument)
    {
        if (argument.Length > 0 && argument.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return argument;
        var quoted = new StringBuilder("\"");
        var slashes = 0;
        foreach (var c in argument)
        {
            if (c == '\\') { slashes++; continue; }
            quoted.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
            slashes = 0;
        }
        return quoted.Append('\\', slashes * 2).Append('"').ToString();
    }

    private const uint TokenDuplicate = 0x0002, TokenQuery = 0x0008, TokenAssignPrimary = 0x0001, TokenAdjustDefault = 0x0080;
    private const uint DisableMaxPrivilege = 0x1, SeGroupIntegrity = 0x20;
    private const int TokenIntegrityLevel = 25;
    private const uint CreateSuspended = 0x4, CreateNoWindow = 0x08000000;
    private const int SeKernelObject = 6;
    private const uint LabelSecurityInformation = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_MANDATORY_LABEL { public IntPtr Sid; public uint Attributes; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateRestrictedToken(IntPtr token, uint flags, uint disableSidCount, IntPtr sidsToDisable, uint deletePrivilegeCount,
        IntPtr privilegesToDelete, uint restrictedSidCount, IntPtr sidsToRestrict, out IntPtr newToken);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSidToSidW(string sid, out IntPtr result);
    [DllImport("advapi32.dll")] private static extern int GetLengthSid(IntPtr sid);
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetTokenInformation(IntPtr token, int infoClass, ref TOKEN_MANDATORY_LABEL info, int length);
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr info, int length, out int returnLength);
    [DllImport("advapi32.dll")] private static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);
    [DllImport("advapi32.dll")] private static extern IntPtr GetSidSubAuthority(IntPtr sid, uint index);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessAsUserW(IntPtr token, string application, char[] commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint flags, IntPtr environment, string? directory,
        ref STARTUPINFO startup, out PROCESS_INFORMATION info);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, uint revision, out IntPtr descriptor, IntPtr size);
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSecurityDescriptorSacl(IntPtr descriptor, [MarshalAs(UnmanagedType.Bool)] out bool present, out IntPtr sacl,
        [MarshalAs(UnmanagedType.Bool)] out bool defaulted);
    [DllImport("advapi32.dll")]
    private static extern uint SetSecurityInfo(Microsoft.Win32.SafeHandles.SafePipeHandle handle, int objectType, uint securityInfo, IntPtr owner,
        IntPtr group, IntPtr dacl, IntPtr sacl);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(IntPtr process, uint exitCode);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
