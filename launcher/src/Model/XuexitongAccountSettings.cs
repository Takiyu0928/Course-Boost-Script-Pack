using System;
using System.IO;
using System.Text;
using TimeSaver.Config;
using TimeSaver.Core;

namespace TimeSaver.Model
{
    public sealed class XuexitongAccountSettings
    {
        public string Username;
        public bool PasswordConfigured;
        private string _path;

        public static XuexitongAccountSettings Load(string path)
        {
            JsonValue root = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8)).Root;
            if (root == null || root.Kind != JsonKind.Object) throw new InvalidDataException("账号配置必须是 JSON 对象。");
            JsonValue user = root.Get("phone_number");
            JsonValue password = root.Get("password");
            if (user != null && user.Kind != JsonKind.String) throw new InvalidDataException("phone_number 必须是字符串。");
            if (password != null && password.Kind != JsonKind.String) throw new InvalidDataException("password 必须是字符串。");
            return new XuexitongAccountSettings
            {
                _path = path,
                Username = user == null ? string.Empty : user.Text,
                PasswordConfigured = password != null && !string.IsNullOrEmpty(password.Text)
            };
        }

        /// <summary>
        /// Repairs broken empty arrays ("cour": [] / "file_name": []) that crash upstream start.exe
        /// with IndexError on startup or break subprocess launch. Only writes when repair is needed.
        /// </summary>
        public static bool EnsureRunnableConfig(string configPath, string toolDirectory)
        {
            if (string.IsNullOrEmpty(configPath) || !File.Exists(configPath)) return false;
            try
            {
                JsonDocument document = JsonDocument.Parse(File.ReadAllText(configPath, Encoding.UTF8));
                JsonValue root = document.Root;
                if (root == null || root.Kind != JsonKind.Object) return false;
                if (!NormalizeRequiredArrays(root, toolDirectory)) return false;

                string temp = configPath + ".timesaver-tmp";
                File.WriteAllText(temp, document.Render(), new UTF8Encoding(false));
                if (File.Exists(configPath)) File.Replace(temp, configPath, null, true);
                else File.Move(temp, configPath);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public string Save(BackupService backups, string username, SecretChange change, string password)
        {
            username = (username ?? string.Empty).Trim();
            if (username.Length == 0) throw new ArgumentException("请填写学习通账号。");
            XuexitongAccountSettings latest = Load(_path);
            bool switching = latest.Username != username;
            if ((switching || change == SecretChange.Replace) && (change != SecretChange.Replace || string.IsNullOrEmpty(password)))
                throw new ArgumentException("更换账号时请同时填写新密码。");
            JsonDocument document = JsonDocument.Parse(File.ReadAllText(_path, Encoding.UTF8));
            JsonValue root = document.Root;
            string backup = string.Empty;
            if (backups != null)
            {
                BackupEntry entry = backups.Create("xuexitong", _path);
                if (entry != null) backup = entry.FilePath;
            }
            root.Set("phone_number", JsonValue.NewString(username));
            if (change == SecretChange.Replace) root.Set("password", JsonValue.NewString(password));
            else if (change == SecretChange.Clear) root.Set("password", JsonValue.NewString(string.Empty));
            if (switching)
            {
                // Course selections belong to the previous account; upstream start.py indexes cour[0],
                // so it must be [""] rather than []. Keep file_name (launch command) and API intact.
                root.Set("cour", JsonDocument.Parse("[\"\"]").Root);
            }
            NormalizeRequiredArrays(root, InferToolDirectory(_path));

            string temp = _path + ".timesaver-tmp";
            File.WriteAllText(temp, document.Render(), new UTF8Encoding(false));
            try
            {
                File.Replace(temp, _path, null, true);
            }
            catch
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                throw;
            }
            return backup;
        }

        private static bool NormalizeRequiredArrays(JsonValue root, string toolDirectory)
        {
            bool changed = false;

            JsonValue cour = root.Get("cour");
            if (cour == null || cour.Kind != JsonKind.Array || cour.Items.Count == 0)
            {
                root.Set("cour", JsonDocument.Parse("[\"\"]").Root);
                changed = true;
            }

            JsonValue fileName = root.Get("file_name");
            if (fileName == null || fileName.Kind != JsonKind.Array || fileName.Items.Count == 0)
            {
                string target = DefaultMainCommand(toolDirectory);
                JsonValue arr = JsonValue.NewArray();
                arr.Items.Add(JsonValue.NewString(target));
                root.Set("file_name", arr);
                changed = true;
            }

            return changed;
        }

        private static string DefaultMainCommand(string toolDirectory)
        {
            if (!string.IsNullOrEmpty(toolDirectory) && File.Exists(Path.Combine(toolDirectory, "main.exe")))
                return "main.exe";
            return "task/main.exe";
        }

        private static string InferToolDirectory(string configPath)
        {
            try
            {
                string toolDir = Path.GetDirectoryName(configPath); // ...\task\tool
                string taskDir = string.IsNullOrEmpty(toolDir) ? null : Path.GetDirectoryName(toolDir); // ...\task
                return string.IsNullOrEmpty(taskDir) ? null : Path.GetDirectoryName(taskDir); // ...\exe)
            }
            catch
            {
                return null;
            }
        }
    }
}
