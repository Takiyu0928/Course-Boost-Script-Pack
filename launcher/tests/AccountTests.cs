using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Controls;
using TimeSaver.App;
using TimeSaver.Config;
using TimeSaver.Core;
using TimeSaver.Model;
using TimeSaver.Ui;

namespace TimeSaver.Tests
{
    public static class AccountTests
    {
        private const string Fixture = "{\"username\":\"old-user\",\"password\":\"old-password\",\"api_key\":\"test-api\",\"model\":\"test-model\",\"cookie\":\"old-session\",\"refresh_token\":\"old-refresh\",\"open_id\":\"old-id\",\"course_id\":\"old-course\",\"class_id\":\"old-class\",\"unknown\":{\"keep\":true}}";

        private static JsonValue Read(string path) { return JsonDocument.Parse(File.ReadAllText(path)).Root; }

        public static void Model(Runner runner)
        {
            runner.Section("Unipus 账号保存与凭证隔离");
            string directory = Temp.NewDirectory("account-model");
            string path = Path.Combine(directory, "config.json");
            File.WriteAllText(path, Fixture, new UTF8Encoding(false));
            BackupService backups = new BackupService(Path.Combine(directory, "backups"));
            UnipusSettings settings = UnipusSettings.Load(path);
            runner.Equal("读取账号", "old-user", settings.Username);
            runner.True("识别已保存密码", settings.PasswordConfigured);
            settings.SaveAccount(backups, "old-user", SecretChange.Keep, "ignored");
            runner.Equal("留空保存保留密码", "old-password", Read(path).Get("password").Text);
            runner.Equal("未更改凭证时保留会话", "old-session", Read(path).Get("cookie").Text);
            string before = File.ReadAllText(path);
            runner.Throws("换账号不允许复用旧密码", delegate { settings.SaveAccount(backups, "new-user", SecretChange.Keep, ""); });
            runner.Equal("校验失败不改文件", before, File.ReadAllText(path));
            // Simulate a separate AI settings save after the account form loaded.
            UnipusSettings newer = UnipusSettings.Load(path);
            newer.Model = "newer-model";
            newer.Save(backups, SecretChange.Keep, "");
            string backup = settings.SaveAccount(backups, "new-user", SecretChange.Replace, "new-password");
            JsonValue root = Read(path);
            runner.True("换账号前生成备份", File.Exists(backup));
            runner.Equal("备份保留原账号", "old-user", Read(backup).Get("username").Text);
            runner.Equal("新账号保存", "new-user", root.Get("username").Text);
            runner.Equal("新密码保存", "new-password", root.Get("password").Text);
            runner.Equal("API Key 不被账号密码覆盖", "test-api", root.Get("api_key").Text);
            runner.Equal("保留最新 AI 设置", "newer-model", root.Get("model").Text);
            runner.Equal("换账号清除旧会话", "", root.Get("cookie").Text);
            runner.Equal("换账号清除旧刷新令牌", "", root.Get("refresh_token").Text);
            runner.Equal("换账号清除旧用户标识", "", root.Get("open_id").Text);
            runner.Equal("换账号清除旧课程", "", root.Get("course_id").Text);
            runner.True("保留未知字段", root.Get("unknown").Get("keep").AsString("") == "true");
            UnipusSettings.Load(path).SaveAccount(backups, "new-user", SecretChange.Clear, "");
            runner.Equal("显式清除账号密码", "", Read(path).Get("password").Text);
            runner.Equal("清除账号密码不清除 API Key", "test-api", Read(path).Get("api_key").Text);
        }

