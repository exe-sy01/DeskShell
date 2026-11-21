using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DeskShell.Terminal;

/// <summary>
/// One shell running in a Windows pseudo console (ConPTY, the same thing Windows Terminal uses):
/// it writes VT text to <see cref="Output"/> and reads keys as VT from what <see cref="Write"/> sends.
/// The shell is an ordinary process of its own, so a stuck one never blocks the window.
/// </summary>
public sealed class PseudoConsole : IDisposable
{
    IntPtr _console;
    readonly SafeFileHandle _input, _output;
    readonly SafeProcessHandle _process;
    readonly FileStream _writer;
    readonly object _writeGate = new();
    int _disposed;

    public int ProcessId { get; }
    /// <summary>The shell's output (VT text, UTF-8). Read it all the time: ConPTY stalls when it isn't.</summary>
    public FileStream Output { get; }
    /// <summary>Raised once, on a thread-pool thread, with the shell's exit code.</summary>
    public event Action<int>? Exited;

    PseudoConsole(IntPtr console, SafeFileHandle input, SafeFileHandle output, SafeProcessHandle process, int pid)
    {
        _console = console;
        _input = input;
        _output = output;
        _process = process;
        ProcessId = pid;
        _writer = new FileStream(input, FileAccess.Write, 1, false);
        Output = new FileStream(output, FileAccess.Read, 1, false);
        var wait = new ManualResetEvent(false) { SafeWaitHandle = new SafeWaitHandle(process.DangerousGetHandle(), false) };
        ThreadPool.RegisterWaitForSingleObject(wait, (_, _) =>
        {
            GetExitCodeProcess(_process, out var code);
            wait.Dispose();
            _process.Dispose(); // kept open until now: the wait needs it
            Exited?.Invoke((int)code);
        }, null, Timeout.Infinite, true);
    }

    /// <summary>Starts <paramref name="commandLine"/> in a new pseudo console of <paramref name="cols"/> × <paramref name="rows"/>.</summary>
    public static PseudoConsole Start(string commandLine, string? folder, short cols, short rows)
    {
        // Two pipes: we write keys into one, ConPTY writes the screen into the other.
        if (!CreatePipe(out var inRead, out var inWrite, IntPtr.Zero, 0)) throw new Win32Exception();
        if (!CreatePipe(out var outRead, out var outWrite, IntPtr.Zero, 0)) throw new Win32Exception();
        var hr = CreatePseudoConsole(new Coord(cols, rows), inRead, outWrite, 0, out var console);
        // ConPTY has its own copies of its ends now.
        inRead.Dispose();
        outWrite.Dispose();
        if (hr != 0)
        {
            inWrite.Dispose();
            outRead.Dispose();
            throw new Win32Exception(hr);
        }

        var attributes = IntPtr.Zero;
        try
        {
            var size = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            attributes = Marshal.AllocHGlobal(size);
            if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref size)) throw new Win32Exception();
            if (!UpdateProcThreadAttribute(attributes, 0, (IntPtr)PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE, console, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                throw new Win32Exception();

            var startup = new StartupInfoEx { AttributeList = attributes };
            startup.StartupInfo.cb = Marshal.SizeOf<StartupInfoEx>();
            // No standard handles of ours (when DeskShell itself has a console): the shell gets the pseudo console's.
            startup.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
            // Started with a fresh copy of your environment (like Explorer gives apps), so PATH
            // changes made since DeskShell started are seen.
            var environment = FreshEnvironment();
            try
            {
                var flags = EXTENDED_STARTUPINFO_PRESENT | (environment != IntPtr.Zero ? CREATE_UNICODE_ENVIRONMENT : 0);
                var cwd = folder != null && Directory.Exists(folder) ? folder : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!CreateProcess(null, new System.Text.StringBuilder(commandLine), IntPtr.Zero, IntPtr.Zero, false, flags, environment, cwd,
                        ref startup, out var info))
                    throw new Win32Exception();
                CloseHandle(info.hThread);
                return new PseudoConsole(console, inWrite, outRead, new SafeProcessHandle(info.hProcess, true), info.dwProcessId);
            }
            finally
            {
                if (environment != IntPtr.Zero) DestroyEnvironmentBlock(environment);
            }
        }
        catch
        {
            ClosePseudoConsole(console);
            inWrite.Dispose();
            outRead.Dispose();
            throw;
        }
        finally
        {
            if (attributes != IntPtr.Zero)
            {
                DeleteProcThreadAttributeList(attributes);
                Marshal.FreeHGlobal(attributes);
            }
        }
    }

    static IntPtr FreshEnvironment()
    {
        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY | TOKEN_DUPLICATE, out var token)) return IntPtr.Zero;
            try
            {
                return CreateEnvironmentBlock(out var block, token, false) ? block : IntPtr.Zero;
            }
            finally
            {
                CloseHandle(token);
            }
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    /// <summary>Sends keys (already VT-encoded) to the shell. Never blocks for long: ConPTY reads its input all the time.</summary>
    public void Write(ReadOnlySpan<byte> bytes)
    {
        if (_disposed != 0) return;
        try
        {
            lock (_writeGate) _writer.Write(bytes);
        }
        catch (IOException)
        {
            // the shell has gone
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void Resize(int cols, int rows)
    {
        if (_disposed != 0 || _console == IntPtr.Zero) return;
        ResizePseudoConsole(_console, new Coord((short)Math.Clamp(cols, 1, short.MaxValue), (short)Math.Clamp(rows, 1, short.MaxValue)));
    }

    /// <summary>Ends the pseudo console (its shell gets the console's close signal) and frees everything.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        var console = _console;
        _console = IntPtr.Zero;
        // ClosePseudoConsole waits for its last output to be read on older Windows, so it never
        // runs on the UI thread, and the reader keeps going until the pipe breaks.
        Task.Run(() =>
        {
            try
            {
                _writer.Dispose();
                ClosePseudoConsole(console);
            }
            catch (Exception ex)
            {
                Log.Error("Closing a pseudo console failed", ex);
            }
        });
    }

    // ---------- Win32 ----------

    const int EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
    const int STARTF_USESTDHANDLES = 0x00000100;
    const int CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    const int PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE = 0x00020016;
    const int TOKEN_QUERY = 0x0008, TOKEN_DUPLICATE = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    readonly struct Coord(short x, short y)
    {
        public readonly short X = x;
        public readonly short Y = y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct StartupInfo
    {
        public int cb;
        public string lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct StartupInfoEx
    {
        public StartupInfo StartupInfo;
        public IntPtr AttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInformation
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, IntPtr attributes, int size);

    [DllImport("kernel32.dll")]
    static extern int CreatePseudoConsole(Coord size, SafeFileHandle input, SafeFileHandle output, uint flags, out IntPtr console);

    [DllImport("kernel32.dll")] static extern int ResizePseudoConsole(IntPtr console, Coord size);
    [DllImport("kernel32.dll")] static extern void ClosePseudoConsole(IntPtr console);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previous, IntPtr returnSize);

    [DllImport("kernel32.dll")] static extern void DeleteProcThreadAttributeList(IntPtr list);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcess(string? application, System.Text.StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        bool inherit, int flags, IntPtr environment, string? folder, ref StartupInfoEx startup, out ProcessInformation info);

    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint code);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);
    [DllImport("userenv.dll", SetLastError = true)] static extern bool CreateEnvironmentBlock(out IntPtr block, IntPtr token, bool inherit);
    [DllImport("userenv.dll")] static extern bool DestroyEnvironmentBlock(IntPtr block);
}
