using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using TimeSaver.App;
using TimeSaver.Core;
using TimeSaver.Ui;

namespace TimeSaver.Tests
{
    /// <summary>
    /// Regression: unsaved form drafts survive tool switches, theme switches, combo backfill
    /// and combo reverts, never leak secrets to state.json or logs, and save without modal nagging.
    /// </summary>
    public static class DraftTests
    {
        private const string AutovisorIni =
            "[user-account]\r\n" +
            "; 保留注释\r\n" +
            "username = file-user\r\n" +
            "password =\r\n" +
            "\r\n" +
            "[browser-option]\r\n" +
            "driver = Edge\r\n" +
            "EXE_PATH =\r\n" +
            "\r\n" +
            "[course-url]\r\n" +
            "URL1 = https://file.example/1\r\n" +
            "URLn =\r\n";

        private const string UnipusJson =
            "{\r\n" +
            "  \"base_url\": \"https://api.deepseek.com\",\r\n" +
            "  \"model\": \"deepseek-chat\",\r\n" +
            "  \"learning_strategy\": \"learn_all_compusory_course\",\r\n" +
            "  \"max_tokens\": 2000,\r\n" +
            "  \"temperature\": 0.3,\r\n" +
            "  \"interval_ms\": 3000,\r\n" +
            "  \"api_key\": \"sk-file\"\r\n" +
            "}\r\n";

        public static void Run(Runner runner)
        {
            runner.Section("未保存草稿跨切换与跨深浅主题保留");

            string root = Temp.NewDirectory("draft root Example User's 草稿");
            Directory.CreateDirectory(Path.Combine(root, "launcher"));
            Directory.CreateDirectory(Path.Combine(root, "domooc_free"));

            string autovisorDir = Path.Combine(root, "Autovisor-3.18.4-windows-amd64");
            Directory.CreateDirectory(autovisorDir);
            string iniPath = Path.Combine(autovisorDir, "config.ini");
            File.WriteAllText(iniPath, AutovisorIni, new UTF8Encoding(false));

            string unipusDir = Path.Combine(root, "UnipusAI-v3.6-windows-x86-64");
            Directory.CreateDirectory(unipusDir);
            File.WriteAllText(Path.Combine(unipusDir, "config.json"), UnipusJson, new UTF8Encoding(false));

            PathResolver paths = PathResolver.ForRoot(root);
            LauncherContext context = LauncherContext.Create(paths);
            MainWindow.SuppressTrayForTests = true;

            WindowStateStore state = new WindowStateStore { CloseToTray = false };
            MainWindow window = new MainWindow(context, state, Path.Combine(root, "state.json"));

            List<string> alerts = new List<string>();
            int confirmCount = 0;
            window.ConfirmHook = delegate(string text, string caption) { confirmCount++; return true; };
            window.AlertHook = delegate(string text, string caption) { alerts.Add(caption + ": " + text); };

            try
            {
                FrameworkElement content = OffscreenUi.Layout(window);

                /* --- A. 新建未修改的表单不显示底部保存浮条 --- */
                window.SelectToolById("autovisor");
                content = OffscreenUi.Layout(window);
                Border saveBar = FindBorderByName(content, "StickySaveBar");
                runner.True("未修改时隐藏保存浮条", saveBar != null && saveBar.Visibility != Visibility.Visible);

                /* --- B. 驱动下拉框草稿 + 回填 + 切换工具 + 切换深浅主题 --- */
                ComboBox driver = FindComboByName(content, "AutovisorDriver");
                runner.True("找到驱动下拉框", driver != null);
                if (driver == null) return;
                runner.Equal("驱动初始值来自文件", "Edge", driver.Text);

                driver.Text = "Chrome";
                content = OffscreenUi.Layout(window);
                runner.True("修改后显示底部保存浮条", FindBorderByName(content, "StickySaveBar").Visibility == Visibility.Visible);

                OffscreenUi.RaiseBackfill(driver);
                content = OffscreenUi.Layout(window);
                runner.Equal("回填事件后下拉框保持草稿值", "Chrome", FindComboByName(content, "AutovisorDriver").Text);

                for (int round = 1; round <= 2; round++)
                {
                    ComboBox cur = FindComboByName(content, "AutovisorDriver");
                    if (cur != null) OffscreenUi.RaiseBackfill(cur);
                    window.SelectToolById("unipus");
                    content = OffscreenUi.Layout(window);
                    window.SelectToolById("autovisor");
                    content = OffscreenUi.Layout(window);
                    runner.Equal("第 " + round + " 次切换往返后驱动草稿仍在", "Chrome", FindComboByName(content, "AutovisorDriver").Text);
                }

                // Edit username & password, then switch theme!
                TextBox username = FindTextByName(content, "AutovisorUsername");
                PasswordBox password = FindPasswordByName(content, "AutovisorPassword");
                runner.Equal("账号初始值来自文件", "file-user", username.Text);
                username.Text = "草稿用户";
                password.Password = "草稿秘密";

                window.SetTheme(false); // dark -> light
                content = OffscreenUi.Layout(window);
                runner.Equal("切换主题后账号草稿仍在", "草稿用户", FindTextByName(content, "AutovisorUsername").Text);
                runner.Equal("切换主题后密码草稿仍在", "草稿秘密", FindPasswordByName(content, "AutovisorPassword").Password);
                runner.Equal("切换主题后驱动草稿仍在", "Chrome", FindComboByName(content, "AutovisorDriver").Text);
                runner.True("切换主题后保存浮条仍可见", FindBorderByName(content, "StickySaveBar").Visibility == Visibility.Visible);

                /* --- C. 草稿期间秘密不落盘 --- */
                runner.True("state.json 不含密码草稿", !FileContains(root, "state.json", "草稿秘密"));
                runner.True("日志不含密码草稿", !AnyFileContains(Path.Combine(root, "launcher", "logs"), "草稿秘密"));

                /* --- D. 零弹窗直接保存配置 --- */
                OffscreenUi.Click(OffscreenUi.FindButton(content, "保存配置"));
                content = OffscreenUi.Layout(window);
                runner.EqualInt("保存配置不弹出确认框", 0, confirmCount);
                string afterSave = File.ReadAllText(iniPath, new UTF8Encoding(false));
                runner.True("保存后写入新账号", afterSave.IndexOf("username = 草稿用户", StringComparison.Ordinal) >= 0, afterSave);
                runner.True("保存后写入新驱动", afterSave.IndexOf("driver = Chrome", StringComparison.Ordinal) >= 0, afterSave);
                runner.True("保存后注释保留", afterSave.IndexOf("; 保留注释", StringComparison.Ordinal) >= 0, afterSave);
                runner.True("保存后隐藏保存浮条", FindBorderByName(content, "StickySaveBar").Visibility != Visibility.Visible);
                runner.Equal("保存后清除内存密码输入", "", FindPasswordByName(content, "AutovisorPassword").Password);

                /* --- E. 下拉框改回原值回归（Chrome -> Edge -> Chrome / Unipus strategy） --- */
                ComboBox drv = FindComboByName(content, "AutovisorDriver");
                drv.Text = "Edge";
                content = OffscreenUi.Layout(window);
                FindComboByName(content, "AutovisorDriver").Text = "Chrome"; // back to file value
                content = OffscreenUi.Layout(window);
                window.SelectToolById("unipus");
                content = OffscreenUi.Layout(window);
                window.SelectToolById("autovisor");
                content = OffscreenUi.Layout(window);
                runner.Equal("改回文件原值后跨重建仍为 Chrome", "Chrome", FindComboByName(content, "AutovisorDriver").Text);

                window.SelectToolById("unipus");
                content = OffscreenUi.Layout(window);
                ComboBox strat = FindComboByName(content, "UnipusStrategy");
                runner.True("找到 Unipus 学习策略下拉框", strat != null);
                strat.Text = "learn_all_course";
                content = OffscreenUi.Layout(window);
                window.SelectToolById("autovisor");
                content = OffscreenUi.Layout(window);
                window.SelectToolById("unipus");
                content = OffscreenUi.Layout(window);
                runner.Equal("Unipus 学习策略草稿跨切换保留", "learn_all_course", FindComboByName(content, "UnipusStrategy").Text);

                // Discard button clears draft
                OffscreenUi.Click(OffscreenUi.FindButton(content, "放弃"));
                content = OffscreenUi.Layout(window);
                runner.Equal("点击放弃后恢复文件策略值", "learn_all_compusory_course", FindComboByName(content, "UnipusStrategy").Text);

                runner.True("整个过程无错误弹窗", alerts.Count == 0, string.Join(" | ", alerts.ToArray()));
            }
            catch (Exception error)
            {
                runner.True("草稿测试没有异常", false, error.GetType().Name + ": " + error.Message);
            }
            finally
            {
                window.Close();
                MainWindow.SuppressTrayForTests = false;
                Temp.CleanupAll();
            }
        }

