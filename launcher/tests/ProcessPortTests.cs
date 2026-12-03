using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using TimeSaver.Core;
using TimeSaver.Model;

namespace TimeSaver.Tests
{
    /// <summary>
    /// Dispatch-level verification with controlled helper processes (this executable in
    /// "--sleep" mode). No real tool is started, so nothing can touch a login, a course or a
    /// model request.
    /// </summary>
    public static class ProcessAndPortTests
    {
        public static void Run(Runner runner)
        {
            ProcessOwnership(runner);
            ElevationFallback(runner);
            ForeignProcessUntouched(runner);
            ProcessTreeStop(runner, false);
            ProcessTreeStop(runner, true);
            PortIdentity(runner);
            Catalog(runner);
        }

        private static string SelfPath()
        {
            return Process.GetCurrentProcess().MainModule.FileName;
        }

        private static void ProcessOwnership(Runner runner)
        {
            runner.Section("进程所有权 / 防重复 / 安全退出");

            ProcessSupervisor supervisor = new ProcessSupervisor();
            string workDirectory = Temp.NewDirectory("proc");
            string self = SelfPath();

            LaunchResult started = supervisor.Start(
                "helper", self, new string[] { "--sleep", "30000" }, workDirectory, null, null);

            runner.Equal("启动自己启动的辅助进程", "Started", started.Outcome.ToString());
            runner.True("记录包含 PID", started.ProcessId > 0, "pid=" + started.ProcessId);
            runner.True("查询为运行中", supervisor.IsRunning("helper"), "IsRunning=false");
            runner.True("GetOwned 返回进程记录", supervisor.GetOwned("helper") != null, "null");

            LaunchResult duplicate = supervisor.Start(
                "helper", self, new string[] { "--sleep", "30000" }, workDirectory, null, null);
            runner.Equal("同一工具重复启动被拒绝", "AlreadyRunning", duplicate.Outcome.ToString());

            LaunchResult otherTool = supervisor.Start(
                "helper-2", self, new string[] { "--sleep", "30000" }, workDirectory, null, null);
            runner.Equal("不同工具可以并行启动", "Started", otherTool.Outcome.ToString());

            LaunchResult missing = supervisor.Start(
                "missing", Path.Combine(workDirectory, "does-not-exist.exe"), null, workDirectory, null, null);
            runner.Equal("可执行文件缺失时失败", "Failed", missing.Outcome.ToString());
            runner.True("失败信息包含路径", missing.Message.IndexOf("does-not-exist", StringComparison.Ordinal) >= 0,
                missing.Message);

            StopResult graceful = supervisor.RequestStop("helper", 400);
            runner.True("控制台进程无法优雅关闭（返回 StillRunning）或已退出",
                graceful.Outcome == StopOutcome.StillRunning || graceful.Outcome == StopOutcome.ExitedGracefully,
                graceful.Outcome + ": " + graceful.Message);
            runner.True("未退出时仍被认为拥有该进程", supervisor.IsRunning("helper") || graceful.Outcome == StopOutcome.ExitedGracefully,
                "IsRunning=false 但进程应仍在");

            StopResult forced = supervisor.ForceStop("helper");
            runner.Equal("强制结束只作用于自己那个进程", "ForceKilled", forced.Outcome.ToString());
            runner.True("强制结束后不再运行", !supervisor.IsRunning("helper"), "IsRunning=true");

            StopResult notOwned = supervisor.RequestStop("never-started", 100);
            runner.Equal("未启动过的工具返回 NotOwned", "NotOwned", notOwned.Outcome.ToString());
            StopResult forceNotOwned = supervisor.ForceStop("never-started");
            runner.Equal("未启动过的工具拒绝强制结束", "NotOwned", forceNotOwned.Outcome.ToString());

            StopResult second = supervisor.ForceStop("helper-2");
            runner.Equal("第二个进程同样只被强制结束一次", "ForceKilled", second.Outcome.ToString());
            Thread.Sleep(200);
        }

