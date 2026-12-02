using System;
using System.Collections.Generic;
using System.IO;
using TimeSaver.Config;

namespace TimeSaver.Model
{
    public sealed class AccountProfile
    {
        public string Id = string.Empty;
        public string ToolId = string.Empty;
        public string Label = string.Empty;
        public string Username = string.Empty;
        public string Password = string.Empty;

        public string DisplayText
        {
            get
            {
                string masked = MaskUser(Username);
                if (string.IsNullOrEmpty(Label)) return string.IsNullOrEmpty(masked) ? "(未命名)" : masked;
                if (string.Equals(Label, Username, StringComparison.OrdinalIgnoreCase)) return masked;
                if (string.IsNullOrEmpty(masked)) return Label;
                return Label + " (" + masked + ")";
            }
        }

        public override string ToString()
        {
            return DisplayText;
        }

        private static string MaskUser(string user)
        {
            if (string.IsNullOrEmpty(user)) return string.Empty;
            if (user.Length >= 9)
                return user.Substring(0, 3) + "****" + user.Substring(user.Length - 4);
            if (user.Length >= 3) return user.Substring(0, 1) + "****" + user.Substring(user.Length - 1);
            return "****";
        }
    }

    /// <summary>
    /// Local multi-account preset store saved in launcher\account-profiles.json (gitignored).
    /// Credentials never touch state.json or logs.
    /// </summary>
    public sealed class AccountProfileStore
    {
        private readonly string _path;
        private List<AccountProfile> _profiles = new List<AccountProfile>();
        private bool _unreadable;

        public AccountProfileStore(string path)
        {
            _path = path;
        }

        public string FilePath { get { return _path; } }

        public static AccountProfileStore Load(string path)
        {
            AccountProfileStore store = new AccountProfileStore(path);
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return store;
            try
            {
                JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
                JsonValue root = doc.Root;
                JsonValue list = root == null ? null : root.Get("profiles");
                if (list == null || list.Kind != JsonKind.Array)
                    throw new InvalidDataException("账号预设文件格式不正确。");

                for (int i = 0; i < list.Items.Count; i++)
                {
                    JsonValue item = list.Items[i];
                    if (item == null || item.Kind != JsonKind.Object) continue;
                    string toolId = ReadString(item, "toolId");
                    string username = ReadString(item, "username");
                    if (string.IsNullOrEmpty(toolId) || string.IsNullOrEmpty(username)) continue;

                    AccountProfile profile = new AccountProfile();
                    profile.Id = ReadString(item, "id");
                    if (string.IsNullOrEmpty(profile.Id)) profile.Id = Guid.NewGuid().ToString("N").Substring(0, 12);
                    profile.ToolId = toolId;
                    profile.Label = ReadString(item, "label");
                    if (string.IsNullOrEmpty(profile.Label)) profile.Label = username;
                    profile.Username = username;
                    profile.Password = ReadString(item, "password");
                    store._profiles.Add(profile);
                }
            }
            catch
            {
                store._profiles.Clear();
                store._unreadable = true;
            }
            return store;
        }

        public List<AccountProfile> List(string toolId)
        {
            List<AccountProfile> result = new List<AccountProfile>();
            if (string.IsNullOrEmpty(toolId)) return result;
            for (int i = 0; i < _profiles.Count; i++)
                if (string.Equals(_profiles[i].ToolId, toolId, StringComparison.OrdinalIgnoreCase))
                    result.Add(_profiles[i]);
            return result;
        }

        public AccountProfile FindById(string toolId, string id)
        {
            if (string.IsNullOrEmpty(toolId) || string.IsNullOrEmpty(id)) return null;
            for (int i = 0; i < _profiles.Count; i++)
            {
                if (string.Equals(_profiles[i].ToolId, toolId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(_profiles[i].Id, id, StringComparison.OrdinalIgnoreCase))
                    return _profiles[i];
            }
            return null;
        }

        public AccountProfile Upsert(string toolId, string label, string username, string password)
        {
            toolId = (toolId ?? string.Empty).Trim();
            username = (username ?? string.Empty).Trim();
            label = (label ?? string.Empty).Trim();
            password = password ?? string.Empty;

            if (toolId.Length == 0) throw new ArgumentException("缺少工具标识。");
            if (username.Length == 0) throw new ArgumentException("账号不能为空。");
            if (label.Length == 0) label = username;

            List<AccountProfile> pending = new List<AccountProfile>(_profiles);
            int index = pending.FindIndex(p => string.Equals(p.ToolId, toolId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(p.Username, username, StringComparison.Ordinal) &&
                string.Equals(p.Label, label, StringComparison.OrdinalIgnoreCase));
            AccountProfile existing = index < 0 ? null : pending[index];
            AccountProfile updated = new AccountProfile
            {
                Id = existing == null ? Guid.NewGuid().ToString("N") : existing.Id,
                ToolId = toolId,
                Label = label,
                Username = username,
                Password = password.Length == 0 && existing != null ? existing.Password : password
            };
            if (index < 0) pending.Add(updated);
            else pending[index] = updated;
            Save(pending);
            return updated;
        }

        public bool Delete(string toolId, string id)
        {
            for (int i = 0; i < _profiles.Count; i++)
            {
                if (string.Equals(_profiles[i].ToolId, toolId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(_profiles[i].Id, id, StringComparison.OrdinalIgnoreCase))
                {
                    List<AccountProfile> pending = new List<AccountProfile>(_profiles);
                    pending.RemoveAt(i);
                    Save(pending);
                    return true;
                }
            }
            return false;
        }

        private void Save(List<AccountProfile> profiles)
        {
            if (_unreadable) throw new InvalidDataException("无法读取现有账号预设，请检查 account-profiles.json。");
            JsonValue root = JsonValue.NewObject();
            JsonValue array = JsonValue.NewArray();
            foreach (AccountProfile p in profiles)
            {
                JsonValue node = JsonValue.NewObject();
                node.Set("id", JsonValue.NewString(p.Id));
                node.Set("toolId", JsonValue.NewString(p.ToolId));
                node.Set("label", JsonValue.NewString(p.Label));
                node.Set("username", JsonValue.NewString(p.Username));
                node.Set("password", JsonValue.NewString(p.Password ?? string.Empty));
                array.Items.Add(node);
            }
            root.Set("profiles", array);

            string directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory)) Directory.CreateDirectory(directory);
            JsonDocument doc = new JsonDocument { Root = root, TrailingNewLine = true };
            TextFile.WriteUtf8Atomic(_path, doc.Render());
            _profiles = profiles;
        }

        private static string ReadString(JsonValue node, string key)
        {
            JsonValue value = node.Get(key);
            return value != null && value.Kind == JsonKind.String ? value.Text : string.Empty;
        }
    }
}
