using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using TimeSaver.App;
using TimeSaver.Config;
using TimeSaver.Core;
using TimeSaver.Model;
using TimeSaver.Ui;

namespace TimeSaver.Tests
{
    public static class ProfileAndThemeTests
    {
        public static void Run(Runner runner)
        {
            AccountProfiles(runner);
            ThemeAndPreferencePersistence(runner);
            UnipusUnifiedSave(runner);
            DomoocLockCleanup(runner);
            AutovisorQuickStartAndXuexitong2611(runner);
            UnipusCredentialPreflight(runner);
        }

        private static void AccountProfiles(Runner runner)
        {
            runner.Section("多账号预设存储 (AccountProfileStore)");
            string dir = Temp.NewDirectory("profiles");
            string path = Path.Combine(dir, "account-profiles.json");

            AccountProfileStore store = AccountProfileStore.Load(path);
            runner.EqualInt("空文件加载为 0 条预设", 0, store.List("unipus").Count);

            AccountProfile p1 = store.Upsert("unipus", "主账号", "13800138000", "pwd-1");
            AccountProfile p2 = store.Upsert("unipus", "室友小王", "13900139000", "pwd-2");
            store.Upsert("autovisor", "智慧树", "stu001", "pwd-3");

            runner.True("生成持久化文件", File.Exists(path));
            runner.EqualInt("unipus 有 2 条预设", 2, store.List("unipus").Count);
            runner.EqualInt("autovisor 有 1 条预设", 1, store.List("autovisor").Count);
            runner.True("显示名含脱敏账号", p1.DisplayText.IndexOf("138****8000", StringComparison.Ordinal) >= 0, p1.DisplayText);

            // Reload from disk
            AccountProfileStore reloaded = AccountProfileStore.Load(path);
            List<AccountProfile> uniList = reloaded.List("unipus");
            runner.EqualInt("重新加载后 unipus 仍为 2 条", 2, uniList.Count);
            runner.Equal("重新加载后账号正确", "13800138000", uniList[0].Username);
            runner.Equal("重新加载后密码正确", "pwd-1", uniList[0].Password);

            // Update existing label with blank password & same user -> keeps password
            reloaded.Upsert("unipus", "主账号", "13800138000", "");
            runner.Equal("同名同账号留空更新保留原密码", "pwd-1", reloaded.FindById("unipus", p1.Id).Password);

            // Delete
            runner.True("删除预设返回 true", reloaded.Delete("unipus", p2.Id));
            runner.EqualInt("删除后剩 1 条", 1, AccountProfileStore.Load(path).List("unipus").Count);

            using (FileStream locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                runner.Throws("文件被占用时拒绝更新预设", () => reloaded.Upsert("unipus", "主账号", "13800138000", "pending"));
                runner.Throws("文件被占用时拒绝删除预设", () => reloaded.Delete("unipus", p1.Id));
                runner.Equal("写入失败保持内存预设", "pwd-1", reloaded.FindById("unipus", p1.Id).Password);
                runner.EqualInt("写入失败清除临时文件", 0, Directory.GetFiles(dir, "*.timesaver-tmp").Length);
            }

            File.WriteAllText(path, "{ corrupt");
            AccountProfileStore damaged = AccountProfileStore.Load(path);
            runner.Throws("损坏的预设文件拒绝覆盖", () => damaged.Upsert("unipus", null, "u", "p"));
            runner.Equal("损坏文件保留原内容", "{ corrupt", File.ReadAllText(path));
        }

        private static void ThemeAndPreferencePersistence(Runner runner)
        {
            runner.Section("深浅主题与进程树设置持久化");
            string dir = Temp.NewDirectory("theme-state");
            string statePath = Path.Combine(dir, "state.json");

            WindowStateStore store = new WindowStateStore();
            runner.True("默认深色主题", store.IsDarkTheme);
            runner.True("默认开启进程树停止", store.KillProcessTree);

            store.IsDarkTheme = false;
            store.KillProcessTree = false;
            store.CloseToTray = false;
            store.Save(statePath);

            WindowStateStore loaded = WindowStateStore.Load(statePath);
            runner.True("浅色主题往返一致", !loaded.IsDarkTheme);
            runner.Equal("themeMode 文本为 light", "light", loaded.ThemeMode);
            runner.True("KillProcessTree 往返一致", !loaded.KillProcessTree);
            runner.True("CloseToTray 往返一致", !loaded.CloseToTray);

            loaded.IsDarkTheme = true;
            loaded.Save(statePath);
            WindowStateStore loadedDark = WindowStateStore.Load(statePath);
            runner.True("切回深色主题往返一致", loadedDark.IsDarkTheme);
        }