        private static void ElevationFallback(Runner runner)
        {
            runner.Section("管理员权限进程（ERROR 740）自动提权与状态识别");

            string self = SelfPath();
            string workDirectory = Temp.NewDirectory("elev");

            string queriedPath = ProcessSupervisor.TryQueryProcessImagePath(Process.GetCurrentProcess().Id);
            runner.True("有限权限查询可读取进程完整路径",
                !string.IsNullOrEmpty(queriedPath) &&
                string.Equals(Path.GetFullPath(queriedPath), Path.GetFullPath(self), StringComparison.OrdinalIgnoreCase),
                queriedPath ?? "null");
            DateTime queriedStart;
            runner.True("有限权限查询可读取进程创建时间",
                ProcessSupervisor.TryQueryProcessStartTimeUtc(Process.GetCurrentProcess().Id, out queriedStart) &&
                queriedStart > DateTime.MinValue,
                queriedStart.ToString("O"));

            // 1. Simulate Win32 error 740 on CreateProcess, verify fallback to UseShellExecute=true + Verb=runas
            List<ProcessStartInfo> calls = new List<ProcessStartInfo>();
            int spawnedPid = 0;
            try
            {
                ProcessSupervisor supervisor = new ProcessSupervisor();
                supervisor.ElevationProbe = delegate() { return false; };
                supervisor.ProcessStarter = delegate(ProcessStartInfo info)
                {
                    calls.Add(info);
                    if (!info.UseShellExecute) throw new Win32Exception(740, "请求的操作需要提升。");
                    ProcessStartInfo real = new ProcessStartInfo();
                    real.FileName = self;
                    real.Arguments = "--sleep 25000";
                    real.WorkingDirectory = workDirectory;
                    real.UseShellExecute = false;
                    real.CreateNoWindow = true;
                    Process started = Process.Start(real);
                    if (started != null) spawnedPid = started.Id;
                    return started;
                };

                LaunchResult launched = supervisor.Start("xuexitong", self, new string[0], workDirectory, null, null);
                runner.Equal("错误 740 后回退 UAC 启动成功", "Started", launched.Outcome.ToString());
                runner.EqualInt("先后尝试直接启动与提权启动共 2 次", 2, calls.Count);
                runner.True("第 1 次使用 UseShellExecute=false", !calls[0].UseShellExecute);
                runner.True("第 2 次使用 UseShellExecute=true", calls[1].UseShellExecute);
                runner.Equal("第 2 次使用 Verb=runas", "runas", calls[1].Verb);
                runner.True("返回文案包含管理员权限提示", launched.Message.IndexOf("管理员权限", StringComparison.Ordinal) >= 0, launched.Message);
                runner.True("提权进程标记 Elevated=true", supervisor.GetOwned("xuexitong") != null && supervisor.GetOwned("xuexitong").Elevated);
                runner.True("提权进程被识别为运行中", supervisor.IsRunning("xuexitong"));

                StopResult stopSoft = supervisor.RequestStop("xuexitong", 200);
                runner.Equal("非管理员启动器软停止提权进程返回 StillRunning", "StillRunning", stopSoft.Outcome.ToString());
                runner.True("软停止提示在工具窗口手动关闭", stopSoft.Message.IndexOf("手动关闭", StringComparison.Ordinal) >= 0, stopSoft.Message);

                StopResult stopHard = supervisor.ForceStop("xuexitong", true, 200);
                runner.Equal("非管理员启动器强停提权进程返回 Failed", "Failed", stopHard.Outcome.ToString());
                runner.True("强停提示在工具窗口手动关闭", stopHard.Message.IndexOf("手动关闭", StringComparison.Ordinal) >= 0, stopHard.Message);
                using (Process check = Process.GetProcessById(spawnedPid))
                    runner.True("提权进程未被误杀", !check.HasExited);
            }
            finally
            {
                if (spawnedPid > 0)
                {
                    try
                    {
                        using (Process p = Process.GetProcessById(spawnedPid))
                        {
                            if (!p.HasExited) p.Kill();
                        }
                    }
                    catch { }
                }
            }

            // 2. Simulate UAC cancellation (Win32 error 1223)
            ProcessSupervisor cancelSup = new ProcessSupervisor();
            cancelSup.ProcessStarter = delegate(ProcessStartInfo info)
            {
                if (!info.UseShellExecute) throw new Win32Exception(740, "请求的操作需要提升。");
                throw new Win32Exception(1223, "操作已被用户取消。");
            };
            LaunchResult cancelled = cancelSup.Start("uac-cancel", self, new string[0], workDirectory, null, null);
            runner.Equal("取消 UAC 授权返回 Failed", "Failed", cancelled.Outcome.ToString());
            runner.True("取消 UAC 提示明确", cancelled.Message.IndexOf("取消管理员权限授权", StringComparison.Ordinal) >= 0, cancelled.Message);

            // 3. Refuse UAC fallback when custom environment variables are required
            ProcessSupervisor envSup = new ProcessSupervisor();
            int envAttempts = 0;
            envSup.ProcessStarter = delegate(ProcessStartInfo info)
            {
                envAttempts++;
                throw new Win32Exception(740, "请求的操作需要提升。");
            };
            Dictionary<string, string> env = new Dictionary<string, string>();
            env["HF_HOME"] = workDirectory;
            LaunchResult envFail = envSup.Start("uac-env", self, new string[0], workDirectory, env, null);
            runner.Equal("带自定义环境变量拒绝提权回退", "Failed", envFail.Outcome.ToString());
            runner.EqualInt("拒绝回退后不再二次启动", 1, envAttempts);
        }