        public static void Ui(Runner runner)
        {
            runner.Section("Unipus 统一配置页与多账号预设切换（离屏）");
            string root = Temp.NewDirectory("account-ui");
            Directory.CreateDirectory(Path.Combine(root, "launcher"));
            string tool = Path.Combine(root, "UnipusAI-v3.6-windows-x86-64");
            Directory.CreateDirectory(tool);
            string path = Path.Combine(tool, "config.json");
            File.WriteAllText(path, Fixture, new UTF8Encoding(false));
            string executable = Path.Combine(tool, "UnipusAI.exe");
            File.Copy(typeof(AccountTests).Assembly.Location, executable);
            LauncherContext context = LauncherContext.Create(PathResolver.ForRoot(root));
            context.Profiles.Upsert("unipus", "小号预设", "preset-user", "preset-pass");

            MainWindow.SuppressTrayForTests = true;
            MainWindow window = new MainWindow(context, new WindowStateStore { CloseToTray = false }, Path.Combine(root, "state.json"));
            int confirmCount = 0;
            window.ConfirmHook = delegate { confirmCount++; return true; };
            bool alerted = false;
            window.AlertHook = delegate { alerted = true; };
            try
            {
                window.SelectToolById("unipus");
                System.Windows.FrameworkElement content = OffscreenUi.Layout(window);

                PasswordBox accountPassword = FindPassword(content, "UnipusPassword");
                PasswordBox apiKey = FindPassword(content, "UnipusApiKey");
                runner.Equal("账号密码默认不回显", "", accountPassword.Password);
                runner.Equal("API Key 默认不回显", "", apiKey.Password);

                foreach (TextBox box in OffscreenUi.FindAll<TextBox>(content))
                    if (box.Name == "UnipusUsername") box.Text = "new-user";
                accountPassword.Password = "account-draft";
                apiKey.Password = "api-draft";

                // Switch tool and come back: both secrets stay in memory draft
                window.SelectToolById("autovisor");
                OffscreenUi.Layout(window);
                window.SelectToolById("unipus");
                content = OffscreenUi.Layout(window);
                runner.Equal("切换工具保留账号密码草稿", "account-draft", FindPassword(content, "UnipusPassword").Password);
                runner.Equal("切换工具保留 API Key 草稿", "api-draft", FindPassword(content, "UnipusApiKey").Password);

                // Unified save writes both account and AI settings in one click with zero modal confirm
                OffscreenUi.Click(OffscreenUi.FindButton(content, "保存配置"));
                content = OffscreenUi.Layout(window);
                runner.EqualInt("统一保存无二次弹窗", 0, confirmCount);
                runner.Equal("统一保存写入新账号", "new-user", Read(path).Get("username").Text);
                runner.Equal("统一保存写入新密码", "account-draft", Read(path).Get("password").Text);
                runner.Equal("统一保存写入新 API Key", "api-draft", Read(path).Get("api_key").Text);
                runner.Equal("统一保存换号清除旧会话", "", Read(path).Get("cookie").Text);
                runner.Equal("保存后清除内存账号密码", "", FindPassword(content, "UnipusPassword").Password);
                runner.Equal("保存后清除内存 API Key", "", FindPassword(content, "UnipusApiKey").Password);

                // Apply saved multi-account profile via picker
                ComboBox picker = null;
                foreach (ComboBox cb in OffscreenUi.FindAll<ComboBox>(content))
                    if (cb.Name == "ProfilePicker_unipus") picker = cb;
                runner.True("存在多账号预设下拉框", picker != null && picker.Items.Count == 2);
                picker.SelectedIndex = 1;
                content = OffscreenUi.Layout(window);
                OffscreenUi.Click(OffscreenUi.FindButton(content, "保存配置"));
                content = OffscreenUi.Layout(window);
                runner.Equal("预设切换写入账号", "preset-user", Read(path).Get("username").Text);
                runner.Equal("预设切换写入密码", "preset-pass", Read(path).Get("password").Text);
                runner.Equal("预设切换保留 API Key", "api-draft", Read(path).Get("api_key").Text);

                OffscreenUi.Click(OffscreenUi.FindButton(content, "+ 存为预设"));
                content = OffscreenUi.Layout(window);
                var profiles = AccountProfileStore.Load(context.Paths.AccountProfilesFile).List("unipus");
                runner.EqualInt("界面无弹窗保存账号预设", 2, profiles.Count);
                runner.Equal("同账号可从工具配置读取密码", "preset-pass", profiles[1].Password);
                foreach (ComboBox cb in OffscreenUi.FindAll<ComboBox>(content))
                    if (cb.Name == "ProfilePicker_unipus") cb.SelectedIndex = 2;
                content = OffscreenUi.Layout(window);
                OffscreenUi.Click(OffscreenUi.FindButton(content, "删除"));
                runner.EqualInt("界面删除账号预设后写回本地文件", 1, AccountProfileStore.Load(context.Paths.AccountProfilesFile).List("unipus").Count);
                content = OffscreenUi.Layout(window);

                FindPassword(content, "UnipusPassword").Password = "draft-while-running";
                string before = File.ReadAllText(path);
                using (Process external = Process.Start(new ProcessStartInfo
                {
                    FileName = executable,
                    Arguments = "--sleep 20000",
                    UseShellExecute = false,
                    CreateNoWindow = true
                }))
                {
                    try
                    {
                        int pid = external.Id;
                        runner.True("测试入口已作为外部实例启动", System.Threading.SpinWait.SpinUntil(
                            () => ProcessSupervisor.FindRunningByExecutable(executable).Contains(pid), 2000));
                        OffscreenUi.Click(OffscreenUi.FindButton(content, "保存配置"));
                        runner.True("保存期间外部实例保持运行", !external.HasExited);
                        runner.Equal("运行期间保存保留原配置", before, File.ReadAllText(path));
                        runner.Equal("运行期间保存保留草稿", "draft-while-running", FindPassword(content, "UnipusPassword").Password);
                        runner.EqualInt("运行期间保存无确认弹窗", 0, confirmCount);
                    }
                    finally { if (!external.HasExited) external.Kill(); external.WaitForExit(2000); }
                }

                runner.True("没有错误弹窗", !alerted);
                runner.True("日志不含账号密码", context.Log.Tail(500).IndexOf("account-draft", StringComparison.Ordinal) < 0);
                runner.True("预设日志不含账号名称", context.Log.Tail(500).IndexOf("preset-user", StringComparison.Ordinal) < 0);
                runner.True("窗口状态不含密码", !File.Exists(Path.Combine(root, "state.json")) || File.ReadAllText(Path.Combine(root, "state.json")).IndexOf("account-draft", StringComparison.Ordinal) < 0);
            }
            finally
            {
                window.Close();
                MainWindow.SuppressTrayForTests = false;
                Temp.CleanupAll();
            }
        }

        private static PasswordBox FindPassword(System.Windows.DependencyObject root, string name)
        {
            foreach (PasswordBox box in OffscreenUi.FindAll<PasswordBox>(root)) if (box.Name == name) return box;
            throw new Exception("Missing password field " + name);
        }
    }
}
