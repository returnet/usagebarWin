using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace UsageBar.Core.SystemUtil
{
    public sealed class ProcessResult
    {
        public int ExitCode;
        public string Stdout;
        public string Stderr;
        public bool TimedOut;
    }

    public sealed class JobObjectHandle : IDisposable
    {
        private IntPtr _handle;

        private const int JobObjectExtendedLimitInformation = 9;
        private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(IntPtr hJob, int infoType, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateJobObject(IntPtr hJob, uint uExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        public JobObjectHandle()
        {
            _handle = CreateJobObjectW(IntPtr.Zero, null);
            if (_handle == IntPtr.Zero) return;

            JOBOBJECT_EXTENDED_LIMIT_INFORMATION info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;

            int length = Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
            IntPtr ptr = Marshal.AllocHGlobal(length);
            try
            {
                Marshal.StructureToPtr(info, ptr, false);
                SetInformationJobObject(_handle, JobObjectExtendedLimitInformation, ptr, (uint)length);
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }

        public void Assign(Process process)
        {
            if (_handle == IntPtr.Zero || process == null) return;
            try
            {
                AssignProcessToJobObject(_handle, process.Handle);
            }
            catch
            {
                // Best-effort assignment (nested jobs on older OS or already exited).
            }
        }

        public void Terminate(uint exitCode)
        {
            if (_handle == IntPtr.Zero) return;
            try { TerminateJobObject(_handle, exitCode); } catch { }
        }

        public void Dispose()
        {
            if (_handle != IntPtr.Zero)
            {
                CloseHandle(_handle);
                _handle = IntPtr.Zero;
            }
        }
    }

    public static class JobObjectProcess
    {
        public const int DefaultMaxStdoutBytes = 1048576; // 1 MiB
        public const int ExitTimeout = 143;
        public const int ExitOutputLimit = 65;

        public static string QuoteArg(string arg)
        {
            if (arg == null) return "\"\"";
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0)
            {
                return arg;
            }
            StringBuilder sb = new StringBuilder();
            sb.Append('"');
            int backslashes = 0;
            for (int i = 0; i < arg.Length; i++)
            {
                char c = arg[i];
                if (c == '\\')
                {
                    backslashes++;
                }
                else if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0)
                    {
                        sb.Append('\\', backslashes);
                        backslashes = 0;
                    }
                    sb.Append(c);
                }
            }
            if (backslashes > 0)
            {
                sb.Append('\\', backslashes * 2);
            }
            sb.Append('"');
            return sb.ToString();
        }

        public static string JoinArgs(params string[] args)
        {
            if (args == null || args.Length == 0) return "";
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < args.Length; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(QuoteArg(args[i]));
            }
            return sb.ToString();
        }

        public static ProcessStartInfo CreateStartInfo(string exePath, string arguments, string workDir, IDictionary<string, string> envOverrides)
        {
            string fileName = exePath;
            string finalArgs = arguments ?? "";
            string ext = Path.GetExtension(exePath) ?? "";
            if (ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".bat", StringComparison.OrdinalIgnoreCase))
            {
                string comSpec = Environment.GetEnvironmentVariable("COMSPEC");
                if (string.IsNullOrEmpty(comSpec)) comSpec = "cmd.exe";
                fileName = comSpec;
                finalArgs = "/d /s /c \"" + QuoteArg(exePath) + (finalArgs.Length > 0 ? " " + finalArgs : "") + "\"";
            }

            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = fileName;
            psi.Arguments = finalArgs;
            psi.WorkingDirectory = string.IsNullOrEmpty(workDir) ? Environment.CurrentDirectory : workDir;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardInput = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = new UTF8Encoding(false);
            psi.StandardErrorEncoding = new UTF8Encoding(false);

            if (envOverrides != null)
            {
                foreach (KeyValuePair<string, string> kv in envOverrides)
                {
                    if (kv.Value == null)
                    {
                        if (psi.EnvironmentVariables.ContainsKey(kv.Key)) psi.EnvironmentVariables.Remove(kv.Key);
                    }
                    else
                    {
                        psi.EnvironmentVariables[kv.Key] = kv.Value;
                    }
                }
            }
            return psi;
        }

        public static ProcessResult RunCommand(
            string exePath,
            string arguments,
            string workDir,
            int timeoutSeconds,
            int maxStdoutBytes = DefaultMaxStdoutBytes,
            Func<string, bool> lineFilter = null,
            bool captureStderr = false)
        {
            ProcessResult res = new ProcessResult { Stdout = "", Stderr = "" };

            using (JobObjectHandle job = new JobObjectHandle())
            using (Process proc = new Process())
            {
                proc.StartInfo = CreateStartInfo(exePath, arguments, workDir, null);
                if (!TryStart(proc, job, res)) return res;
                try { proc.StandardInput.Close(); } catch { }

                StringBuilder outBuf = new StringBuilder();
                StringBuilder errBuf = new StringBuilder();
                bool exceeded = false;
                object lockObj = new object();

                Thread outThread = StartReader(() =>
                {
                    int totalBytes = 0;
                    if (lineFilter != null)
                    {
                        string line;
                        while ((line = proc.StandardOutput.ReadLine()) != null)
                        {
                            totalBytes += Encoding.UTF8.GetByteCount(line) + 1;
                            if (totalBytes > maxStdoutBytes) break;
                            if (lineFilter(line))
                            {
                                lock (lockObj)
                                {
                                    if (outBuf.Length > 0) outBuf.Append('\n');
                                    outBuf.Append(line);
                                }
                            }
                        }
                    }
                    else
                    {
                        char[] chunk = new char[8192];
                        int n;
                        while ((n = proc.StandardOutput.Read(chunk, 0, chunk.Length)) > 0)
                        {
                            totalBytes += Encoding.UTF8.GetByteCount(chunk, 0, n);
                            if (totalBytes > maxStdoutBytes) break;
                            lock (lockObj) { outBuf.Append(chunk, 0, n); }
                        }
                    }
                    if (totalBytes > maxStdoutBytes)
                    {
                        exceeded = true;
                        job.Terminate((uint)ExitOutputLimit);
                    }
                });

                // stderr is always drained so the child never blocks on a full pipe.
                Thread errThread = StartReader(() =>
                {
                    char[] chunk = new char[4096];
                    int errChars = 0;
                    int n;
                    while ((n = proc.StandardError.Read(chunk, 0, chunk.Length)) > 0)
                    {
                        if (captureStderr && errChars < 65536)
                        {
                            errChars += n;
                            lock (lockObj) { errBuf.Append(chunk, 0, n); }
                        }
                    }
                });

                if (!WaitOrKill(proc, job, timeoutSeconds, outThread, errThread, res)) return res;
                if (exceeded)
                {
                    res.ExitCode = ExitOutputLimit;
                    return res;
                }

                res.ExitCode = proc.ExitCode;
                lock (lockObj)
                {
                    string s = outBuf.ToString().Replace("\r\n", "\n");
                    if (s.EndsWith("\n", StringComparison.Ordinal)) s = s.Substring(0, s.Length - 1);
                    res.Stdout = s;
                    res.Stderr = errBuf.ToString();
                }
                return res;
            }
        }

        /// <summary>
        /// Writes stdinPayload, then returns the first stdout line accepted by matchLine,
        /// closing stdin so the server exits.
        /// </summary>
        public static ProcessResult RunRpcCommand(
            string exePath,
            string arguments,
            string workDir,
            int timeoutSeconds,
            string stdinPayload,
            Func<string, bool> matchLine)
        {
            ProcessResult res = new ProcessResult { Stdout = "", Stderr = "" };

            using (JobObjectHandle job = new JobObjectHandle())
            using (Process proc = new Process())
            {
                proc.StartInfo = CreateStartInfo(exePath, arguments, workDir, null);
                if (!TryStart(proc, job, res)) return res;

                try
                {
                    byte[] payloadBytes = new UTF8Encoding(false).GetBytes(stdinPayload ?? "");
                    proc.StandardInput.BaseStream.Write(payloadBytes, 0, payloadBytes.Length);
                    proc.StandardInput.BaseStream.Flush();
                }
                catch { }

                string matchedLine = null;
                bool exceeded = false;

                Thread outThread = StartReader(() =>
                {
                    int totalBytes = 0;
                    string line;
                    while ((line = proc.StandardOutput.ReadLine()) != null)
                    {
                        totalBytes += Encoding.UTF8.GetByteCount(line) + 1;
                        if (totalBytes > DefaultMaxStdoutBytes)
                        {
                            exceeded = true;
                            job.Terminate((uint)ExitOutputLimit);
                            break;
                        }
                        if (matchedLine == null && matchLine(line))
                        {
                            matchedLine = line;
                            try { proc.StandardInput.Close(); } catch { }
                        }
                    }
                });

                Thread errThread = StartReader(() =>
                {
                    char[] discard = new char[2048];
                    while (proc.StandardError.Read(discard, 0, discard.Length) > 0) { }
                });

                if (!WaitOrKill(proc, job, timeoutSeconds, outThread, errThread, res)) return res;
                if (exceeded)
                {
                    res.ExitCode = ExitOutputLimit;
                    return res;
                }

                res.ExitCode = proc.ExitCode;
                if (proc.ExitCode == 0 && matchedLine != null)
                {
                    res.Stdout = matchedLine;
                }
                return res;
            }
        }

        private static bool TryStart(Process proc, JobObjectHandle job, ProcessResult res)
        {
            try
            {
                if (!proc.Start())
                {
                    res.ExitCode = 127;
                    return false;
                }
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                res.ExitCode = ex.NativeErrorCode == 2 || ex.NativeErrorCode == 3 ? 127 : 1;
                res.Stderr = ex.Message;
                return false;
            }
            job.Assign(proc);
            return true;
        }

        private static Thread StartReader(Action read)
        {
            Thread t = new Thread(() =>
            {
                try { read(); }
                catch { }
            });
            t.IsBackground = true;
            t.Start();
            return t;
        }

        /// <summary>Waits for exit and drains the readers. False means the deadline passed.</summary>
        private static bool WaitOrKill(Process proc, JobObjectHandle job, int timeoutSeconds, Thread outThread, Thread errThread, ProcessResult res)
        {
            if (proc.WaitForExit(Math.Max(1, timeoutSeconds) * 1000))
            {
                outThread.Join(2000);
                errThread.Join(1000);
                return true;
            }
            res.TimedOut = true;
            job.Terminate((uint)ExitTimeout);
            try { proc.Kill(); } catch { }
            proc.WaitForExit(2000);
            outThread.Join(1000);
            errThread.Join(500);
            res.ExitCode = ExitTimeout;
            res.Stderr = "UsageBar collection deadline expired";
            return false;
        }
    }
}