        private static void ForeignProcessUntouched(Runner runner)
        {
            runner.Section("外部实例：只提示，不接管、不结束");

            string self = SelfPath();
            ProcessStartInfo info = new ProcessStartInfo();
            info.FileName = self;
            info.Arguments = ArgumentList.Join(new string[] { "--sleep", "25000" });
            info.UseShellExecute = false;
            info.CreateNoWindow = true;

            Process foreign = null;
            try
            {
                foreign = Process.Start(info);
                runner.True("外部辅助进程启动成功", foreign != null, "null");
                Thread.Sleep(300);

                IList<int> byPath = ProcessSupervisor.FindRunningByExecutable(self);
                runner.True("按镜像路径能发现外部实例", byPath.Count >= 1, "count=" + byPath.Count);
                bool contains = false;
                for (int i = 0; i < byPath.Count; i++) if (byPath[i] == foreign.Id) contains = true;
                string pidList = string.Empty;
                for (int i = 0; i < byPath.Count; i++)
                    pidList += (i == 0 ? string.Empty : ",") + byPath[i];
                runner.True("发现结果包含该 PID", contains, "pids=" + pidList);

                ProcessSupervisor supervisor = new ProcessSupervisor();
                runner.True("外部实例不在启动器记录里", supervisor.GetOwned("foreign") == null, "GetOwned 不为 null");
                StopResult attempt = supervisor.RequestStop("foreign", 100);
                runner.Equal("对外部实例返回 NotOwned", "NotOwned", attempt.Outcome.ToString());
                runner.True("外部实例仍在运行（没有被结束）", !foreign.HasExited, "HasExited=true");
            }
            finally
            {
                if (foreign != null)
                {
                    try { if (!foreign.HasExited) foreign.Kill(); } catch { }
                    try { foreign.Dispose(); } catch { }
                }
            }
        }

        private static void PortIdentity(Runner runner)
        {
            runner.Section("端口身份识别（不按端口杀进程）");

            PortProbeResult closed = PortProbe.ProbeAnswerService(FindFreePort(), 300);
            runner.Equal("空闲端口判定为 Closed", "Closed", closed.State.ToString());

            using (FakeHttpServer ours = new FakeHttpServer(
                "{\"ok\":true,\"mode\":\"local-only\",\"bank\":3,\"port\":8791}", 200))
            {
                PortProbeResult result = PortProbe.ProbeAnswerService(ours.Port, 500);
                runner.Equal("domooc 健康体判定为 OurService", "OurService", result.State.ToString());
                runner.True("识别细节含 local-only", result.Detail.IndexOf("local-only", StringComparison.Ordinal) >= 0,
                    result.Detail);
            }

            using (FakeHttpServer foreign = new FakeHttpServer("{\"hello\":\"world\"}", 200))
            {
                PortProbeResult result = PortProbe.ProbeAnswerService(foreign.Port, 500);
                runner.Equal("其它 HTTP 服务判定为 Foreign", "Foreign", result.State.ToString());
                runner.True("冲突信息明确说明未识别", result.Detail.IndexOf("其它程序", StringComparison.Ordinal) >= 0,
                    result.Detail);
            }

            using (FakeHttpServer unauthorized = new FakeHttpServer("{\"error\":\"denied\"}", 401))
            {
                PortProbeResult result = PortProbe.ProbeAnswerService(unauthorized.Port, 500);
                runner.Equal("401 服务判定为 Foreign", "Foreign", result.State.ToString());
            }
        }

