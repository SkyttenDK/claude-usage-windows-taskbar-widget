using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace UsageGadget;

/// <summary>
/// Runs a console program inside a hidden Windows pseudo console (ConPTY) and returns what it
/// printed. The child is attached to a headless console, so no window or Windows Terminal tab
/// appears. A Job Object kills the whole process tree on timeout or when we are done.
/// </summary>
internal static class ConPty
{
    public sealed record Result(string Output, uint ExitCode, bool TimedOut);

    private const int MaxOutputBytes = 256 * 1024;

    public static Result Run(string exe, IReadOnlyList<string> args, string workDir,
        IReadOnlyDictionary<string, string> extraEnv, TimeSpan timeout)
    {
        if (!CreatePipe(out var ptyIn, out var inWrite, IntPtr.Zero, 0)) throw new Win32Exception();
        if (!CreatePipe(out var outRead, out var ptyOut, IntPtr.Zero, 0)) throw new Win32Exception();

        IntPtr hpc = IntPtr.Zero, attrList = IntPtr.Zero, job = IntPtr.Zero;
        var pi = default(PROCESS_INFORMATION);
        OutputReader? reader = null;
        try
        {
            // Wide enough that no report line wraps.
            var hr = CreatePseudoConsole(new COORD { X = 250, Y = 60 }, ptyIn, ptyOut, 0, out hpc);
            if (hr != 0) throw new Win32Exception(hr);
            // The pseudo console now owns its ends of the pipes.
            ptyIn.Dispose();
            ptyOut.Dispose();

            // From here the reader owns the output pipe and disposes it when its thread ends.
            reader = OutputReader.Start(new FileStream(outRead, FileAccess.Read, 4096, isAsync: false));

            var size = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            attrList = Marshal.AllocHGlobal(size);
            if (!InitializeProcThreadAttributeList(attrList, 1, 0, ref size)) throw new Win32Exception();
            if (!UpdateProcThreadAttribute(attrList, 0, (IntPtr)PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE, hpc,
                    (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                throw new Win32Exception();

            var si = new STARTUPINFOEX();
            si.StartupInfo.cb = Marshal.SizeOf<STARTUPINFOEX>();
            // Null std handles with this flag make the child use the pseudo console, even when
            // our own std handles are redirected (for example under a test runner).
            si.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
            si.lpAttributeList = attrList;

            var cmdLine = new StringBuilder(Quote(exe));
            foreach (var a in args) cmdLine.Append(' ').Append(Quote(a));
            var env = EnvironmentBlock(extraEnv);

            if (!CreateProcessW(null, cmdLine, IntPtr.Zero, IntPtr.Zero, false,
                    EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT | CREATE_SUSPENDED,
                    env, workDir, ref si, out pi))
                throw new Win32Exception();

            job = CreateJobObjectW(IntPtr.Zero, null);
            if (job == IntPtr.Zero) throw new Win32Exception();
            var limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref limits,
                    Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()) ||
                !AssignProcessToJobObject(job, pi.hProcess))
            {
                TerminateProcess(pi.hProcess, 1);
                throw new Win32Exception();
            }
            ResumeThread(pi.hThread);

            var timedOut = WaitForSingleObject(pi.hProcess, (uint)timeout.TotalMilliseconds) != WAIT_OBJECT_0;

            // Teardown order: kill the whole tree first (on a normal exit this only removes
            // leftovers; the exit code of a finished process is kept), then close the pseudo
            // console, then let the reader end on its own with EOF. The output pipe stays open
            // until every console client has disconnected, so the reader may outlive this call;
            // it then disposes the pipe itself and is never disposed under.
            TerminateJobObject(job, 1);
            GetExitCodeProcess(pi.hProcess, out var exitCode);
            ClosePseudoConsole(hpc);
            hpc = IntPtr.Zero;
            reader.WaitForEnd(ReaderGrace);

            return new Result(reader.Text(), exitCode, timedOut);
        }
        finally
        {
            if (job != IntPtr.Zero) TerminateJobObject(job, 1);
            if (hpc != IntPtr.Zero) ClosePseudoConsole(hpc);
            if (job != IntPtr.Zero) CloseHandle(job);
            if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
            if (pi.hProcess != IntPtr.Zero) CloseHandle(pi.hProcess);
            if (attrList != IntPtr.Zero)
            {
                DeleteProcThreadAttributeList(attrList);
                Marshal.FreeHGlobal(attrList);
            }
            inWrite.Dispose();
            ptyIn.Dispose();
            ptyOut.Dispose();
            if (reader == null) outRead.Dispose();
        }
    }

    /// <summary>How long Run waits for the output pipe to close after the pseudo console is closed.</summary>
    private static readonly TimeSpan ReaderGrace = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Drains one pipe on a background thread until EOF. The thread owns the stream: it disposes it
    /// when it ends, and no exception ever leaves it, because an unhandled exception on any thread
    /// ends the whole gadget.
    /// </summary>
    internal sealed class OutputReader
    {
        private readonly Stream _stream;
        private readonly MemoryStream _buffer = new();
        private readonly Thread _thread;

        /// <summary>What ended the read loop other than EOF, for diagnostics. Null after a clean EOF.</summary>
        public Exception? Fault { get; private set; }

        private OutputReader(Stream stream)
        {
            _stream = stream;
            _thread = new Thread(Loop) { IsBackground = true, Name = "conpty-reader" };
        }

        public static OutputReader Start(Stream stream)
        {
            var r = new OutputReader(stream);
            r._thread.Start();
            return r;
        }

        public bool HasEnded => !_thread.IsAlive;

        public bool WaitForEnd(TimeSpan timeout) => _thread.Join(timeout);

        /// <summary>Everything read so far. Safe to call while the reader is still running.</summary>
        public string Text()
        {
            lock (_buffer) return Encoding.UTF8.GetString(_buffer.GetBuffer(), 0, (int)_buffer.Length);
        }

        private void Loop()
        {
            var chunk = new byte[4096];
            try
            {
                int n;
                while ((n = _stream.Read(chunk, 0, chunk.Length)) > 0)
                    lock (_buffer)
                        if (_buffer.Length < MaxOutputBytes) _buffer.Write(chunk, 0, n);
            }
            catch (Exception ex)
            {
                // Pipe broken, stream disposed or read cancelled: all mean the output is over.
                Fault = ex;
            }
            finally
            {
                try { _stream.Dispose(); } catch (Exception ex) { Fault ??= ex; }
            }
        }
    }

    /// <summary>Quotes one argument by the CommandLineToArgvW rules.</summary>
    internal static string Quote(string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny([' ', '\t', '\n', '\v', '"']) < 0) return arg;
        var sb = new StringBuilder("\"");
        var slashes = 0;
        foreach (var c in arg)
        {
            if (c == '\\') { slashes++; continue; }
            sb.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
            slashes = 0;
            sb.Append(c);
        }
        sb.Append('\\', slashes * 2).Append('"');
        return sb.ToString();
    }

