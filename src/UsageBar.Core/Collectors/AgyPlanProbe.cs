using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using UsageBar.Core.Config;
using UsageBar.Core.Json;
using UsageBar.Core.Logic;
using UsageBar.Core.SystemUtil;

namespace UsageBar.Core.Collectors
{
    public static class AgyPlanProbe
    {
        private const int PlanCacheLimitBytes = 160;
        private const double ProbeIntervalSeconds = 86400.0;
        private const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
        private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
        private const uint CREATE_NO_WINDOW = 0x08000000;
        private static readonly IntPtr PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE = (IntPtr)0x00020016;

        [StructLayout(LayoutKind.Sequential)]
        private struct COORD
        {
            public short X;
            public short Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SECURITY_ATTRIBUTES
        {
            public int nLength;
            public IntPtr lpSecurityDescriptor;
            public bool bInheritHandle;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX;
            public int dwY;
            public int dwXSize;
            public int dwYSize;
            public int dwXCountChars;
            public int dwYCountChars;
            public int dwFillAttribute;
            public int dwFlags;
            public short wShowWindow;
            public short cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput;
            public IntPtr hStdOutput;
            public IntPtr hStdError;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFOEX
        {
            public STARTUPINFO StartupInfo;
            public IntPtr lpAttributeList;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess;
            public IntPtr hThread;
            public int dwProcessId;
            public int dwThreadId;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CreatePipe(out IntPtr hReadPipe, out IntPtr hWritePipe, ref SECURITY_ATTRIBUTES lpPipeAttributes, uint nSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern int CreatePseudoConsole(COORD size, IntPtr hInput, IntPtr hOutput, uint dwFlags, out IntPtr phPC);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern void ClosePseudoConsole(IntPtr hPC);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool InitializeProcThreadAttributeList(IntPtr lpAttributeList, int dwAttributeCount, int dwFlags, ref IntPtr lpSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool UpdateProcThreadAttribute(IntPtr lpAttributeList, uint dwFlags, IntPtr attribute, IntPtr lpValue, IntPtr cbSize, IntPtr lpPreviousValue, IntPtr lpReturnSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern void DeleteProcThreadAttributeList(IntPtr lpAttributeList);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcessW(
            string lpApplicationName,
            StringBuilder lpCommandLine,
            IntPtr lpProcessAttributes,
            IntPtr lpThreadAttributes,
            bool bInheritHandles,
            uint dwCreationFlags,
            IntPtr lpEnvironment,
            string lpCurrentDirectory,
            ref STARTUPINFOEX lpStartupInfo,
            out PROCESS_INFORMATION lpProcessInformation);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        /// <summary>
        /// Reads statusLine JSON from stdin and writes ONLY a validated plan_tier string to outFile.
        /// Used by `UsageBar.exe --extract-plan &lt;outFile&gt;`.
        /// </summary>
        public static int ExtractPlanFromStdin(string outFile)
        {
            try
            {
                if (string.IsNullOrEmpty(outFile)) return 0;
                string input = Console.In.ReadToEnd();
                Dictionary<string, object> dict = JsonCodec.TryParse(input) as Dictionary<string, object>;
                string tier;
                if (!JsonCodec.TryGetString(dict, "plan_tier", out tier)) return 0;
                string valid = RowModel.ValidPlan(tier);
                if (valid.Length == 0) return 0;
                AtomicFile.WriteAllTextAtomic(outFile, valid);
            }
            catch { }
            return 0;
        }

        public static string GetPlan(AppPaths paths, IToolDiscovery discovery, string selfExePath, double nowE, bool allowProbe)
        {
            string cachePath = paths.AgyPlanCachePath;
            string planName = "";

            try
            {
                string raw = AtomicFile.ReadLimitedUtf8(cachePath, PlanCacheLimitBytes);
                if (raw != null)
                {
                    string[] lines = raw.Replace("\r\n", "\n").Split('\n');
                    if (lines.Length >= 1 && lines.Length <= 2)
                    {
                        double checkTime;
                        if (double.TryParse(lines[0], NumberStyles.Float, CultureInfo.InvariantCulture, out checkTime))
                        {
                            if (lines.Length == 2)
                            {
                                string candidate = RowModel.ValidPlan(lines[1]);
                                if (candidate.Length > 0 || lines[1].Length == 0)
                                {
                                    planName = candidate;
                                }
                            }
                            double ageSecs = nowE - checkTime;
                            if (ageSecs >= 0 && ageSecs < ProbeIntervalSeconds)
                            {
                                return planName;
                            }
                        }
                    }
                }
            }
            catch { }

            if (!allowProbe) return planName;

            string agyPath = discovery.FindCli("agy");
            if (string.IsNullOrEmpty(agyPath) || string.IsNullOrEmpty(selfExePath) || !File.Exists(selfExePath))
            {
                return planName;
            }

            try
            {
                string nextPlan = ProbeViaConPty(paths.CacheDir, agyPath, selfExePath);
                if (!string.IsNullOrEmpty(nextPlan))
                {
                    planName = nextPlan;
                }
            }
            catch { }

            try
            {
                string record = nowE.ToString("R", CultureInfo.InvariantCulture) + "\n" + planName;
                AtomicFile.WriteAllTextAtomic(cachePath, record);
            }
            catch { }

            return planName;
        }

        public static void ClearOldProbes(string cacheDir)
        {
            try
            {
                if (!Directory.Exists(cacheDir)) return;
                string[] dirs = Directory.GetDirectories(cacheDir, "agy.*");
                for (int i = 0; i < dirs.Length; i++)
                {
                    string name = Path.GetFileName(dirs[i]);
                    if (name.Length == 12 && name.StartsWith("agy.", StringComparison.Ordinal))
                    {
                        try { Directory.Delete(dirs[i], true); } catch { }
                    }
                }
            }
            catch { }
        }

        private static string ProbeViaConPty(string cacheDir, string agyPath, string selfExePath)
        {
            string workDir = Path.Combine(cacheDir, "agy." + Guid.NewGuid().ToString("N").Substring(0, 8));
            string emptyDir = Path.Combine(workDir, "empty");
            string statusFile = Path.Combine(workDir, "status");
            string settingsFile = Path.Combine(workDir, "settings.json");

            try
            {
                Directory.CreateDirectory(emptyDir);
                File.WriteAllText(statusFile, "");

                Dictionary<string, object> statusLine = new Dictionary<string, object>(StringComparer.Ordinal);
                statusLine["type"] = "command";
                statusLine["command"] = JobObjectProcess.QuoteArg(selfExePath) + " --extract-plan " + JobObjectProcess.QuoteArg(statusFile);
                statusLine["enabled"] = true;

                Dictionary<string, object> settings = new Dictionary<string, object>(StringComparer.Ordinal);
                settings["statusLine"] = statusLine;
                settings["trustedWorkspaces"] = new List<object> { emptyDir };

                File.WriteAllBytes(settingsFile, JsonCodec.EncodeUtf8(settings, false));

                string cmdLine = JobObjectProcess.QuoteArg(agyPath) + " --settings " + JobObjectProcess.QuoteArg(settingsFile);
                return RunInConPty(cmdLine, emptyDir, statusFile, 13);
            }
            finally
            {
                try { if (Directory.Exists(workDir)) Directory.Delete(workDir, true); } catch { }
            }
        }

        private static string ReadStatus(string statusFile)
        {
            try
            {
                string content = AtomicFile.ReadLimitedUtf8(statusFile, 128);
                return content == null ? "" : RowModel.ValidPlan(content.Trim());
            }
            catch
            {
                return "";
            }
        }

        private static string RunInConPty(string commandLine, string workDir, string statusFile, int waitSeconds)
        {
            SECURITY_ATTRIBUTES sa = new SECURITY_ATTRIBUTES();
            sa.nLength = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES));
            sa.bInheritHandle = true;

            IntPtr inputRead = IntPtr.Zero, inputWrite = IntPtr.Zero;
            IntPtr outputRead = IntPtr.Zero, outputWrite = IntPtr.Zero;
            IntPtr hPC = IntPtr.Zero;
            IntPtr attrList = IntPtr.Zero;
            PROCESS_INFORMATION pi = new PROCESS_INFORMATION();

            try
            {
                if (!CreatePipe(out inputRead, out inputWrite, ref sa, 0)) return "";
                if (!CreatePipe(out outputRead, out outputWrite, ref sa, 0)) return "";

                COORD size = new COORD();
                size.X = 120;
                size.Y = 30;
                int hr = CreatePseudoConsole(size, inputRead, outputWrite, 0, out hPC);
                if (hr != 0) return "";

                IntPtr lpSize = IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref lpSize);
                attrList = Marshal.AllocHGlobal(lpSize);
                if (!InitializeProcThreadAttributeList(attrList, 1, 0, ref lpSize)) return "";
                if (!UpdateProcThreadAttribute(attrList, 0, PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE, hPC, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                {
                    return "";
                }

                STARTUPINFOEX si = new STARTUPINFOEX();
                si.StartupInfo.cb = Marshal.SizeOf(typeof(STARTUPINFOEX));
                si.lpAttributeList = attrList;

                StringBuilder cmd = new StringBuilder(commandLine);
                if (!CreateProcessW(
                    null,
                    cmd,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    false,
                    EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT | CREATE_NO_WINDOW,
                    IntPtr.Zero,
                    workDir,
                    ref si,
                    out pi))
                {
                    return "";
                }

                double deadline = AtomicFile.MonotonicSeconds() + waitSeconds;
                while (AtomicFile.MonotonicSeconds() < deadline)
                {
                    string valid = ReadStatus(statusFile);
                    if (valid.Length > 0) return valid;
                    if (WaitForSingleObject(pi.hProcess, 250) == 0) break;
                }

                return ReadStatus(statusFile);
            }
            catch
            {
                return "";
            }
            finally
            {
                if (pi.hProcess != IntPtr.Zero)
                {
                    try { TerminateProcess(pi.hProcess, 0); } catch { }
                    CloseHandle(pi.hProcess);
                }
                if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
                if (attrList != IntPtr.Zero)
                {
                    try { DeleteProcThreadAttributeList(attrList); } catch { }
                    Marshal.FreeHGlobal(attrList);
                }
                if (hPC != IntPtr.Zero)
                {
                    try { ClosePseudoConsole(hPC); } catch { }
                }
                if (inputRead != IntPtr.Zero) CloseHandle(inputRead);
                if (inputWrite != IntPtr.Zero) CloseHandle(inputWrite);
                if (outputRead != IntPtr.Zero) CloseHandle(outputRead);
                if (outputWrite != IntPtr.Zero) CloseHandle(outputWrite);
            }
        }
    }
}