        private static void UnipusUnifiedSave(Runner runner)
        {
            runner.Section("UnipusAI 统一保存 (SaveAll)");
            string dir = Temp.NewDirectory("unipus-saveall");
            string path = Path.Combine(dir, "config.json");
            File.WriteAllText(path,
                "{\"username\":\"u1\",\"password\":\"p1\",\"base_url\":\"https://old\",\"model\":\"m1\",\"api_key\":\"k1\",\"cookie\":\"c1\",\"course_id\":\"cid1\",\"unknown\":42}",
                new UTF8Encoding(false));
            BackupService backups = new BackupService(Path.Combine(dir, "backups"));

            UnipusSettings settings = UnipusSettings.Load(path);
            settings.BaseUrl = "https://api.deepseek.com/v1";
            settings.Model = "deepseek-chat";
            string backup = settings.SaveAll(backups, "u2", SecretChange.Replace, "p2", SecretChange.Replace, "k2");

            runner.True("生成单份备份", File.Exists(backup));
            runner.EqualInt("只创建 1 份备份", 1, backups.List("unipus").Count);
            JsonValue root = JsonDocument.Parse(File.ReadAllText(path)).Root;
            runner.Equal("新账号已写入", "u2", root.Get("username").Text);
            runner.Equal("新密码已写入", "p2", root.Get("password").Text);
            runner.Equal("新 base_url 已写入", "https://api.deepseek.com/v1", root.Get("base_url").Text);
            runner.Equal("新 model 已写入", "deepseek-chat", root.Get("model").Text);
            runner.Equal("新 api_key 已写入", "k2", root.Get("api_key").Text);
            runner.Equal("换账号清理旧 cookie", "", root.Get("cookie").Text);
            runner.Equal("换账号清理旧 course_id", "", root.Get("course_id").Text);
            runner.Equal("保留未知字段", "42", root.Get("unknown").Text);

            settings.BaseUrl = "https://api.deepseek.com/alternate";
            settings.SaveAll(backups, "u2", SecretChange.Keep, "", SecretChange.Keep, "");
            runner.Equal("同源地址可以保留原密钥", "k2", JsonDocument.Parse(File.ReadAllText(path)).Root.Get("api_key").Text);
            string before = File.ReadAllText(path);
            settings.BaseUrl = "https://api.openai.com/v1";
            runner.Throws("更换接口来源拒绝复用已保存的密钥", () => settings.SaveAll(backups, "u2", SecretChange.Keep, "", SecretChange.Keep, ""));
            runner.Equal("校验失败保留原配置", before, File.ReadAllText(path));
        }

        private static void DomoocLockCleanup(Runner runner)
        {
            runner.Section("domooc 残留锁文件一键清理");
            string root = Temp.NewDirectory("domooc-lock");
            string profile = Path.Combine(root, "domooc_free", "Profile");
            Directory.CreateDirectory(profile);
            string lock1 = Path.Combine(profile, "parent.lock");
            string lock2 = Path.Combine(profile, "lock");
            File.WriteAllText(lock1, "");
            File.WriteAllText(lock2, "");

            LauncherContext context = LauncherContext.Create(PathResolver.ForRoot(root));
            ToolDefinition domooc = context.Catalog.Find("domooc");
            runner.True("检测到残留锁文件", context.Runner.HasDomoocLockFiles(domooc));
            string msg = context.Runner.CleanDomoocLocks(domooc);
            runner.True("清理返回成功提示", msg.IndexOf("已清理", StringComparison.Ordinal) >= 0, msg);
            runner.True("parent.lock 已删除", !File.Exists(lock1));
            runner.True("lock 已删除", !File.Exists(lock2));
            runner.True("清理后不再检测到锁文件", !context.Runner.HasDomoocLockFiles(domooc));
        }