    private static string EnvironmentBlock(IReadOnlyDictionary<string, string> extra)
    {
        var vars = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
            vars[(string)e.Key] = (string?)e.Value ?? "";
        foreach (var (k, v) in extra) vars[k] = v;
        var sb = new StringBuilder();
        foreach (var (k, v) in vars) sb.Append(k).Append('=').Append(v).Append('\0');
        return sb.Append('\0').ToString();
    }

    // Win32 interop

    private const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    private const uint CREATE_SUSPENDED = 0x00000004;
    private const int STARTF_USESTDHANDLES = 0x00000100;
    private const int PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE = 0x00020016;
    private const uint WAIT_OBJECT_0 = 0;
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

    [StructLayout(LayoutKind.Sequential)]
    private struct COORD { public short X, Y; }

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
    private struct STARTUPINFOEX
    {
        public STARTUPINFO StartupInfo;
        public IntPtr lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount,
            ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CreatePipe(out SafeFileHandle hReadPipe, out SafeFileHandle hWritePipe, IntPtr attrs, int size);

    [DllImport("kernel32.dll")]
    private static extern int CreatePseudoConsole(COORD size, SafeFileHandle hInput, SafeFileHandle hOutput, uint flags, out IntPtr phPC);

    [DllImport("kernel32.dll")]
    private static extern void ClosePseudoConsole(IntPtr hPC);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value,
        IntPtr size, IntPtr previous, IntPtr returnSize);

    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(IntPtr list);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessW(string? app, StringBuilder cmdLine, IntPtr procAttrs, IntPtr threadAttrs,
        bool inherit, uint flags, string env, string cwd, ref STARTUPINFOEX si, out PROCESS_INFORMATION pi);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObjectW(IntPtr attrs, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr job, int infoClass,
        ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, int length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateJobObject(IntPtr job, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(IntPtr process, uint exitCode);

    [DllImport("kernel32.dll")]
    private static extern uint ResumeThread(IntPtr thread);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr handle, uint ms);

    [DllImport("kernel32.dll")]
    private static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
