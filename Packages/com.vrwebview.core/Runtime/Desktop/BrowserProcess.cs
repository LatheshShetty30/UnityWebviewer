#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace VrWebView.Desktop
{
    /// <summary>
    /// A browser process inside a kill-on-close job object, so the whole process tree dies on Dispose
    /// and also if the Unity process itself crashes.
    /// </summary>
    sealed class BrowserProcess : IDisposable
    {
        const uint CreateSuspended = 0x4, CreateNoWindow = 0x08000000;
        const uint KillOnJobClose = 0x2000;
        const int ExtendedLimitInformation = 9;

        IntPtr _job, _process;
        readonly object _gate = new object();

        /// <summary>Path of the browser to use, or null with a reason.</summary>
        public static string Find(out string error)
        {
            error = null;
            var custom = Environment.GetEnvironmentVariable("VRWEBVIEW_BROWSER");
            if (!string.IsNullOrWhiteSpace(custom))
            {
                custom = custom.Trim().Trim('"');
                if (File.Exists(custom)) return custom;
                error = "VRWEBVIEW_BROWSER points to a file that does not exist: " + custom;
                return null;
            }

            string[] roots =
            {
                Environment.GetEnvironmentVariable("ProgramFiles(x86)"),
                Environment.GetEnvironmentVariable("ProgramW6432"),
                Environment.GetEnvironmentVariable("ProgramFiles"),
                Environment.GetEnvironmentVariable("LOCALAPPDATA"),
            };
            string[] browsers = { @"Microsoft\Edge\Application\msedge.exe", @"Google\Chrome\Application\chrome.exe" };
            foreach (var browser in browsers)
            foreach (var root in roots)
            {
                if (string.IsNullOrEmpty(root)) continue;
                var path = Path.Combine(root, browser);
                if (File.Exists(path)) return path;
            }

            error = "No browser found. Install Microsoft Edge or Google Chrome, or set the VRWEBVIEW_BROWSER " +
                    "environment variable to the path of a Chromium-based browser.";
            return null;
        }

        public static BrowserProcess Start(string exe, string arguments)
        {
            var result = new BrowserProcess();
            var info = default(ProcessInformation);
            try
            {
                result._job = CreateJobObjectW(IntPtr.Zero, null);
                if (result._job == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());

                var limits = new ExtendedLimits();
                limits.Basic.LimitFlags = KillOnJobClose;
                if (!SetInformationJobObject(result._job, ExtendedLimitInformation, ref limits,
                        (uint)Marshal.SizeOf(typeof(ExtendedLimits))))
                    throw new Win32Exception(Marshal.GetLastWin32Error());

                var startup = new StartupInfo { Cb = Marshal.SizeOf(typeof(StartupInfo)) };
                var commandLine = new StringBuilder("\"" + exe + "\" " + arguments);
                // Suspended, so that no child process can be created before it belongs to the job.
                if (!CreateProcessW(exe, commandLine, IntPtr.Zero, IntPtr.Zero, false,
                        CreateSuspended | CreateNoWindow, IntPtr.Zero, null, ref startup, out info))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                result._process = info.Process;

                if (!AssignProcessToJobObject(result._job, info.Process))
                {
                    var code = Marshal.GetLastWin32Error();
                    TerminateProcess(info.Process, 1);
                    throw new Win32Exception(code);
                }
                ResumeThread(info.Thread);
                return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
            finally
            {
                if (info.Thread != IntPtr.Zero) CloseHandle(info.Thread);
            }
        }

        public bool HasExited => WaitForExit(0);

        public bool WaitForExit(int milliseconds)
        {
            lock (_gate)
                return _process == IntPtr.Zero || WaitForSingleObject(_process, (uint)milliseconds) == 0;
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_job != IntPtr.Zero)
                {
                    TerminateJobObject(_job, 0);
                    CloseHandle(_job);
                    _job = IntPtr.Zero;
                }
                if (_process != IntPtr.Zero)
                {
                    // Give Windows a moment to release the profile files.
                    WaitForSingleObject(_process, 500);
                    CloseHandle(_process);
                    _process = IntPtr.Zero;
                }
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct BasicLimits
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct IoCounters
        {
            public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ExtendedLimits
        {
            public BasicLimits Basic;
            public IoCounters Io;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct StartupInfo
        {
            public int Cb;
            public IntPtr Reserved, Desktop, Title;
            public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
            public short ShowWindow, Reserved2Size;
            public IntPtr Reserved2, StdInput, StdOutput, StdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ProcessInformation
        {
            public IntPtr Process, Thread;
            public int ProcessId, ThreadId;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr CreateJobObjectW(IntPtr attributes, string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimits info, uint length);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll")]
        static extern bool TerminateJobObject(IntPtr job, uint exitCode);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool CreateProcessW(string application, StringBuilder commandLine, IntPtr processAttributes,
            IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string directory,
            ref StartupInfo startup, out ProcessInformation information);

        [DllImport("kernel32.dll")]
        static extern uint ResumeThread(IntPtr thread);

        [DllImport("kernel32.dll")]
        static extern bool TerminateProcess(IntPtr process, uint exitCode);

        [DllImport("kernel32.dll")]
        static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);
    }
}
#endif