        private static void AutovisorQuickStartAndXuexitong2611(Runner runner)
        {
            runner.Section("Autovisor 开箱即用预检与学习通 26.11.29 目录适配");

            List<string> extracted = AutovisorSettings.ExtractCourseUrls(
                "我的课程：https://studyvideoh5.zhihuishu.com/stuStudy?recruitAndCourseId=123\r\n" +
                "重复：https://studyvideoh5.zhihuishu.com/stuStudy?recruitAndCourseId=123\r\n" +
                "第二门 https://fusioncourseh5.zhihuishu.com/study?id=456");
            runner.EqualInt("自动提取并去重 2 条课程链接", 2, extracted.Count);
            runner.True("识别合法播放页链接", AutovisorSettings.IsValidCourseUrl(extracted[0]));
            runner.True("识别智慧树首页链接提示", AutovisorSettings.IsZhihuishuHomepageOnly("https://www.zhihuishu.com/"));
            runner.True("课程播放页不被误判为首页", !AutovisorSettings.IsZhihuishuHomepageOnly(extracted[0]));

            string root = Temp.NewDirectory("av-preflight");
            string avDir = Path.Combine(root, "Autovisor-3.18.4-windows-amd64");
            Directory.CreateDirectory(avDir);
            File.WriteAllText(Path.Combine(avDir, "Autovisor.exe"), "stub", new UTF8Encoding(false));
            string ini = Path.Combine(avDir, "config.ini");
            File.WriteAllText(ini, "[user-account]\r\nusername=\r\npassword=\r\n[course-url]\r\nURL1=\r\n", new UTF8Encoding(false));

            LauncherContext ctx = LauncherContext.Create(PathResolver.ForRoot(root));
            ToolDefinition av = ctx.Catalog.Find("autovisor");
            PreflightReport emptyReport = ctx.Runner.Preflight(av, av.Modes[0]);
            runner.True("未填课程链接时预检阻断启动", emptyReport.Blocked);

            File.WriteAllText(ini, "[user-account]\r\nusername=\r\npassword=\r\n[course-url]\r\nURL1=https://studyvideoh5.zhihuishu.com/stuStudy?id=1\r\n", new UTF8Encoding(false));
            PreflightReport readyReport = ctx.Runner.Preflight(av, av.Modes[0]);
            runner.True("填入课程链接后预检放行", !readyReport.Blocked);

            string xueRoot = Temp.NewDirectory("xue-2611");
            string xue2611 = Path.Combine(xueRoot, @"xuexitong_shuake26.11.29\exe)\task");
            Directory.CreateDirectory(xue2611);
            File.WriteAllText(Path.Combine(xue2611, "main.exe"), "stub", new UTF8Encoding(false));
            ToolDefinition xueDef = ToolCatalog.CreateDefault(PathResolver.ForRoot(xueRoot)).Find("xuexitong");
            runner.Equal("默认识别 xuexitong_shuake26.11.29 目录", @"xuexitong_shuake26.11.29\exe)", xueDef.Directory);
        }

