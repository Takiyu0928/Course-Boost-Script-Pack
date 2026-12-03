using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace TimeSaver.Core
{
    public enum LaunchOutcome
    {
        Started,
        AlreadyRunning,
        Failed
    }

    public sealed class LaunchResult
    {
        public LaunchOutcome Outcome;
        public int ProcessId;
        public string Message = string.Empty;
    }

    public enum StopOutcome
    {
        NotOwned,
        ExitedGracefully,
        StillRunning,
        ForceKilled,
        Failed
    }

    public sealed class StopResult
    {
        public StopOutcome Outcome;
        public string Message = string.Empty;
    }

    /// <summary>One process this launcher started, identified by pid **and** start time (pid reuse safe).</summary>
    public sealed class OwnedProcess
    {
        public string ToolId;
        public string ExePath;
        public int ProcessId;
        public DateTime StartTimeUtc;
        public DateTime StartedAtUtc;
        public bool Elevated;

        public bool Matches(Process process)
        {
            if (process == null) return false;
            try
            {
                if (process.Id != ProcessId) return false;
                DateTime actual;
                if (ProcessSupervisor.TryQueryProcessStartTimeUtc(process.Id, out actual))
                    return actual == StartTimeUtc;
                return process.StartTime.ToUniversalTime() == StartTimeUtc;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Starts and stops tool processes with three hard rules:
    ///
    ///  1. No shell. The executable path and its arguments are passed as an explicit list; the
    ///     command line is built only by ArgumentList.Join (never by concatenating user text into
    ///     "cmd /c ...").
    ///  2. Ownership. Only processes this launcher started are ever stopped; ownership is
    ///     re-verified with pid + start time so a recycled pid is not mistaken for ours.
    ///  3. Explicit stop. The caller chooses whether to include verified live descendants.
    /// </summary>
    public sealed class ProcessSupervisor
    {
        private const int ErrorElevationRequired = 740;
        private const int ErrorCancelled = 1223;
        private const uint ProcessQueryLimitedInformation = 0x1000;
        private const uint StillActive = 259;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessTimes(
            IntPtr processHandle,
            out long creationTime,
            out long exitTime,
            out long kernelTime,
            out long userTime);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetExitCodeProcess(IntPtr processHandle, out uint exitCode);

        [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(
            IntPtr processHandle,
            uint flags,
            StringBuilder exeName,
            ref uint size);

        private readonly Dictionary<string, OwnedProcess> _owned =
            new Dictionary<string, OwnedProcess>(StringComparer.OrdinalIgnoreCase);
        private readonly object _gate = new object();
        private readonly object _startGate = new object();

        // Test seam for deterministic unit testing of UAC elevation fallback without triggering a prompt.
        internal Func<ProcessStartInfo, Process> ProcessStarter { get; set; }
        internal Func<bool> ElevationProbe { get; set; }

        internal bool IsLauncherElevated()
        {
            if (ElevationProbe != null) return ElevationProbe();
            return IsCurrentProcessElevated();
        }

        internal static bool IsCurrentProcessElevated()
        {
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    if (identity == null) return false;
                    return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }

        internal static bool TryQueryProcessStartTimeUtc(int processId, out DateTime startTimeUtc)
        {
            startTimeUtc = DateTime.MinValue;
            IntPtr handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
            if (handle == IntPtr.Zero) return false;
            try
            {
                long creation, exit, kernel, user;
                if (!GetProcessTimes(handle, out creation, out exit, out kernel, out user)) return false;
                startTimeUtc = DateTime.FromFileTimeUtc(creation);
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        internal static bool TryQueryProcessStillActive(int processId, DateTime expectedStartTimeUtc, out bool running)
        {
            running = false;
            IntPtr handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
            if (handle == IntPtr.Zero) return false;
            try
            {
                long creation, exit, kernel, user;
                if (!GetProcessTimes(handle, out creation, out exit, out kernel, out user)) return false;
                if (DateTime.FromFileTimeUtc(creation) != expectedStartTimeUtc)
                {
                    running = false;
                    return true;
                }
                uint exitCode;
                if (!GetExitCodeProcess(handle, out exitCode)) return false;
                running = exitCode == StillActive;
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        internal static string TryQueryProcessImagePath(int processId)
        {
            IntPtr handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
            if (handle == IntPtr.Zero) return null;
            try
            {
                uint size = 1024;
                StringBuilder buffer = new StringBuilder((int)size);
                if (!QueryFullProcessImageName(handle, 0, buffer, ref size)) return null;
                return buffer.ToString(0, (int)size);
            }
            catch
            {
                return null;
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        public OwnedProcess GetOwned(string toolId)
        {
            OwnedProcess owned;
            lock (_gate)
                if (!_owned.TryGetValue(toolId, out owned)) return null;
            if (IsStillRunning(owned)) return owned;
            Forget(owned);
            return null;
        }

        public bool IsRunning(string toolId)
        {
            return GetOwned(toolId) != null;
        }

        public IList<OwnedProcess> Snapshot()
        {
            List<OwnedProcess> list;
            lock (_gate) list = new List<OwnedProcess>(_owned.Values);
            list.RemoveAll(owned => !IsStillRunning(owned));
            return list;
        }

        private static bool IsStillRunning(OwnedProcess owned)
        {
            if (owned == null) return false;
            bool running;
            if (TryQueryProcessStillActive(owned.ProcessId, owned.StartTimeUtc, out running))
                return running;
            try
            {
                using (Process process = Process.GetProcessById(owned.ProcessId))
                    return owned.Matches(process) && !process.HasExited;
            }
            catch (ArgumentException)
            {
                return false; // no such process
            }
            catch (InvalidOperationException)
            {
                return false;
            }
            catch
            {
                return false;
            }
        }

        private Process InvokeStart(ProcessStartInfo info)
        {
            if (ProcessStarter != null) return ProcessStarter(info);
            if (info.UseShellExecute && Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            {
                Process launched = null;
                Exception captured = null;
                Thread sta = new Thread(delegate()
                {
                    try { launched = Process.Start(info); }
                    catch (Exception error) { captured = error; }
                });
                sta.IsBackground = true;
                sta.SetApartmentState(ApartmentState.STA);
                sta.Start();
                sta.Join();
                if (captured != null) throw captured;
                return launched;
            }
            return Process.Start(info);
        }

        public LaunchResult Start(
            string toolId,
            string exePath,
            IEnumerable<string> arguments,
            string workingDirectory,
            IDictionary<string, string> environment,
            string expectedProcessNameHint)
        {
            lock (_startGate)
                return StartCore(toolId, exePath, arguments, workingDirectory, environment, expectedProcessNameHint);
        }

        private LaunchResult StartCore(
            string toolId,
            string exePath,
            IEnumerable<string> arguments,
            string workingDirectory,
            IDictionary<string, string> environment,
            string expectedProcessNameHint)
        {
            if (string.IsNullOrEmpty(toolId)) throw new ArgumentNullException("toolId");
            if (string.IsNullOrEmpty(exePath)) throw new ArgumentNullException("exePath");

            OwnedProcess existing = GetOwned(toolId);
            if (existing != null)
            {
                LaunchResult duplicate = new LaunchResult();
                duplicate.Outcome = LaunchOutcome.AlreadyRunning;
                duplicate.ProcessId = existing.ProcessId;
                duplicate.Message = "该工具已由启动器启动并在运行（PID " + existing.ProcessId + "）";
                return duplicate;
            }

            LaunchResult result = new LaunchResult();
            if (!File.Exists(exePath))
            {
                result.Outcome = LaunchOutcome.Failed;
                result.Message = "找不到可执行文件: " + exePath;
                return result;
            }
            if (!string.IsNullOrEmpty(workingDirectory) && !Directory.Exists(workingDirectory))
            {
                result.Outcome = LaunchOutcome.Failed;
                result.Message = "找不到工作目录: " + workingDirectory;
                return result;
            }

            string resolvedWorkDir = string.IsNullOrEmpty(workingDirectory)
                ? Path.GetDirectoryName(exePath)
                : workingDirectory;
            string joinedArgs = ArgumentList.Join(arguments ?? new string[0]);

            ProcessStartInfo startInfo = new ProcessStartInfo();
            startInfo.FileName = exePath;
            startInfo.Arguments = joinedArgs;
            startInfo.WorkingDirectory = resolvedWorkDir;
            startInfo.UseShellExecute = false;   // never route through cmd.exe / explorer
            startInfo.CreateNoWindow = false;    // console tools must keep their own console window
            startInfo.WindowStyle = ProcessWindowStyle.Normal;

            if (environment != null)
            {
                foreach (KeyValuePair<string, string> pair in environment)
                {
                    if (pair.Key == null) continue;
                    startInfo.EnvironmentVariables[pair.Key] = pair.Value ?? string.Empty;
                }
            }

            try
            {
                using (Process process = InvokeStart(startInfo))
                    return RecordStarted(toolId, exePath, process, false, expectedProcessNameHint);
            }
            catch (Win32Exception error)
            {
                if (error.NativeErrorCode == ErrorElevationRequired)
                {
                    if (environment != null && environment.Count > 0)
                    {
                        result.Outcome = LaunchOutcome.Failed;
                        result.Message = "启动失败: 该程序需要管理员权限，但不能附带自定义环境变量通过 UAC 启动";
                        return result;
                    }
                    return StartElevated(toolId, exePath, joinedArgs, resolvedWorkDir, expectedProcessNameHint);
                }
                result.Outcome = LaunchOutcome.Failed;
                result.Message = "启动失败: " + error.Message;
                return result;
            }
            catch (Exception error)
            {
                result.Outcome = LaunchOutcome.Failed;
                result.Message = "启动失败: " + error.Message;
                return result;
            }
        }

        /// <summary>
        /// Fallback used strictly when CreateProcess returns ERROR_ELEVATION_REQUIRED (740) because
        /// the target executable's own manifest declares requireAdministrator (e.g. Xuexitong start.exe).
        /// </summary>
        private LaunchResult StartElevated(
            string toolId,
            string exePath,
            string joinedArgs,
            string workingDirectory,
            string expectedProcessNameHint)
        {
            LaunchResult result = new LaunchResult();
            ProcessStartInfo elevatedInfo = new ProcessStartInfo();
            elevatedInfo.FileName = exePath;
            elevatedInfo.Arguments = joinedArgs;
            elevatedInfo.WorkingDirectory = workingDirectory;
            elevatedInfo.UseShellExecute = true;
            elevatedInfo.Verb = "runas";
            elevatedInfo.WindowStyle = ProcessWindowStyle.Normal;

            try
            {
                using (Process process = InvokeStart(elevatedInfo))
                    return RecordStarted(toolId, exePath, process, true, expectedProcessNameHint);
            }
            catch (Win32Exception error)
            {
                result.Outcome = LaunchOutcome.Failed;
                result.Message = error.NativeErrorCode == ErrorCancelled
                    ? "已取消管理员权限授权，未启动"
                    : "管理员权限启动失败: " + error.Message;
                return result;
            }
            catch (Exception error)
            {
                result.Outcome = LaunchOutcome.Failed;
                result.Message = "管理员权限启动失败: " + error.Message;
                return result;
            }
        }

        private LaunchResult RecordStarted(
            string toolId,
            string exePath,
            Process process,
            bool elevated,
            string expectedProcessNameHint)
        {
            LaunchResult result = new LaunchResult();
            if (process == null)
            {
                result.Outcome = LaunchOutcome.Failed;
                result.Message = "进程未能启动（Process.Start 返回 null）";
                return result;
            }

            OwnedProcess owned = new OwnedProcess();
            owned.ToolId = toolId;
            owned.ExePath = exePath;
            owned.ProcessId = process.Id;
            owned.Elevated = elevated;
            DateTime queriedStart;
            if (TryQueryProcessStartTimeUtc(process.Id, out queriedStart))
            {
                owned.StartTimeUtc = queriedStart;
            }
            else
            {
                try { owned.StartTimeUtc = process.StartTime.ToUniversalTime(); }
                catch { owned.StartTimeUtc = DateTime.UtcNow; }
            }
            owned.StartedAtUtc = DateTime.UtcNow;
            lock (_gate) _owned[toolId] = owned;

            if (!string.IsNullOrEmpty(expectedProcessNameHint))
            {
                string actual;
                try { actual = process.ProcessName; }
                catch { actual = string.Empty; }
                if (actual.Length > 0 &&
                    !string.Equals(actual, expectedProcessNameHint, StringComparison.OrdinalIgnoreCase))
                {
                    result.Outcome = LaunchOutcome.Started;
                    result.ProcessId = owned.ProcessId;
                    result.Message = "已启动 PID " + owned.ProcessId + "，但进程名是 " + actual +
                                     "（预期 " + expectedProcessNameHint + ")，请确认该入口是否正确";
                    return result;
                }
            }

            result.Outcome = LaunchOutcome.Started;
            result.ProcessId = owned.ProcessId;
            result.Message = elevated
                ? "已以管理员权限启动 PID " + owned.ProcessId
                : "已启动 PID " + owned.ProcessId;
            return result;
        }

        /// <summary>Ask the owned process to close (CloseMainWindow) and wait for the grace period.</summary>
        public StopResult RequestStop(string toolId, int graceMilliseconds)
        {
            StopResult result = new StopResult();
            OwnedProcess owned = GetOwned(toolId);
            if (owned == null)
            {
                result.Outcome = StopOutcome.NotOwned;
                result.Message = "该工具不是由启动器启动的，启动器不会结束它";
                return result;
            }

            if (owned.Elevated && !IsLauncherElevated())
            {
                result.Outcome = StopOutcome.StillRunning;
                result.Message = "该工具以管理员权限运行，启动器无法跨权限关闭，请在工具窗口中手动关闭";
                return result;
            }

            Process process;
            try { process = Process.GetProcessById(owned.ProcessId); }
            catch (ArgumentException)
            {
                Forget(owned);
                result.Outcome = StopOutcome.ExitedGracefully;
                result.Message = "进程已经结束";
                return result;
            }

            using (process)
            {
                if (process.Handle == IntPtr.Zero || !owned.Matches(process))
                {
                    Forget(owned);
                    result.Outcome = StopOutcome.NotOwned;
                    result.Message = "PID " + owned.ProcessId + " 已不是启动器启动的那个进程，未做任何操作";
                    return result;
                }

                bool signalled = false;
                try { signalled = process.CloseMainWindow(); }
                catch { signalled = false; }

                if (!signalled)
                {
                    result.Outcome = StopOutcome.StillRunning;
                    result.Message = "该进程没有可关闭的窗口（控制台/后台程序），需要你手动关闭，或使用“强制结束”";
                    return result;
                }

                try
                {
                    if (process.WaitForExit(graceMilliseconds))
                    {
                        Forget(owned);
                        result.Outcome = StopOutcome.ExitedGracefully;
                        result.Message = "已请求退出，进程已结束";
                        return result;
                    }
                }
                catch (Exception error)
                {
                    result.Outcome = StopOutcome.Failed;
                    result.Message = "等待退出时出错: " + error.Message;
                    return result;
                }

                result.Outcome = StopOutcome.StillRunning;
                result.Message = "已请求关闭，但 " + graceMilliseconds + " ms 内没有退出";
                return result;
            }
        }

        /// <summary>Explicit user action only. Kills the owned process (and optionally its child tree); never a stranger.</summary>
        public StopResult ForceStop(string toolId)
        {
            return ForceStop(toolId, false);
        }

        public StopResult ForceStop(string toolId, bool killTree, int graceMilliseconds = 0)
        {
            OwnedProcess owned = GetOwned(toolId);
            if (owned == null)
                return new StopResult { Outcome = StopOutcome.NotOwned, Message = "没有可结束的启动器进程" };

            if (owned.Elevated && !IsLauncherElevated())
                return new StopResult
                {
                    Outcome = StopOutcome.Failed,
                    Message = "该工具以管理员权限运行，启动器无法跨权限结束，请在工具窗口中手动关闭"
                };

            List<Process> children = new List<Process>();
            try
            {
                using (Process process = Process.GetProcessById(owned.ProcessId))
                {
                    // Hold the verified process handle through the stop, even if the PID becomes stale.
                    if (process.Handle == IntPtr.Zero || !owned.Matches(process))
                    {
                        Forget(owned);
                        return new StopResult { Outcome = StopOutcome.NotOwned, Message = "进程身份已变化" };
                    }

                    bool allChildrenFound = !killTree || ProcessTree.Collect(process, children);
                    bool graceful = process.HasExited || (graceMilliseconds > 0 &&
                        process.CloseMainWindow() && process.WaitForExit(graceMilliseconds));
                    if (!graceful && !TryTerminate(process))
                        return new StopResult { Outcome = StopOutcome.Failed, Message = "主进程未能结束，仍可重试" };

                    Forget(owned);
                    // Children can be spawned while the main window is closing. The root and
                    // previously verified descendants still have pinned handles for a second pass.
                    if (killTree && !ProcessTree.Collect(process, children)) allChildrenFound = false;
                    for (int i = children.Count - 1; i >= 0; i--)
                        if (!TryTerminate(children[i])) allChildrenFound = false;

                    if (!allChildrenFound)
                        return new StopResult { Outcome = StopOutcome.Failed, Message = "主进程已结束，部分子进程无法核实或结束" };
                    string message = "已结束 PID " + owned.ProcessId;
                    if (children.Count > 0) message += " 及 " + children.Count + " 个关联子进程";
                    return new StopResult { Outcome = graceful && children.Count == 0
                        ? StopOutcome.ExitedGracefully : StopOutcome.ForceKilled, Message = message };
                }
            }
            catch (Exception error)
            {
                return new StopResult { Outcome = StopOutcome.Failed, Message = "结束进程失败：" + error.Message };
            }
            finally
            {
                foreach (Process child in children) child.Dispose();
            }
        }

        private static bool TryTerminate(Process process)
        {
            try
            {
                if (!process.HasExited) process.Kill();
                return process.WaitForExit(5000);
            }
            catch
            {
                try { return process.HasExited; }
                catch { return false; }
            }
        }

        private void Forget(OwnedProcess owned)
        {
            lock (_gate)
            {
                OwnedProcess current;
                if (_owned.TryGetValue(owned.ToolId, out current) && ReferenceEquals(current, owned))
                    _owned.Remove(owned.ToolId);
            }
        }

        /// <summary>
        /// Finds processes running from the same executable, regardless of ownership.
        ///
        /// Used only to warn about a duplicate launch: the launcher never stops what it does not
        /// own. Matching is by full image path, so a same-named program elsewhere is ignored.
        /// </summary>
        public static IList<int> FindRunningByExecutable(string exePath)
        {
            List<int> found = new List<int>();
            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath)) return found;

            string full;
            try { full = Path.GetFullPath(exePath); }
            catch { return found; }

            string name = Path.GetFileNameWithoutExtension(full);
            Process[] candidates;
            try { candidates = Process.GetProcessesByName(name); }
            catch { return found; }

            for (int i = 0; i < candidates.Length; i++)
            {
                using (Process process = candidates[i])
                {
                    try
                    {
                        string imagePath = TryQueryProcessImagePath(process.Id);
                        if (string.IsNullOrEmpty(imagePath))
                        {
                            ProcessModule module = process.MainModule;
                            imagePath = module == null ? null : module.FileName;
                        }
                        if (!string.IsNullOrEmpty(imagePath) &&
                            string.Equals(Path.GetFullPath(imagePath), full, StringComparison.OrdinalIgnoreCase))
                            found.Add(process.Id);
                    }
                    catch
                    {
                        // Access to another user's process may be denied.
                    }
                }
            }
            return found;
        }
    }
}