        private static void ProcessTreeStop(Runner runner, bool killTree)
        {
            runner.Section(killTree ? "结束进程树并隔离外部实例" : "关闭进程树选项时仅结束主进程");
            string directory = Temp.NewDirectory("process-tree");
            string childPid = Path.Combine(directory, "child.txt");
            string grandchildPid = Path.Combine(directory, "grandchild.txt");
            string exe = SelfPath();
            ProcessSupervisor supervisor = new ProcessSupervisor();
            using (Process foreign = Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = "--sleep 20000",
                UseShellExecute = false,
                CreateNoWindow = true
            }))
            {
                Process child = null;
                Process grandchild = null;
                try
                {
                    LaunchResult root = supervisor.Start("tree", exe,
                        new string[] { "--spawn-sleeper", childPid, grandchildPid }, directory, null, null);
                    runner.Equal("辅助进程树启动", "Started", root.Outcome.ToString());
                    child = WaitForHelper(childPid);
                    grandchild = WaitForHelper(grandchildPid);
                    StopResult result = supervisor.ForceStop("tree", killTree);
                    runner.Equal("结束操作成功", "ForceKilled", result.Outcome.ToString());
                    runner.True("主进程已结束", !supervisor.IsRunning("tree"));
                    runner.True("子进程状态符合开关设置", child.HasExited == killTree);
                    runner.True("孙进程状态符合开关设置", grandchild.HasExited == killTree);
                    runner.True("同路径外部实例保持运行", !foreign.HasExited);
                }
                finally
                {
                    if (supervisor.IsRunning("tree")) supervisor.ForceStop("tree", true);
                    if (grandchild != null) { if (!grandchild.HasExited) grandchild.Kill(); grandchild.Dispose(); }
                    if (child != null) { if (!child.HasExited) child.Kill(); child.Dispose(); }
                    if (!foreign.HasExited) foreign.Kill();
                }
            }
        }

        private static Process WaitForHelper(string path)
        {
            for (int i = 0; i < 100; i++)
            {
                int pid;
                if (File.Exists(path) && int.TryParse(File.ReadAllText(path), out pid))
                    return Process.GetProcessById(pid);
                Thread.Sleep(25);
            }
            throw new TimeoutException("辅助进程未报告 PID");
        }

        private static void Catalog(Runner runner)
        {
            runner.Section("工具清单与入口证据");

            PathResolver paths = PathResolver.ForRoot(Temp.NewDirectory("catalog"));
            ToolCatalog catalog = ToolCatalog.CreateDefault(paths);

            runner.EqualInt("内置 4 个工具", 4, catalog.Tools.Count);
            runner.True("包含 autovisor", catalog.Find("autovisor") != null, "未找到");
            runner.True("包含 unipus", catalog.Find("unipus") != null, "未找到");
            runner.True("包含 domooc", catalog.Find("domooc") != null, "未找到");
            runner.True("包含 xuexitong", catalog.Find("xuexitong") != null, "未找到");

            ToolDefinition unipus = catalog.Find("unipus");
            ToolEntryPoint unipusEntry = unipus.Entries[0];
            runner.True("Unipus 带 HF_HOME", unipusEntry.Environment.ContainsKey("HF_HOME"), "缺 HF_HOME");
            runner.True("Unipus 带 HF_ENDPOINT", unipusEntry.Environment.ContainsKey("HF_ENDPOINT"), "缺 HF_ENDPOINT");
            runner.Equal("HF_ENDPOINT 指向镜像", "https://hf-mirror.com", unipusEntry.Environment["HF_ENDPOINT"]);

            ToolDefinition domooc = catalog.Find("domooc");
            runner.EqualInt("domooc 三种模式", 3, domooc.Modes.Count);
            runner.True("domooc 含自动化模式", domooc.FindEntry("browser-automation") != null, "缺入口");
            runner.True("自动化模式带 -marionette",
                Array.IndexOf(domooc.FindEntry("browser-automation").Arguments, "-marionette") >= 0, "缺参数");
            runner.True("domooc 要求 user.js（远程通道检查）",
                Array.IndexOf(domooc.RequiredFiles, @"Profile\user.js") >= 0, "未要求 user.js");

            ToolDefinition xuexitong = catalog.Find("xuexitong");
            runner.True("xuexitong 目录保留字面量 exe)", xuexitong.Directory.IndexOf("exe)") >= 0, xuexitong.Directory);
            runner.True("xuexitong 有两个候选入口", xuexitong.Entries.Count == 2, "count=" + xuexitong.Entries.Count);
            bool anyUnconfirmed = false;
            foreach (ToolEntryPoint entry in xuexitong.Entries) if (!entry.Confirmed) anyUnconfirmed = true;
            runner.True("xuexitong 入口标记为未验证", anyUnconfirmed, "没有任何未验证入口");
            runner.True("xuexitong 有警告说明", xuexitong.Warnings.Count > 0, "Warnings=0");
            runner.True("入口证据引用说明文件",
                xuexitong.FindEntry("start").Evidence.IndexOf("Help.txt", StringComparison.Ordinal) >= 0,
                xuexitong.FindEntry("start").Evidence);

            string layoutRoot = Temp.NewDirectory("xuexitong-layout");
            string legacyRoot = Path.Combine(layoutRoot, @"xuexitong_shuake26.10\exe)");
            Directory.CreateDirectory(Path.Combine(legacyRoot, "task"));
            File.WriteAllText(Path.Combine(legacyRoot, "task", "main.exe"), "test fixture only");
            ToolDefinition nested = ToolCatalog.CreateDefault(PathResolver.ForRoot(layoutRoot)).Find("xuexitong");
            runner.Equal("新版 main 入口保留 task 子目录", @"task\main.exe", nested.FindEntry("main").ExeRelativePath);
            runner.Equal("新版 main 工作目录指向工具根目录", ".", nested.FindEntry("main").WorkingDirectoryRelative);
            runner.True("新版预检要求实际存在的 main 路径", Array.IndexOf(nested.RequiredFiles, @"task\main.exe") >= 0, "错误路径");
            File.WriteAllText(Path.Combine(legacyRoot, "main.exe"), "test fixture only");
            ToolDefinition legacy = ToolCatalog.CreateDefault(PathResolver.ForRoot(layoutRoot)).Find("xuexitong");
            runner.Equal("旧版根目录 main 入口优先", "main.exe", legacy.FindEntry("main").ExeRelativePath);
        }

        private static int FindFreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        /// <summary>Minimal TCP server that answers every request with a fixed HTTP response.</summary>
        private sealed class FakeHttpServer : IDisposable
        {
            private readonly TcpListener _listener;
            private readonly Thread _thread;
            private readonly string _body;
            private readonly int _status;
            private volatile bool _stop;

            public FakeHttpServer(string body, int status)
            {
                _body = body ?? string.Empty;
                _status = status;
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;

                _thread = new Thread(Loop);
                _thread.IsBackground = true;
                _thread.Start();
            }

            public int Port { get; private set; }

            private void Loop()
            {
                while (!_stop)
                {
                    TcpClient client = null;
                    try
                    {
                        client = _listener.AcceptTcpClient();
                        using (NetworkStream stream = client.GetStream())
                        {
                            stream.ReadTimeout = 1000;
                            byte[] buffer = new byte[4096];
                            try { stream.Read(buffer, 0, buffer.Length); }
                            catch (IOException) { }

                            byte[] body = Encoding.UTF8.GetBytes(_body);
                            string head = "HTTP/1.1 " + _status + " X\r\n" +
                                          "Content-Type: application/json\r\n" +
                                          "Content-Length: " + body.Length + "\r\n" +
                                          "Connection: close\r\n\r\n";
                            byte[] headBytes = Encoding.ASCII.GetBytes(head);
                            stream.Write(headBytes, 0, headBytes.Length);
                            stream.Write(body, 0, body.Length);
                            stream.Flush();
                        }
                    }
                    catch
                    {
                        // ignore and keep serving
                    }
                    finally
                    {
                        if (client != null) { try { client.Close(); } catch { } }
                    }
                }
            }

            public void Dispose()
            {
                _stop = true;
                try { _listener.Stop(); } catch { }
                try { _thread.Join(1000); } catch { }
            }
        }
    }
}
