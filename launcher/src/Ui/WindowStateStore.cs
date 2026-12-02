using System;
using System.IO;
using TimeSaver.Config;

namespace TimeSaver.Ui
{
    /// <summary>
    /// Window geometry and launcher preferences, stored in launcher\state.json.
    /// Kept separate from tool configs so a corrupt state file can never stop the app:
    /// every failure falls back to safe defaults.
    /// </summary>
    public sealed class WindowStateStore
    {
        public double Left = double.NaN;
        public double Top = double.NaN;
        public double Width = 1100;
        public double Height = 720;
        public bool Maximized;
        /// <summary>true = closing the window hides it to the tray instead of exiting.</summary>
        public bool CloseToTray = true;
        public bool AskedClosePreference;
        /// <summary>"dark" or "light".</summary>
        public string ThemeMode = "dark";
        /// <summary>true = force stop terminates the child process tree as well.</summary>
        public bool KillProcessTree = true;

        public bool IsDarkTheme
        {
            get { return !string.Equals(ThemeMode, "light", StringComparison.OrdinalIgnoreCase); }
            set { ThemeMode = value ? "dark" : "light"; }
        }

        public static WindowStateStore Load(string path)
        {
            WindowStateStore state = new WindowStateStore();
            try
            {
                if (!File.Exists(path)) return state;
                JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
                JsonValue root = document.Root;
                if (root == null) return state;

                double number;
                JsonValue value = root.Get("left");
                if (value != null && value.TryGetDouble(out number)) state.Left = number;
                value = root.Get("top");
                if (value != null && value.TryGetDouble(out number)) state.Top = number;
                value = root.Get("width");
                if (value != null && value.TryGetDouble(out number) && number >= 640) state.Width = number;
                value = root.Get("height");
                if (value != null && value.TryGetDouble(out number) && number >= 480) state.Height = number;

                bool flag;
                value = root.Get("maximized");
                if (value != null && value.TryGetBool(out flag)) state.Maximized = flag;
                value = root.Get("closeToTray");
                if (value != null && value.TryGetBool(out flag)) state.CloseToTray = flag;
                value = root.Get("askedClosePreference");
                if (value != null && value.TryGetBool(out flag)) state.AskedClosePreference = flag;
                value = root.Get("killProcessTree");
                if (value != null && value.TryGetBool(out flag)) state.KillProcessTree = flag;

                value = root.Get("themeMode");
                if (value != null && value.Kind == JsonKind.String)
                {
                    if (string.Equals(value.Text, "light", StringComparison.OrdinalIgnoreCase)) state.ThemeMode = "light";
                    else if (string.Equals(value.Text, "dark", StringComparison.OrdinalIgnoreCase)) state.ThemeMode = "dark";
                }
                return state;
            }
            catch
            {
                return new WindowStateStore();
            }
        }

        public void Save(string path)
        {
            try
            {
                JsonValue root = JsonValue.NewObject();
                root.Set("left", NumberOrNull(Left));
                root.Set("top", NumberOrNull(Top));
                root.Set("width", NumberOrNull(Width));
                root.Set("height", NumberOrNull(Height));
                root.Set("maximized", JsonValue.NewBool(Maximized));
                root.Set("closeToTray", JsonValue.NewBool(CloseToTray));
                root.Set("askedClosePreference", JsonValue.NewBool(AskedClosePreference));
                root.Set("themeMode", JsonValue.NewString(IsDarkTheme ? "dark" : "light"));
                root.Set("killProcessTree", JsonValue.NewBool(KillProcessTree));

                string directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory)) Directory.CreateDirectory(directory);
                JsonDocument doc = new JsonDocument { Root = root, TrailingNewLine = true };
                TextFile.WriteUtf8Atomic(path, doc.Render());
            }
            catch
            {
                // preferences are a convenience; never fail the app over them
            }
        }

        private static JsonValue NumberOrNull(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return JsonValue.NewNull();
            return JsonValue.NewNumber(value);
        }
    }
}
