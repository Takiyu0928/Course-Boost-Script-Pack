using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using TimeSaver.App;
using TimeSaver.Core;
using TimeSaver.Ui;

namespace TimeSaver.Tests
{
    /// <summary>
    /// Off-screen UI smoke test for the redesigned 2-column master-detail launcher.
    /// Verifies layout, original app icon preservation, dual-theme switching, global navigation,
    /// removal of defensive clutter, and delegates to Draft / Account UI suites.
    /// </summary>
    public static class UiSmoke
    {
        public static int Run()
        {
            Runner runner = new Runner();
            runner.Section("新版界面契约（离屏渲染）");

            string root = Temp.NewDirectory("uiroot");
            PathResolver paths = PathResolver.ForRoot(root);
            LauncherContext context = LauncherContext.Create(paths);

            WindowStateStore state = new WindowStateStore();
            state.CloseToTray = false;
            state.IsDarkTheme = true;

            MainWindow.SuppressTrayForTests = true;
            string statePath = Path.Combine(root, "state.json");
            MainWindow window = new MainWindow(context, state, statePath);
            window.Width = 1040;
            window.Height = 700;

            try
            {
                FrameworkElement content = OffscreenUi.Layout(window);

                runner.True("保留原始应用图标", window.Icon != null, "window.Icon 为 null");

                List<TabControl> tabs = OffscreenUi.FindAll<TabControl>(content);
                runner.EqualInt("移除旧版 5 页签 TabControl", 0, tabs.Count);

                Button primaryBtn = FindButtonByName(content, "PrimaryActionButton");
                runner.True("顶部存在主操作按钮（启动）", primaryBtn != null, "未找到 PrimaryActionButton");
                runner.Equal("未运行时主按钮文案为 ▶ 启动", "▶ 启动", primaryBtn == null ? "" : Convert.ToString(primaryBtn.Content));

                Button toolboxBtn = FindButtonByName(content, "NavToolboxButton");
                Button settingsBtn = FindButtonByName(content, "NavSettingsButton");
                Button themeBtn = FindButtonByName(content, "ThemeToggleButton");
                runner.True("侧栏存在工具箱入口", toolboxBtn != null);
                runner.True("侧栏存在启动器设置入口", settingsBtn != null);
                runner.True("侧栏存在深浅色一键切换按钮", themeBtn != null);

                // Verify dark <-> light toggle works cleanly & persists
                runner.True("初始为深色主题", window.IsDarkTheme && Theme.IsDark);
                OffscreenUi.Click(themeBtn);
                content = OffscreenUi.Layout(window);
                runner.True("点击切换后变为浅色主题", !window.IsDarkTheme && !Theme.IsDark);
                runner.True("主题偏好已持久化到 state.json", !WindowStateStore.Load(statePath).IsDarkTheme);

                Button themeBtn2 = FindButtonByName(content, "ThemeToggleButton");
                OffscreenUi.Click(themeBtn2);
                content = OffscreenUi.Layout(window);
                runner.True("再次点击切回深色主题", window.IsDarkTheme && Theme.IsDark);

                // Verify Toolbox & Settings views render cleanly
                OffscreenUi.Click(FindButtonByName(content, "NavToolboxButton"));
                content = OffscreenUi.Layout(window);
                runner.Equal("切换到工具箱视图", "toolbox", window.ActiveView);

                OffscreenUi.Click(FindButtonByName(content, "NavSettingsButton"));
                content = OffscreenUi.Layout(window);
                runner.Equal("切换到启动器设置视图", "settings", window.ActiveView);

                // Verify no long defensive GPT boilerplate paragraphs remain on tool pages
                window.SelectToolById("xuexitong");
                content = OffscreenUi.Layout(window);
                List<TextBlock> texts = OffscreenUi.FindAll<TextBlock>(content);
                bool hasDefensiveBanner = false;
                for (int i = 0; i < texts.Count; i++)
                {
                    string v = texts[i].Text ?? string.Empty;
                    if (v.IndexOf("入口待确认", StringComparison.Ordinal) >= 0 ||
                        v.IndexOf("运行中只代表进程活着", StringComparison.Ordinal) >= 0)
                        hasDefensiveBanner = true;
                }
                runner.True("学习通页面已清除防御性红框与免责文案", !hasDefensiveBanner);

                window.SelectToolById("domooc");
                content = OffscreenUi.Layout(window);
                Button domoocAction = FindButtonByName(content, "PrimaryActionButton");
                OffscreenUi.Click(domoocAction);
                runner.True("domooc 预检期间按钮显示后台操作", !domoocAction.IsEnabled);
                runner.True("预检失败后在 UI 线程恢复按钮", SpinWait.SpinUntil(delegate
                {
                    Dispatcher.CurrentDispatcher.Invoke((Action)delegate { }, DispatcherPriority.ApplicationIdle);
                    Button currentAction = FindButtonByName(OffscreenUi.Layout(window), "PrimaryActionButton");
                    return currentAction != null && currentAction.IsEnabled;
                }, 3000));
            }
            catch (Exception error)
            {
                runner.True("界面构建与布局没有异常", false, error.GetType().Name + ": " + error.Message);
            }
            finally
            {
                window.Close();
                MainWindow.SuppressTrayForTests = false;
                Temp.CleanupAll();
            }

            try
            {
                DraftTests.Run(runner);
                AccountTests.Ui(runner);
                OtherAccountTests.Ui(runner);
            }
            catch (Exception error)
            {
                runner.True("草稿与账号界面测试可执行", false, error.GetType().Name + ": " + error.Message);
            }

            return runner.Summarize();
        }

        private static Button FindButtonByName(DependencyObject root, string name)
        {
            List<Button> buttons = OffscreenUi.FindAll<Button>(root);
            for (int i = 0; i < buttons.Count; i++)
                if (string.Equals(buttons[i].Name, name, StringComparison.Ordinal)) return buttons[i];
            return null;
        }
    }
}