        private static void UnipusCredentialPreflight(Runner runner)
        {
            runner.Section("UnipusAI 无账号启动防闪退预检");

            string root = Temp.NewDirectory("uni-preflight");
            string uniDir = Path.Combine(root, "UnipusAI-v3.6-windows-x86-64");
            Directory.CreateDirectory(uniDir);
            File.WriteAllText(Path.Combine(uniDir, "UnipusAI.exe"), "stub", new UTF8Encoding(false));
            string cfg = Path.Combine(uniDir, "config.json");

            LauncherContext ctx = LauncherContext.Create(PathResolver.ForRoot(root));
            ToolDefinition uni = ctx.Catalog.Find("unipus");

            // 1. Empty config -> blocked before UnipusAI.exe can flash-crash
            File.WriteAllText(cfg, "{\"username\":\"\",\"password\":\"\",\"cookie\":\"\",\"authorization\":\"\",\"refresh_token\":\"\"}", new UTF8Encoding(false));
            PreflightReport emptyReport = ctx.Runner.Preflight(uni, uni.Modes[0]);
            runner.True("未配置账号时预检阻断启动", emptyReport.Blocked);
            LaunchResult dumpBlocked = ctx.Runner.LaunchUnipusDumpText(uni);
            runner.Equal("未配置账号时增量补抓阻断启动", "Failed", dumpBlocked.Outcome.ToString());
            runner.True("增量补抓提示先配置账号密码", dumpBlocked.Message.IndexOf("账号", StringComparison.Ordinal) >= 0, dumpBlocked.Message);

            // 2. Username only (empty password) -> still blocked (matches upstream Config::validate)
            File.WriteAllText(cfg, "{\"username\":\"13800138000\",\"password\":\"\",\"cookie\":\"\",\"authorization\":\"\",\"refresh_token\":\"\"}", new UTF8Encoding(false));
            runner.True("仅填账号未填密码时仍阻断启动", ctx.Runner.Preflight(uni, uni.Modes[0]).Blocked);

            // 3. Cookie without jwt= or authorization -> blocked
            File.WriteAllText(cfg, "{\"username\":\"\",\"password\":\"\",\"cookie\":\"foo=bar; jwt=\",\"authorization\":\"\",\"refresh_token\":\"\"}", new UTF8Encoding(false));
            runner.True("Cookie 不含有效 jwt 时阻断启动", ctx.Runner.Preflight(uni, uni.Modes[0]).Blocked);

            // 4. Username + password -> allowed
            File.WriteAllText(cfg, "{\"username\":\"13800138000\",\"password\":\"secret\",\"cookie\":\"\",\"authorization\":\"\",\"refresh_token\":\"\"}", new UTF8Encoding(false));
            runner.True("填写账号和密码后预检放行", !ctx.Runner.Preflight(uni, uni.Modes[0]).Blocked);

            // 5. Refresh token alone -> allowed
            File.WriteAllText(cfg, "{\"username\":\"\",\"password\":\"\",\"cookie\":\"\",\"authorization\":\"\",\"refresh_token\":\"rt-123\"}", new UTF8Encoding(false));
            runner.True("仅有 refresh_token 时预检放行", !ctx.Runner.Preflight(uni, uni.Modes[0]).Blocked);

            // 6. Cookie with valid jwt= -> allowed
            File.WriteAllText(cfg, "{\"username\":\"\",\"password\":\"\",\"cookie\":\"a=1; jwt=tok123; b=2\",\"authorization\":\"\",\"refresh_token\":\"\"}", new UTF8Encoding(false));
            runner.True("Cookie 含有效 jwt= 时预检放行", !ctx.Runner.Preflight(uni, uni.Modes[0]).Blocked);

            // 7. UnipusAI v3.7 nested "unipusai" config object + directory detection
            string root37 = Temp.NewDirectory("uni-v37");
            string uni37Dir = Path.Combine(root37, "UnipusAI-v3.7-windows-amd64");
            Directory.CreateDirectory(uni37Dir);
            File.WriteAllText(Path.Combine(uni37Dir, "UnipusAI.exe"), "stub", new UTF8Encoding(false));
            string cfg37 = Path.Combine(uni37Dir, "config.json");
            File.WriteAllText(cfg37,
                "{\n" +
                "  \"site\": \"unipusai\",\n" +
                "  \"api_key\": \"k-old\",\n" +
                "  \"base_url\": \"https://api.deepseek.com\",\n" +
                "  \"model\": \"deepseek-flash\",\n" +
                "  \"unipusai\": {\n" +
                "    \"username\": \"\",\n" +
                "    \"password\": \"\",\n" +
                "    \"cookie\": \"\",\n" +
                "    \"authorization\": \"\",\n" +
                "    \"refresh_token\": \"\",\n" +
                "    \"learning_strategy\": \"learn_all_compusory_course\"\n" +
                "  }\n" +
                "}\n",
                new UTF8Encoding(false));

            LauncherContext ctx37 = LauncherContext.Create(PathResolver.ForRoot(root37));
            ToolDefinition uni37 = ctx37.Catalog.Find("unipus");
            runner.Equal("默认识别 UnipusAI-v3.7-windows-amd64 目录", "UnipusAI-v3.7-windows-amd64", uni37.Directory);
            runner.True("v3.7 嵌套配置未填账号时阻断启动", ctx37.Runner.Preflight(uni37, uni37.Modes[0]).Blocked);

            UnipusSettings loaded37 = UnipusSettings.Load(cfg37);
            loaded37.LearningStrategy = "learn_all_course";
            loaded37.SaveAll(ctx37.Backups, "13900139000", SecretChange.Replace, "pass-37", SecretChange.Keep, "");
            UnipusSettings reloaded37 = UnipusSettings.Load(cfg37);
            runner.Equal("v3.7 保存后正确回读嵌套账号", "13900139000", reloaded37.Username);
            runner.True("v3.7 保存后识别已配置密码", reloaded37.PasswordConfigured);
            runner.True("v3.7 保存后保留顶层 API Key", reloaded37.ApiKeyConfigured);
            runner.Equal("v3.7 保存后更新嵌套学习策略", "learn_all_course", reloaded37.LearningStrategy);
            runner.True("v3.7 保存账号密码后预检放行", !ctx37.Runner.Preflight(uni37, uni37.Modes[0]).Blocked);
            JsonValue parsed37 = JsonDocument.Parse(File.ReadAllText(cfg37, Encoding.UTF8)).Root;
            runner.True("v3.7 账号写入 nested unipusai 而非顶层", parsed37.Get("username") == null && parsed37.Get("unipusai").Get("username").Text == "13900139000");
        }
    }
}