        private static ComboBox FindComboByName(DependencyObject root, string name)
        {
            foreach (ComboBox box in OffscreenUi.FindAll<ComboBox>(root))
                if (string.Equals(box.Name, name, StringComparison.Ordinal)) return box;
            return null;
        }

        private static TextBox FindTextByName(DependencyObject root, string name)
        {
            foreach (TextBox box in OffscreenUi.FindAll<TextBox>(root))
                if (string.Equals(box.Name, name, StringComparison.Ordinal)) return box;
            return null;
        }

        private static PasswordBox FindPasswordByName(DependencyObject root, string name)
        {
            foreach (PasswordBox box in OffscreenUi.FindAll<PasswordBox>(root))
                if (string.Equals(box.Name, name, StringComparison.Ordinal)) return box;
            return null;
        }

        private static Border FindBorderByName(DependencyObject root, string name)
        {
            foreach (Border b in OffscreenUi.FindAll<Border>(root))
                if (string.Equals(b.Name, name, StringComparison.Ordinal)) return b;
            return null;
        }

        private static bool FileContains(string root, string fileName, string needle)
        {
            string path = Path.Combine(root, fileName);
            if (!File.Exists(path)) return false;
            return File.ReadAllText(path, new UTF8Encoding(false)).IndexOf(needle, StringComparison.Ordinal) >= 0;
        }

        private static bool AnyFileContains(string directory, string needle)
        {
            try
            {
                if (!Directory.Exists(directory)) return false;
                foreach (string file in Directory.GetFiles(directory, "*", SearchOption.AllDirectories))
                    if (File.ReadAllText(file, new UTF8Encoding(false)).IndexOf(needle, StringComparison.Ordinal) >= 0)
                        return true;
            }
            catch { }
            return false;
        }
    }
}
