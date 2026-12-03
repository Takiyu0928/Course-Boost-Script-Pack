using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TimeSaver.App;
using TimeSaver.Core;
using TimeSaver.Model;

namespace TimeSaver.Ui
{
    /// <summary>
    /// Modern 2-column master-detail launcher UI:
    /// Left rail: tool list with status dots + global Toolbox & Settings + instant Dark/Light toggle.
    /// Right workspace: sticky top action bar + single-scroll tool cards + sticky save bar + toast.
    /// </summary>
    public sealed class MainWindow : Window
    {
        private const string RepositoryUrl = "https://github.com/Takiyu0928/Course-Boost-Script-Pack";

        private readonly LauncherContext _context;
        private readonly WindowStateStore _state;
        private readonly string _statePath;

        private string _activeView = "tool"; // "tool" | "toolbox" | "settings"
        private ToolDefinition _current;
        private readonly Dictionary<string, ToolMode> _selectedModes =
            new Dictionary<string, ToolMode>(StringComparer.OrdinalIgnoreCase);

        private string _backupSelectedToolId = "autovisor";
        private string _runtimeOperation;
        private bool _portProbeBusy;
        private PortState _cachedPortState = PortState.Closed;
        private List<ProbeItem> _cachedEnvItems;
        private bool _envLoading;

        // UI references rebuilt on theme change
        private ListBox _toolList;
        private Border _headerHost;
        private ScrollViewer _bodyScroll;
        private Border _saveBar;
        private Border _toastBorder;
        private TextBlock _toastText;
        private Button _toolboxNavBtn;
        private Button _settingsNavBtn;
        private Button _themeToggleBtn;

        // Active tool header live controls
        private Border _statusPillBorder;
        private TextBlock _statusPillText;
        private Button _primaryActionBtn;
        private TextBlock _domoocServiceLine;
        private Button _domoocStopServiceBtn;

        // Current tool save delegate (invoked by sticky save bar or "保存并启动")
        private Func<bool> _saveCurrentAction;

        private readonly Dictionary<string, Border> _sidebarDots =
            new Dictionary<string, Border>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, TextBlock> _sidebarSubs =
            new Dictionary<string, TextBlock>(StringComparer.OrdinalIgnoreCase);

        private DispatcherTimer _timer;
        private DispatcherTimer _toastTimer;
        private System.Windows.Forms.NotifyIcon _tray;
        private bool _exiting;
        private bool _closed;
        private bool _suppressSelection;

        /* ---- Unsaved in-memory form drafts (never written to state.json or logs) ---- */
        private sealed class FormDraft
        {
            public readonly Dictionary<string, string> Values = new Dictionary<string, string>(StringComparer.Ordinal);
            public string Secret = string.Empty;
            public string AccountSecret = string.Empty;
            public bool ClearSecret;
            public bool ClearAccountSecret;
            public bool Dirty;
        }

        private readonly Dictionary<string, FormDraft> _drafts =
            new Dictionary<string, FormDraft>(StringComparer.OrdinalIgnoreCase);

        /* Test seams: non-null replaces modal dialogs in off-screen tests */
        internal Func<string, string, bool> ConfirmHook { get; set; }
        internal Action<string, string> AlertHook { get; set; }
        internal static bool SuppressTrayForTests { get; set; }

        public MainWindow(LauncherContext context, WindowStateStore state, string statePath)
        {
            _context = context;
            _state = state;
            _statePath = statePath;

            Theme.Apply(_state.IsDarkTheme);

            Title = "Time Saver";
            ImageSource appIcon = Theme.LoadAppIcon();
            if (appIcon != null) Icon = appIcon;

            FontFamily = Theme.UiFont;
            FontSize = Theme.FontBody;
            MinWidth = 860;
            MinHeight = 560;
            Width = double.IsNaN(_state.Width) ? 1100 : _state.Width;
            Height = double.IsNaN(_state.Height) ? 720 : _state.Height;
            if (!double.IsNaN(_state.Left)) Left = _state.Left;
            if (!double.IsNaN(_state.Top)) Top = _state.Top;
            if (_state.Maximized) WindowState = WindowState.Maximized;

            // Default modes: prefer "browser-service" for domooc
            foreach (ToolDefinition tool in _context.Catalog.Tools)
            {
                ToolMode preferred = tool.Modes.Count > 0 ? tool.Modes[0] : null;
                if (string.Equals(tool.Id, "domooc", StringComparison.OrdinalIgnoreCase))
                {
                    for (int i = 0; i < tool.Modes.Count; i++)
                        if (string.Equals(tool.Modes[i].Id, "browser-service", StringComparison.OrdinalIgnoreCase))
                            preferred = tool.Modes[i];
                }
                if (preferred != null) _selectedModes[tool.Id] = preferred;
            }

            if (_context.Catalog.Tools.Count > 0)
                _current = _context.Catalog.Tools[0];

            RebuildShell();
            BuildTray();

            _timer = new DispatcherTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(1800);
            _timer.Tick += delegate { RefreshRuntimeStatus(); };
            _timer.Start();

            _toastTimer = new DispatcherTimer();
            _toastTimer.Interval = TimeSpan.FromMilliseconds(2600);
            _toastTimer.Tick += delegate
            {
                _toastTimer.Stop();
                if (_toastBorder != null) _toastBorder.Visibility = Visibility.Collapsed;
            };

            Closing += OnClosing;
            Closed += OnClosed;
        }

        internal bool IsDarkTheme { get { return _state.IsDarkTheme; } }
        internal string ActiveView { get { return _activeView; } }
        internal ToolDefinition CurrentTool { get { return _current; } }

        internal void SetTheme(bool dark)
        {
            if (_state.IsDarkTheme == dark) return;
            _state.IsDarkTheme = dark;
            _state.Save(_statePath);
            Theme.Apply(dark);
            RebuildShell();
            ShowToast(dark ? "已切换到深色主题" : "已切换到浅色主题");
        }

        internal void SwitchToView(string viewName)
        {
            _activeView = viewName;
            if (_activeView != "tool" && _toolList != null)
            {
                _suppressSelection = true;
                try { _toolList.SelectedIndex = -1; }
                finally { _suppressSelection = false; }
            }
            UpdateNavButtons();
            RenderActiveView();
        }

        internal void SelectToolById(string toolId)
        {
            if (_toolList == null) return;
            for (int i = 0; i < _toolList.Items.Count; i++)
            {
                ListBoxItem item = _toolList.Items[i] as ListBoxItem;
                ToolDefinition tool = item == null ? null : item.Tag as ToolDefinition;
                if (tool != null && string.Equals(tool.Id, toolId, StringComparison.OrdinalIgnoreCase))
                {
                    _activeView = "tool";
                    _toolList.SelectedIndex = i;
                    return;
                }
            }
        }

        private ToolMode CurrentMode
        {
            get
            {
                if (_current == null) return null;
                ToolMode mode;
                if (_selectedModes.TryGetValue(_current.Id, out mode) && mode != null) return mode;
                return _current.Modes.Count > 0 ? _current.Modes[0] : null;
            }
            set
            {
                if (_current != null && value != null)
                    _selectedModes[_current.Id] = value;
            }
        }

        /* ---------------- Shell Layout ---------------- */

        private void RebuildShell()
        {
            Background = Theme.Background;
            Foreground = Theme.Ink;

            Grid root = new Grid();
            root.Background = Theme.Background;
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(222) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Border sidebar = BuildSidebar();
            Grid.SetColumn(sidebar, 0);
            root.Children.Add(sidebar);

            Grid rightOverlay = new Grid();
            rightOverlay.Background = Theme.Background;

            DockPanel workspace = new DockPanel();
            workspace.LastChildFill = true;

            _headerHost = new Border();
            _headerHost.Background = Theme.Background;
            _headerHost.BorderBrush = Theme.Line;
            _headerHost.BorderThickness = new Thickness(0, 0, 0, 1);
            _headerHost.Padding = new Thickness(22, 14, 22, 14);
            DockPanel.SetDock(_headerHost, Dock.Top);
            workspace.Children.Add(_headerHost);

            _saveBar = BuildSaveBar();
            DockPanel.SetDock(_saveBar, Dock.Bottom);
            workspace.Children.Add(_saveBar);

            _bodyScroll = new ScrollViewer();
            _bodyScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _bodyScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _bodyScroll.Background = Theme.Background;
            _bodyScroll.Padding = new Thickness(22, 16, 22, 24);
            workspace.Children.Add(_bodyScroll);

            rightOverlay.Children.Add(workspace);

            _toastBorder = new Border();
            _toastBorder.Background = Theme.ToastBg;
            _toastBorder.CornerRadius = new CornerRadius(8);
            _toastBorder.Padding = new Thickness(14, 8, 14, 8);
            _toastBorder.HorizontalAlignment = HorizontalAlignment.Right;
            _toastBorder.VerticalAlignment = VerticalAlignment.Bottom;
            _toastBorder.Margin = new Thickness(20, 0, 20, 18);
            _toastBorder.MaxWidth = 480;
            _toastBorder.Visibility = Visibility.Collapsed;
            _toastBorder.IsHitTestVisible = false;
            _toastText = Theme.Label(string.Empty, Theme.FontSmall, Theme.ToastInk);
            _toastText.FontWeight = FontWeights.Medium;
            _toastText.TextWrapping = TextWrapping.Wrap;
            _toastBorder.Child = _toastText;
            rightOverlay.Children.Add(_toastBorder);

            Grid.SetColumn(rightOverlay, 1);
            root.Children.Add(rightOverlay);

            Content = root;

            if (_activeView == "tool" && _current != null)
            {
                _suppressSelection = true;
                try
                {
                    for (int i = 0; i < _toolList.Items.Count; i++)
                    {
                        ListBoxItem item = _toolList.Items[i] as ListBoxItem;
                        ToolDefinition t = item == null ? null : item.Tag as ToolDefinition;
                        if (t != null && string.Equals(t.Id, _current.Id, StringComparison.OrdinalIgnoreCase))
                        {
                            _toolList.SelectedIndex = i;
                            break;
                        }
                    }
                }
                finally { _suppressSelection = false; }
            }

            UpdateNavButtons();
            RenderActiveView();
        }

        private Border BuildSidebar()
        {
            _sidebarDots.Clear();
            _sidebarSubs.Clear();

            Border sidebar = new Border();
            sidebar.Background = Theme.SidebarBg;
            sidebar.BorderBrush = Theme.Line;
            sidebar.BorderThickness = new Thickness(0, 0, 1, 0);
            sidebar.Padding = new Thickness(12, 14, 12, 12);

            DockPanel layout = new DockPanel();
            layout.LastChildFill = true;

            // Brand header with original TimeSaver icon
            Border brandWrap = new Border();
            brandWrap.BorderBrush = Theme.Line;
            brandWrap.BorderThickness = new Thickness(0, 0, 0, 1);
            brandWrap.Padding = new Thickness(4, 0, 4, 12);
            brandWrap.Margin = new Thickness(0, 0, 0, 12);

            StackPanel brandRow = new StackPanel { Orientation = Orientation.Horizontal };
            ImageSource iconSource = Theme.LoadAppIcon();
            if (iconSource != null)
            {
                Image img = new Image();
                img.Source = iconSource;
                img.Width = 28;
                img.Height = 28;
                img.VerticalAlignment = VerticalAlignment.Center;
                img.Margin = new Thickness(0, 0, 10, 0);
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                brandRow.Children.Add(img);
            }
            StackPanel brandText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            TextBlock brandTitle = Theme.Label("Time Saver", 15, Theme.Ink);
            brandTitle.FontWeight = FontWeights.Bold;
            brandText.Children.Add(brandTitle);
            brandText.Children.Add(Theme.MicroText("网课工具启动器"));
            brandRow.Children.Add(brandText);
            brandWrap.Child = brandRow;
            DockPanel.SetDock(brandWrap, Dock.Top);
            layout.Children.Add(brandWrap);

            // Bottom global navigation
            Border footer = new Border();
            footer.BorderBrush = Theme.Line;
            footer.BorderThickness = new Thickness(0, 1, 0, 0);
            footer.Padding = new Thickness(0, 10, 0, 0);
            footer.Margin = new Thickness(0, 8, 0, 0);

            StackPanel navStack = new StackPanel();
            _toolboxNavBtn = Theme.SidebarNavButton("工具箱 · 备份与诊断", _activeView == "toolbox");
            _toolboxNavBtn.Name = "NavToolboxButton";
            _toolboxNavBtn.Margin = new Thickness(0, 0, 0, 3);
            _toolboxNavBtn.Click += delegate { SwitchToView("toolbox"); };
            navStack.Children.Add(_toolboxNavBtn);

            _settingsNavBtn = Theme.SidebarNavButton("启动器设置", _activeView == "settings");
            _settingsNavBtn.Name = "NavSettingsButton";
            _settingsNavBtn.Margin = new Thickness(0, 0, 0, 3);
            _settingsNavBtn.Click += delegate { SwitchToView("settings"); };
            navStack.Children.Add(_settingsNavBtn);

            _themeToggleBtn = Theme.SidebarNavButton(_state.IsDarkTheme ? "切换浅色主题" : "切换深色主题", false);
            _themeToggleBtn.Name = "ThemeToggleButton";
            _themeToggleBtn.Click += delegate { SetTheme(!_state.IsDarkTheme); };
            navStack.Children.Add(_themeToggleBtn);

            footer.Child = navStack;
            DockPanel.SetDock(footer, Dock.Bottom);
            layout.Children.Add(footer);

            // Tool list section
            DockPanel listWrap = new DockPanel();
            listWrap.LastChildFill = true;
            TextBlock groupLabel = Theme.MicroText("网课工具");
            groupLabel.FontWeight = FontWeights.SemiBold;
            groupLabel.Margin = new Thickness(8, 0, 0, 6);
            DockPanel.SetDock(groupLabel, Dock.Top);
            listWrap.Children.Add(groupLabel);

            _toolList = new ListBox();
            _toolList.Name = "ToolList";
            _toolList.Background = Brushes.Transparent;
            _toolList.BorderThickness = new Thickness(0);
            _toolList.ItemContainerStyle = Theme.SidebarListItemStyle();
            _toolList.SelectionChanged += delegate { OnToolSelected(); };
            foreach (ToolDefinition tool in _context.Catalog.Tools)
                _toolList.Items.Add(BuildToolListItem(tool));
            listWrap.Children.Add(_toolList);

            layout.Children.Add(listWrap);
            sidebar.Child = layout;
            return sidebar;
        }

        private ListBoxItem BuildToolListItem(ToolDefinition tool)
        {
            ListBoxItem item = new ListBoxItem();
            item.Tag = tool;

            Grid row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel textCol = new StackPanel();
            TextBlock name = Theme.Label(ShortToolName(tool), Theme.FontBody, Theme.Ink);
            name.FontWeight = FontWeights.SemiBold;
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            textCol.Children.Add(name);

            TextBlock sub = Theme.MicroText(ToolSubtitle(tool));
            sub.Margin = new Thickness(0, 2, 0, 0);
            sub.TextWrapping = TextWrapping.NoWrap;
            sub.TextTrimming = TextTrimming.CharacterEllipsis;
            textCol.Children.Add(sub);
            _sidebarSubs[tool.Id] = sub;

            Grid.SetColumn(textCol, 0);
            row.Children.Add(textCol);

            Border dot = Theme.StatusDot(ToolDotTone(tool));
            dot.Margin = new Thickness(8, 0, 0, 0);
            _sidebarDots[tool.Id] = dot;
            Grid.SetColumn(dot, 1);
            row.Children.Add(dot);

            item.Content = row;
            return item;
        }

        private Border BuildSaveBar()
        {
            Border bar = new Border();
            bar.Name = "StickySaveBar";
            bar.Background = Theme.SidebarBg;
            bar.BorderBrush = Theme.Line;
            bar.BorderThickness = new Thickness(0, 1, 0, 0);
            bar.Padding = new Thickness(22, 10, 22, 10);
            bar.Visibility = Visibility.Collapsed;

            DockPanel row = new DockPanel();
            row.LastChildFill = true;

            StackPanel buttons = new StackPanel { Orientation = Orientation.Horizontal };
            Button discard = Theme.Button("放弃", ButtonVariant.Secondary, true);
            discard.Margin = new Thickness(0, 0, 8, 0);
            discard.Click += delegate { DiscardCurrentDraft(); };

            Button save = Theme.Button("保存配置", ButtonVariant.Secondary, true);
            save.Margin = new Thickness(0, 0, 8, 0);
            save.Click += delegate { SaveCurrentForm(false); };

            Button saveLaunch = Theme.Button("保存并启动", ButtonVariant.Primary, true);
            saveLaunch.Click += delegate { SaveCurrentForm(true); };

            buttons.Children.Add(discard);
            buttons.Children.Add(save);
            buttons.Children.Add(saveLaunch);
            DockPanel.SetDock(buttons, Dock.Right);
            row.Children.Add(buttons);

            TextBlock label = Theme.Label("● 有未保存的更改", Theme.FontSmall, Theme.WarnInk);
            label.FontWeight = FontWeights.SemiBold;
            label.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(label);

            bar.Child = row;
            return bar;
        }

        private void UpdateNavButtons()
        {
            if (_toolboxNavBtn != null)
            {
                _toolboxNavBtn.Template = Theme.SidebarNavButton("工具箱 · 备份与诊断", _activeView == "toolbox").Template;
                _toolboxNavBtn.FontWeight = _activeView == "toolbox" ? FontWeights.SemiBold : FontWeights.Normal;
            }
            if (_settingsNavBtn != null)
            {
                _settingsNavBtn.Template = Theme.SidebarNavButton("启动器设置", _activeView == "settings").Template;
                _settingsNavBtn.FontWeight = _activeView == "settings" ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }

        private void OnToolSelected()
        {
            if (_suppressSelection) return;
            ListBoxItem item = _toolList.SelectedItem as ListBoxItem;
            if (item == null) return;
            ToolDefinition tool = item.Tag as ToolDefinition;
            if (tool == null) return;
            _current = tool;
            _activeView = "tool";
            UpdateNavButtons();
            RenderActiveView();
        }

        private void RenderActiveView()
        {
            _saveCurrentAction = null;
            _statusPillBorder = null;
            _statusPillText = null;
            _primaryActionBtn = null;
            _domoocServiceLine = null;
            _domoocStopServiceBtn = null;

            if (_activeView == "toolbox")
            {
                RenderToolboxView();
            }
            else if (_activeView == "settings")
            {
                RenderSettingsView();
            }
            else if (_current != null)
            {
                RenderToolView();
            }

            UpdateSaveBarVisibility();
            RefreshSidebarStatus();
            RefreshRuntimeStatus();
        }

        /* ---------------- Tool Workspace View ---------------- */

        private void RenderToolView()
        {
            ToolDefinition tool = _current;
            _headerHost.Child = BuildToolHeader(tool);

            StackPanel body = new StackPanel();
            body.MaxWidth = 860;
            body.HorizontalAlignment = HorizontalAlignment.Stretch;

            // Only show an issue banner when something is actually actionable
            UIElement banner = BuildActionableBanner(tool);
            if (banner != null)
            {
                Border wrap = new Border { Margin = new Thickness(0, 0, 0, 12), Child = banner };
                body.Children.Add(wrap);
            }

            if (string.Equals(tool.Id, "autovisor", StringComparison.OrdinalIgnoreCase))
                BuildAutovisorWorkspace(body, tool);
            else if (string.Equals(tool.Id, "unipus", StringComparison.OrdinalIgnoreCase))
                BuildUnipusWorkspace(body, tool);
            else if (string.Equals(tool.Id, "domooc", StringComparison.OrdinalIgnoreCase))
                BuildDomoocWorkspace(body, tool);
            else if (string.Equals(tool.Id, "xuexitong", StringComparison.OrdinalIgnoreCase))
                BuildXuexitongWorkspace(body, tool);
            else
                BuildGenericToolWorkspace(body, tool);

            _bodyScroll.Content = body;
            _bodyScroll.ScrollToTop();
        }

        private UIElement BuildToolHeader(ToolDefinition tool)
        {
            DockPanel header = new DockPanel();
            header.LastChildFill = true;

            StackPanel actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            bool isRunning = _context.Supervisor.IsRunning(tool.Id);
            bool isBusy = _runtimeOperation != null;
            string primaryText = _runtimeOperation ?? (isRunning ? "■ 停止" : "▶ 启动");
            ButtonVariant primaryVariant = isRunning ? ButtonVariant.Danger : ButtonVariant.Primary;

            _primaryActionBtn = Theme.Button(primaryText, primaryVariant, false);
            _primaryActionBtn.Name = "PrimaryActionButton";
            _primaryActionBtn.MinWidth = 88;
            _primaryActionBtn.IsEnabled = !isBusy;
            _primaryActionBtn.Margin = new Thickness(0, 0, 8, 0);
            _primaryActionBtn.Click += delegate
            {
                if (_context.Supervisor.IsRunning(tool.Id)) OnStopCurrentTool();
                else OnLaunchCurrentTool();
            };
            actions.Children.Add(_primaryActionBtn);

            Button openDir = Theme.Button("目录", ButtonVariant.Secondary, false);
            openDir.Margin = new Thickness(0, 0, 6, 0);
            openDir.Click += delegate { OpenPath(_context.ToolDirectory(tool)); };
            actions.Children.Add(openDir);

            Button moreBtn = Theme.Button("更多 ▾", ButtonVariant.Ghost, false);
            moreBtn.Name = "MoreActionsButton";
            moreBtn.Click += delegate { OpenToolMoreMenu(moreBtn, tool); };
            actions.Children.Add(moreBtn);

            DockPanel.SetDock(actions, Dock.Right);
            header.Children.Add(actions);

            StackPanel left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            StackPanel titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            TextBlock title = Theme.Title(tool.Name);
            title.Margin = new Thickness(0, 0, 10, 0);
            titleRow.Children.Add(title);

            _statusPillBorder = Theme.StatusPill("未运行", StatusTone.Neutral);
            _statusPillText = _statusPillBorder.Child as TextBlock;
            titleRow.Children.Add(_statusPillBorder);
            left.Children.Add(titleRow);

            TextBlock pathText = Theme.MicroText(_context.ToolDirectory(tool));
            pathText.FontFamily = Theme.MonoFont;
            pathText.Margin = new Thickness(0, 3, 12, 0);
            pathText.TextTrimming = TextTrimming.CharacterEllipsis;
            pathText.TextWrapping = TextWrapping.NoWrap;
            left.Children.Add(pathText);

            header.Children.Add(left);
            return header;
        }

        private void OpenToolMoreMenu(Button anchor, ToolDefinition tool)
        {
            ContextMenu menu = Theme.StyledContextMenu();

            if (tool.ConfigKind != ToolConfigKind.None)
            {
                MenuItem openCfg = new MenuItem { Header = "用记事本打开原配置文件" };
                openCfg.Click += delegate { OnOpenConfig(tool); };
                menu.Items.Add(openCfg);
            }

            MenuItem probe = new MenuItem { Header = "探测 / 更改启动路径…" };
            probe.Click += delegate { OnProbeToolPath(tool); };
            menu.Items.Add(probe);

            if (tool.ConfigKind != ToolConfigKind.None)
            {
                MenuItem backups = new MenuItem { Header = "管理该工具的配置备份" };
                backups.Click += delegate
                {
                    _backupSelectedToolId = tool.Id;
                    SwitchToView("toolbox");
                };
                menu.Items.Add(backups);
            }

            menu.PlacementTarget = anchor;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private UIElement BuildActionableBanner(ToolDefinition tool)
        {
            string dir = _context.ToolDirectory(tool);
            if (!Directory.Exists(dir))
            {
                return Theme.ActionBanner(
                    "找不到工具目录，可能已被移动或改名。",
                    StatusTone.Danger,
                    "探测启动路径",
                    delegate { OnProbeToolPath(tool); });
            }

            List<string> missing = FindMissingRequiredFiles(tool);
            if (missing.Count > 0)
            {
                return Theme.ActionBanner(
                    "缺少必需文件：" + string.Join("、", missing.ToArray()),
                    StatusTone.Danger,
                    "探测启动路径",
                    delegate { OnProbeToolPath(tool); });
            }

            if (string.Equals(tool.Id, "domooc", StringComparison.OrdinalIgnoreCase))
            {
                if (_context.Runner.HasDomoocLockFiles(tool))
                {
                    return Theme.ActionBanner(
                        "检测到 Firefox Profile 锁文件。关闭 Firefox 后可清理残留锁。",
                        StatusTone.Warning,
                        "清理锁文件",
                        delegate { RunToolOperation(tool, "清理中…", () => _context.Runner.CleanDomoocLocks(tool)); });
                }
            }

            return null;
        }

        /* ---------------- Multi-Account Profile Bar ---------------- */

        private UIElement BuildAccountProfileBar(
            string toolId,
            Func<string> getUsername,
            SecretFieldControl password,
            Func<string> getStoredPasswordFallback,
            Action<string, string> applyProfile)
        {
            StackPanel bar = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            List<AccountProfile> profiles = _context.Profiles.List(toolId);
            ComboBox picker = Theme.Combo(null, null, false);
            picker.Name = "ProfilePicker_" + toolId;
            picker.MinWidth = 156;
            picker.MaxWidth = 220;
            picker.FontSize = Theme.FontSmall;
            picker.MinHeight = 28;

            ComboBoxItem placeholder = new ComboBoxItem { Content = profiles.Count > 0 ? "切换账号预设 (" + profiles.Count + ")" : "暂无账号预设", Tag = null };
            picker.Items.Add(placeholder);
            for (int i = 0; i < profiles.Count; i++)
            {
                ComboBoxItem ci = new ComboBoxItem { Content = profiles[i].DisplayText, Tag = profiles[i] };
                picker.Items.Add(ci);
            }
            picker.SelectedIndex = 0;

            Button deleteBtn = Theme.Button("删除", ButtonVariant.Ghost, true);
            deleteBtn.Visibility = Visibility.Collapsed;
            deleteBtn.Margin = new Thickness(4, 0, 0, 0);

            picker.SelectionChanged += delegate
            {
                ComboBoxItem selected = picker.SelectedItem as ComboBoxItem;
                AccountProfile profile = selected == null ? null : selected.Tag as AccountProfile;
                deleteBtn.Visibility = profile != null ? Visibility.Visible : Visibility.Collapsed;
                if (profile != null)
                {
                    applyProfile(profile.Username, profile.Password);
                    ShowToast("已载入账号预设，保存后生效");
                }
            };

            deleteBtn.Click += delegate
            {
                ComboBoxItem selected = picker.SelectedItem as ComboBoxItem;
                AccountProfile profile = selected == null ? null : selected.Tag as AccountProfile;
                if (profile == null) return;
                try
                {
                    if (!_context.Profiles.Delete(toolId, profile.Id)) return;
                    _context.Log.Info("删除账号预设：" + toolId);
                    RenderActiveView();
                    ShowToast("已删除账号预设");
                }
                catch (Exception error) { Alert("删除预设失败：" + error.Message, "账号预设"); }
            };

            Button savePresetBtn = Theme.Button("+ 存为预设", ButtonVariant.Secondary, true);
            savePresetBtn.Margin = new Thickness(6, 0, 0, 0);
            savePresetBtn.Click += delegate
            {
                string user = (getUsername() ?? string.Empty).Trim();
                if (user.Length == 0)
                {
                    Alert("请先填写账号，再保存为预设。", "存为账号预设");
                    return;
                }
                string pwd = password.SecretText;
                if (pwd.Length == 0 && !password.ClearRequested)
                    pwd = getStoredPasswordFallback() ?? string.Empty;
                if (pwd.Length == 0)
                {
                    Alert("请先输入密码，再保存为账号预设。", "存为账号预设");
                    return;
                }
                try
                {
                    _context.Profiles.Upsert(toolId, null, user, pwd);
                    _context.Log.Info("保存账号预设：" + toolId);
                    RenderActiveView();
                    ShowToast("已保存账号预设");
                }
                catch (Exception error)
                {
                    Alert("保存预设失败：" + error.Message, "账号预设");
                }
            };

            bar.Children.Add(picker);
            bar.Children.Add(savePresetBtn);
            bar.Children.Add(deleteBtn);
            return bar;
        }

        /* ---------------- Autovisor Workspace ---------------- */

        private void BuildAutovisorWorkspace(StackPanel body, ToolDefinition tool)
        {
            string configPath = _context.ConfigPath(tool);
            AutovisorSettings settings;
            try
            {
                settings = AutovisorSettings.Load(configPath);
            }
            catch (Exception error)
            {
                body.Children.Add(Theme.ActionBanner("无法读取 config.ini：" + error.Message, StatusTone.Danger, "打开目录", delegate { OpenPath(_context.ToolDirectory(tool)); }));
                return;
            }

            FormDraft draft = GetDraft(tool.Id);

            TextBox username = Theme.TextField(string.Empty, false);
            username.Name = "AutovisorUsername";
            BindText(username, draft, "username", settings.Username);

            SecretFieldControl password = new SecretFieldControl("AutovisorPassword", settings.PasswordConfigured, "已保存（留空保留）", "留空将由浏览器手动登录");
            BindSecret(password, draft, false);

            TextBox urls = Theme.TextField(string.Empty, true);
            urls.Name = "AutovisorUrls";
            BindText(urls, draft, "urls", string.Join(Environment.NewLine, settings.CourseUrls.ToArray()));

            ComboBox driver = Theme.Combo(new string[] { "Edge", "Chrome" }, null, true);
            driver.Name = "AutovisorDriver";
            BindCombo(driver, draft, "driver", settings.Driver);

            TextBox speed = Theme.TextField(string.Empty, false);
            BindText(speed, draft, "speed", settings.LimitSpeed.ToString("0.0##", System.Globalization.CultureInfo.InvariantCulture));
            TextBox maxTime = Theme.TextField(string.Empty, false);
            BindText(maxTime, draft, "maxTime", settings.LimitMaxTime.ToString());

            TextBlock speedHint = Theme.Label("倍速超过 1.8 可能被平台限速或自动回落。", Theme.FontMicro, Theme.WarnInk);
            speedHint.Margin = new Thickness(0, 0, 0, 6);
            Action updateSpeedHint = delegate
            {
                double val;
                speedHint.Visibility = NumberInput.TryParseFinite(speed.Text, out val) && val > 1.8
                    ? Visibility.Visible : Visibility.Collapsed;
            };
            speed.TextChanged += delegate { updateSpeedHint(); };
            updateSpeedHint();

            CheckBox autoCaptcha = Theme.ToggleSwitch("自动过登录验证", false);
            BindCheck(autoCaptcha, draft, "autoCaptcha", settings.EnableAutoCaptcha);
            CheckBox soundOff = Theme.ToggleSwitch("静音播放", false);
            BindCheck(soundOff, draft, "soundOff", settings.SoundOff);
            CheckBox hideWindow = Theme.ToggleSwitch("自动隐藏浏览器窗口", false);
            BindCheck(hideWindow, draft, "hideWindow", settings.EnableHideWindow);

            TextBox exePath = Theme.TextField(string.Empty, false);
            BindText(exePath, draft, "exePath", settings.ExePath);
            CheckBox donate = Theme.ToggleSwitch("显示赞赏码", false);
            BindCheck(donate, draft, "donate", settings.ShowDonateCode);

            // Card 1: Course URLs FIRST (only mandatory step for Autovisor; account is optional)
            StackPanel cardUrls = new StackPanel();
            StackPanel urlTools = new StackPanel { Orientation = Orientation.Horizontal };
            Button openZhsBtn = Theme.Button("打开智慧树 ↗", ButtonVariant.Secondary, true);
            openZhsBtn.Name = "AutovisorOpenZhsButton";
            openZhsBtn.Margin = new Thickness(0, 0, 6, 0);
            openZhsBtn.ToolTip = "在浏览器打开智慧树官网，进入课程视频播放页后复制地址栏链接";
            openZhsBtn.Click += delegate { OpenUrl("https://www.zhihuishu.com/", "打开智慧树"); };

            Button pasteUrlBtn = Theme.Button("从剪贴板粘贴", ButtonVariant.Primary, true);
            pasteUrlBtn.Name = "AutovisorPasteUrlButton";
            pasteUrlBtn.ToolTip = "自动提取剪贴板中的课程链接并填入下方";
            pasteUrlBtn.Click += delegate
            {
                string clip = string.Empty;
                try { if (Clipboard.ContainsText()) clip = Clipboard.GetText(); }
                catch { clip = string.Empty; }
                List<string> extracted = AutovisorSettings.ExtractCourseUrls(clip);
                if (extracted.Count == 0)
                {
                    ShowToast("剪贴板未检测到 https:// 链接，请先在智慧树打开课程视频播放页并复制地址栏");
                    return;
                }
                List<string> existing = ParseLines(urls.Text);
                HashSet<string> seen = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
                int added = 0;
                for (int i = 0; i < extracted.Count; i++)
                {
                    if (seen.Add(extracted[i]))
                    {
                        existing.Add(extracted[i]);
                        added++;
                    }
                }
                if (added > 0)
                {
                    urls.Text = string.Join(Environment.NewLine, existing.ToArray());
                    ShowToast("已填入 " + added + " 条课程链接，点击「▶ 启动」或「保存并启动」即可开刷");
                }
                else
                {
                    ShowToast("剪贴板中的课程链接已在列表中");
                }
            };
            urlTools.Children.Add(openZhsBtn);
            urlTools.Children.Add(pasteUrlBtn);
            cardUrls.Children.Add(CardHeader("课程链接（必填 · 填入 1 条即可开刷）", urlTools));

            TextBlock urlLabel = Theme.MicroText(FormatUrlLabel(urls.Text));
            urlLabel.Margin = new Thickness(0, 0, 0, 4);
            cardUrls.Children.Add(urlLabel);
            cardUrls.Children.Add(urls);

            TextBlock urlGuide = Theme.MicroText(string.Empty);
            urlGuide.Name = "AutovisorUrlGuide";
            urlGuide.Margin = new Thickness(0, 6, 0, 0);
            Action updateUrlGuide = delegate
            {
                urlLabel.Text = FormatUrlLabel(urls.Text);
                List<string> currentLines = ParseLines(urls.Text);
                int validCount = 0;
                bool hasHomepage = false;
                for (int i = 0; i < currentLines.Count; i++)
                {
                    if (AutovisorSettings.IsValidCourseUrl(currentLines[i])) validCount++;
                    if (AutovisorSettings.IsZhihuishuHomepageOnly(currentLines[i])) hasHomepage = true;
                }
                if (validCount == 0)
                {
                    urlGuide.Text = "2 步开箱即用：① 点「打开智慧树」进入课程视频播放页并复制地址栏 → ② 点「从剪贴板粘贴」后点右上角「▶ 启动」（账号可留空扫码登录）。";
                    urlGuide.Foreground = Theme.Muted;
                }
                else if (hasHomepage)
                {
                    urlGuide.Text = "检测到智慧树首页链接，请点进具体课程的视频播放页后再复制地址栏链接。";
                    urlGuide.Foreground = Theme.WarnInk;
                }
                else
                {
                    urlGuide.Text = "✓ 已识别 " + validCount + " 条课程链接，直接点击右上角「▶ 启动」即可开始刷课。";
                    urlGuide.Foreground = Theme.OkInk;
                }
            };
            urls.TextChanged += delegate { updateUrlGuide(); };
            updateUrlGuide();
            cardUrls.Children.Add(urlGuide);

            Border cardUrlsBorder = Theme.Card(cardUrls);
            cardUrlsBorder.Margin = new Thickness(0, 0, 0, 12);
            body.Children.Add(cardUrlsBorder);

            // Card 2: Account (Optional - blank lets browser QR login)
            StackPanel card1 = new StackPanel();
            card1.Children.Add(CardHeader("智慧树账号（可选 · 留空则启动后扫码登录）", BuildAccountProfileBar(
                tool.Id,
                delegate { return username.Text; },
                password,
                delegate { return ReadIniPasswordIfSameUser(configPath, username.Text.Trim()); },
                delegate(string u, string p)
                {
                    username.Text = u;
                    password.SecretText = p;
                    password.SetClearRequested(false);
                    draft.Values["username"] = u;
                    draft.Secret = p;
                    draft.ClearSecret = false;
                    MarkDirty(draft);
                })));

            card1.Children.Add(TwoColGrid(
                Theme.Field("账号（可留空）", username),
                Theme.Field("密码（可留空）", password.Container)));

            Border card1Border = Theme.Card(card1);
            card1Border.Margin = new Thickness(0, 0, 0, 12);
            body.Children.Add(card1Border);

            // Card 2: Playback & Browser
            StackPanel card2 = new StackPanel();
            card2.Children.Add(CardHeader("播放与浏览器设置", null));
            card2.Children.Add(ThreeColGrid(
                Theme.Field("浏览器驱动", driver),
                Theme.Field("播放倍速（建议 ≤ 1.8）", speed),
                Theme.Field("单门限时（分钟）", maxTime)));
            card2.Children.Add(speedHint);

            WrapPanel switches = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            switches.Children.Add(autoCaptcha);
            switches.Children.Add(soundOff);
            switches.Children.Add(hideWindow);
            card2.Children.Add(switches);

            Border card2Border = Theme.Card(card2);
            card2Border.Margin = new Thickness(0, 0, 0, 10);
            body.Children.Add(card2Border);

            // Advanced Expander
            StackPanel advBody = new StackPanel();
            DockPanel exeRow = new DockPanel { LastChildFill = true };
            Button browseExe = Theme.Button("浏览…", ButtonVariant.Secondary, true);
            browseExe.Margin = new Thickness(8, 0, 0, 0);
            browseExe.Click += delegate
            {
                Microsoft.Win32.OpenFileDialog picker = new Microsoft.Win32.OpenFileDialog();
                picker.Title = "选择浏览器可执行文件";
                picker.Filter = "可执行文件 (*.exe)|*.exe|所有文件 (*.*)|*.*";
                if (picker.ShowDialog(this) == true) exePath.Text = picker.FileName;
            };
            DockPanel.SetDock(browseExe, Dock.Right);
            exeRow.Children.Add(browseExe);
            exeRow.Children.Add(exePath);
            advBody.Children.Add(Theme.Field("自定义浏览器路径（留空自动查找）", exeRow));
            advBody.Children.Add(donate);
            body.Children.Add(Theme.AdvancedExpander("高级选项（自定义浏览器路径 / 赞赏码）", advBody));

            _saveCurrentAction = delegate
            {
                int parsedMax;
                if (!NumberInput.TryParseInt32(maxTime.Text, out parsedMax) || parsedMax < 0 || parsedMax > 100000)
                {
                    Alert("单门限时必须是非负整数。", "输入有误");
                    return false;
                }
                double parsedSpeed;
                if (!NumberInput.TryParseFinite(speed.Text, out parsedSpeed) || parsedSpeed <= 0)
                {
                    Alert("播放倍速必须是大于 0 的有效数字。", "输入有误");
                    return false;
                }

                SecretChange change = password.ClearRequested ? SecretChange.Clear
                    : (!string.IsNullOrEmpty(password.SecretText) ? SecretChange.Replace : SecretChange.Keep);

                if (!CanSaveToolConfig(tool)) return false;

                try
                {
                    AutovisorSettings latest = AutovisorSettings.Load(configPath);
                    string name = username.Text.Trim();
                    bool clearingToManual = name.Length == 0 && (change == SecretChange.Clear || !latest.PasswordConfigured);
                    if (!clearingToManual &&
                        !string.Equals(latest.Username, name, StringComparison.Ordinal) &&
                        (name.Length == 0 || change != SecretChange.Replace))
                    {
                        Alert("更换账号时请同时填写新账号和密码；若要改回扫码登录，请同时清除密码。", "账号配置");
                        return false;
                    }
                    latest.Username = name;
                    latest.Driver = string.IsNullOrEmpty(driver.Text) ? "Edge" : driver.Text.Trim();
                    latest.ExePath = exePath.Text.Trim();
                    latest.EnableAutoCaptcha = autoCaptcha.IsChecked == true;
                    latest.EnableHideWindow = hideWindow.IsChecked == true;
                    latest.ShowDonateCode = donate.IsChecked == true;
                    latest.SoundOff = soundOff.IsChecked == true;
                    latest.LimitMaxTime = parsedMax;
                    latest.LimitSpeed = parsedSpeed;
                    latest.CourseUrls = ParseLines(urls.Text);
                    string backup = latest.Save(configPath, _context.Backups, change, password.SecretText);
                    PruneBackupsAfterSave(tool);
                    _drafts.Remove(tool.Id);
                    _context.Log.Info("保存 autovisor 配置，备份 " + backup);
                    ShowToast("已保存 Autovisor 配置（已自动备份）");
                    RenderActiveView();
                    return true;
                }
                catch (Exception error)
                {
                    _context.Log.Error("保存 autovisor 配置失败: " + error.GetType().Name);
                    Alert("保存失败：" + error.Message, "保存失败");
                    return false;
                }
            };
        }

        /* ---------------- UnipusAI Workspace (Unified Save!) ---------------- */

        private void BuildUnipusWorkspace(StackPanel body, ToolDefinition tool)
        {
            string configPath = _context.ConfigPath(tool);
            UnipusSettings settings;
            try
            {
                settings = UnipusSettings.Load(configPath);
            }
            catch (Exception error)
            {
                body.Children.Add(Theme.ActionBanner("无法读取 config.json：" + error.Message, StatusTone.Danger, "打开目录", delegate { OpenPath(_context.ToolDirectory(tool)); }));
                return;
            }

            FormDraft draft = GetDraft(tool.Id);

            TextBox username = Theme.TextField(string.Empty, false);
            username.Name = "UnipusUsername";
            BindText(username, draft, "accountUsername", settings.Username);

            SecretFieldControl accountPassword = new SecretFieldControl("UnipusPassword", settings.PasswordConfigured, "已保存（留空保留）", "输入 U 校园密码");
            BindSecret(accountPassword, draft, true);

            TextBox baseUrl = Theme.TextField(string.Empty, false);
            baseUrl.Name = "UnipusBaseUrl";
            BindText(baseUrl, draft, "baseUrl", settings.BaseUrl);

            TextBox model = Theme.TextField(string.Empty, false);
            model.Name = "UnipusModel";
            BindText(model, draft, "model", settings.Model);

            SecretFieldControl apiKey = new SecretFieldControl("UnipusApiKey", settings.ApiKeyConfigured, "已保存（留空保留）", "输入模型 API Key");
            BindSecret(apiKey, draft, false);
            string keyOrigin = baseUrl.Text;
            baseUrl.TextChanged += delegate
            {
                if (!UnipusSettings.SameApiOrigin(keyOrigin, baseUrl.Text))
                {
                    apiKey.SecretText = string.Empty;
                    draft.Secret = string.Empty;
                }
                keyOrigin = baseUrl.Text;
            };

            ComboBox strategy = Theme.Combo(UnipusSettings.LearningStrategies, null, true);
            strategy.Name = "UnipusStrategy";
            strategy.ToolTip = "learn_all_compusory_course=全部必修课 | learn_all_course=全部课程 | learn_compusory_course_only=仅必修 | manual=手动";
            BindCombo(strategy, draft, "strategy", settings.LearningStrategy);

            TextBox maxTokens = Theme.TextField(string.Empty, false);
            BindText(maxTokens, draft, "maxTokens", settings.MaxTokens.ToString());
            TextBox temperature = Theme.TextField(string.Empty, false);
            BindText(temperature, draft, "temperature", settings.Temperature.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
            TextBox interval = Theme.TextField(string.Empty, false);
            BindText(interval, draft, "interval", settings.IntervalMs.ToString());
            CheckBox whisper = Theme.ToggleSwitch("启用 Whisper 语音识别", false);
            BindCheck(whisper, draft, "whisper", settings.WhisperEnabled);
            TextBox whisperModel = Theme.TextField(string.Empty, false);
            BindText(whisperModel, draft, "whisperModel", settings.WhisperModel);
            TextBox whisperLanguage = Theme.TextField(string.Empty, false);
            BindText(whisperLanguage, draft, "whisperLanguage", settings.WhisperLanguage);

            // Card 1: U-Campus Account
            StackPanel card1 = new StackPanel();
            card1.Children.Add(CardHeader("U 校园账号", BuildAccountProfileBar(
                tool.Id,
                delegate { return username.Text; },
                accountPassword,
                delegate { return ReadJsonPasswordIfSameUser(configPath, "username", "password", username.Text.Trim()); },
                delegate(string u, string p)
                {
                    username.Text = u;
                    accountPassword.SecretText = p;
                    accountPassword.SetClearRequested(false);
                    draft.Values["accountUsername"] = u;
                    draft.AccountSecret = p;
                    draft.ClearAccountSecret = false;
                    MarkDirty(draft);
                })));
            card1.Children.Add(TwoColGrid(
                Theme.Field("账号 / 手机号", username),
                Theme.Field("密码", accountPassword.Container)));

            Border card1Border = Theme.Card(card1);
            card1Border.Margin = new Thickness(0, 0, 0, 12);
            body.Children.Add(card1Border);

            // Card 2: AI Model Settings + Quick Provider Chips
            StackPanel card2 = new StackPanel();
            StackPanel chips = new StackPanel { Orientation = Orientation.Horizontal };
            AddAiPresetChip(chips, "DeepSeek", "https://api.deepseek.com/v1", "deepseek-flash", baseUrl, model);
            AddAiPresetChip(chips, "硅基流动", "https://api.siliconflow.cn/v1", "Qwen/Qwen2.5-72B-Instruct", baseUrl, model);
            AddAiPresetChip(chips, "OpenAI", "https://api.openai.com/v1", "gpt-4o-mini", baseUrl, model);
            card2.Children.Add(CardHeader("AI 模型配置", chips));

            card2.Children.Add(TwoColGrid(
                Theme.Field("接口地址 (Base URL)", baseUrl),
                Theme.Field("模型名称 (Model)", model)));
            card2.Children.Add(TwoColGrid(
                Theme.Field("API Key", apiKey.Container),
                Theme.Field("学习策略", strategy)));

            Border card2Border = Theme.Card(card2);
            card2Border.Margin = new Thickness(0, 0, 0, 10);
            body.Children.Add(card2Border);

            // Quick utility strip for UnipusAI
            StackPanel quickRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            Button dumpBtn = Theme.Button("增量补抓缺失单元", ButtonVariant.Secondary, true);
            dumpBtn.Margin = new Thickness(0, 0, 8, 0);
            dumpBtn.ToolTip = "运行 UnipusAI.exe dump-text 增量同步题目，不清空本地库";
            dumpBtn.Click += delegate
            {
                RunToolOperation(tool, "启动补抓…", () => _context.Runner.LaunchUnipusDumpText(tool).Message);
            };
            quickRow.Children.Add(dumpBtn);

            Button guideBtn = Theme.Button("查看使用说明", ButtonVariant.Ghost, true);
            guideBtn.Click += delegate
            {
                const string guide = "U校园使用说明.md";
                string docPath = Path.Combine(_context.ToolDirectory(tool), guide);
                if (!File.Exists(docPath)) docPath = _context.Paths.Combine("docs", "unipus", guide);
                if (File.Exists(docPath)) OpenWith("notepad.exe", docPath, "使用说明");
                else ShowToast("未找到 UnipusAI 使用说明");
            };
            quickRow.Children.Add(guideBtn);
            body.Children.Add(quickRow);

            // Advanced Expander
            StackPanel advBody = new StackPanel();
            advBody.Children.Add(ThreeColGrid(
                Theme.Field("最大 Token", maxTokens),
                Theme.Field("采样温度 (0~2)", temperature),
                Theme.Field("请求间隔 (ms)", interval)));
            advBody.Children.Add(whisper);
            advBody.Children.Add(TwoColGrid(
                Theme.Field("Whisper 模型", whisperModel),
                Theme.Field("Whisper 语言", whisperLanguage)));
            body.Children.Add(Theme.AdvancedExpander("高级参数（Whisper 语音识别 / Token / 请求间隔）", advBody));

            _saveCurrentAction = delegate
            {
                int parsedMaxTokens;
                if (!NumberInput.TryParseInt32(maxTokens.Text, out parsedMaxTokens) || parsedMaxTokens < 1)
                {
                    Alert("最大 Token 必须是正整数。", "输入有误");
                    return false;
                }
                double parsedTemperature;
                if (!NumberInput.TryParseFiniteRange(temperature.Text, 0, 2, out parsedTemperature))
                {
                    Alert("采样温度必须是 0 到 2 之间的有效数字。", "输入有误");
                    return false;
                }
                int parsedInterval;
                if (!NumberInput.TryParseInt32(interval.Text, out parsedInterval) || parsedInterval < 0)
                {
                    Alert("请求间隔必须是非负整数。", "输入有误");
                    return false;
                }

                string newUser = username.Text.Trim();
                SecretChange pwdChange = accountPassword.ClearRequested ? SecretChange.Clear
                    : (!string.IsNullOrEmpty(accountPassword.SecretText) ? SecretChange.Replace : SecretChange.Keep);
                SecretChange keyChange = apiKey.ClearRequested ? SecretChange.Clear
                    : (!string.IsNullOrEmpty(apiKey.SecretText) ? SecretChange.Replace : SecretChange.Keep);

                if (!CanSaveToolConfig(tool)) return false;

                settings.BaseUrl = baseUrl.Text.Trim();
                settings.Model = model.Text.Trim();
                settings.LearningStrategy = strategy.Text.Trim();
                settings.MaxTokens = parsedMaxTokens;
                settings.Temperature = parsedTemperature;
                settings.IntervalMs = parsedInterval;
                settings.WhisperEnabled = whisper.IsChecked == true;
                settings.WhisperModel = whisperModel.Text.Trim();
                settings.WhisperLanguage = whisperLanguage.Text.Trim();

                try
                {
                    string backup = settings.SaveAll(
                        _context.Backups, newUser, pwdChange, accountPassword.SecretText, keyChange, apiKey.SecretText);
                    PruneBackupsAfterSave(tool);
                    _drafts.Remove(tool.Id);
                    _context.Log.Info("保存 unipus 配置，备份 " + backup);
                    ShowToast("已保存 UnipusAI 配置（已自动备份）");
                    RenderActiveView();
                    return true;
                }
                catch (Exception error)
                {
                    _context.Log.Error("保存 unipus 配置失败: " + error.GetType().Name);
                    Alert("保存失败：" + error.Message, "保存失败");
                    return false;
                }
            };
        }

        private void AddAiPresetChip(StackPanel container, string name, string url, string modelName, TextBox urlBox, TextBox modelBox)
        {
            bool active = string.Equals((urlBox.Text ?? string.Empty).Trim(), url, StringComparison.OrdinalIgnoreCase);
            Button chip = Theme.Button(name, active ? ButtonVariant.ChipActive : ButtonVariant.Chip, true);
            chip.Margin = new Thickness(6, 0, 0, 0);
            chip.Click += delegate
            {
                urlBox.Text = url;
                modelBox.Text = modelName;
                ShowToast("已填入 " + name + " 预设，记得填入 API Key 并保存");
            };
            container.Children.Add(chip);
        }

        /* ---------------- domooc Workspace ---------------- */

        private void BuildDomoocWorkspace(StackPanel body, ToolDefinition tool)
        {
            // Card 1: Launch Mode Cards
            StackPanel card1 = new StackPanel();
            card1.Children.Add(CardHeader("启动模式", null));

            Grid modeGrid = new Grid();
            modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            string[] orderedIds = new string[] { "browser-service", "browser", "automation" };
            string[] shortTitles = new string[] { "浏览器 + 本地题库", "纯浏览器模式", "自动化调试" };
            string[] shortDescs = new string[]
            {
                "推荐。自动拉起 8791 题库服务并启动随包 Firefox。",
                "仅启动本机化 Firefox，不启动本地题库服务。",
                "开启 Marionette (2828) 端口供 Python 脚本连接。"
            };

            ToolMode activeMode = CurrentMode;
            for (int i = 0; i < orderedIds.Length; i++)
            {
                ToolMode mode = FindMode(tool, orderedIds[i]);
                if (mode == null) continue;
                bool isSel = activeMode != null && string.Equals(activeMode.Id, mode.Id, StringComparison.OrdinalIgnoreCase);
                ToolMode captured = mode;
                Border modeCard = Theme.ModeCard(shortTitles[i], shortDescs[i], isSel, delegate
                {
                    CurrentMode = captured;
                    RenderActiveView();
                });
                Grid.SetColumn(modeCard, i * 2);
                modeGrid.Children.Add(modeCard);
            }

            card1.Children.Add(modeGrid);
            Border card1Border = Theme.Card(card1);
            card1Border.Margin = new Thickness(0, 0, 0, 12);
            body.Children.Add(card1Border);

            // Card 2: Account & Local Answer Service
            StackPanel card2 = new StackPanel();
            card2.Children.Add(CardHeader("账号登录与本地题库", null));

            DockPanel loginRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 10) };
            Button loginBtn = Theme.Button("打开 MOOC 登录页面", ButtonVariant.Secondary, true);
            loginBtn.Click += delegate
            {
                ToolMode loginMode = new ToolMode { Id = "login", Name = "网页登录", EntryPointId = "login" };
                LaunchToolAsync(tool, loginMode);
            };
            DockPanel.SetDock(loginBtn, Dock.Right);
            loginRow.Children.Add(loginBtn);
            TextBlock loginHint = Theme.MutedText("domooc 使用随包 Firefox 独立 Profile 保存网页登录态，点右侧按钮直接登录或切换账号。");
            loginHint.VerticalAlignment = VerticalAlignment.Center;
            loginHint.Margin = new Thickness(0, 0, 12, 0);
            loginRow.Children.Add(loginHint);
            card2.Children.Add(loginRow);

            Border divider = new Border { Height = 1, Background = Theme.Line, Margin = new Thickness(0, 2, 0, 10) };
            card2.Children.Add(divider);

            DockPanel svcRow = new DockPanel { LastChildFill = true };
            _domoocStopServiceBtn = Theme.Button("停止题库服务", ButtonVariant.Ghost, true);
            _domoocStopServiceBtn.Visibility = _context.Supervisor.IsRunning("domooc-answer-service") ? Visibility.Visible : Visibility.Collapsed;
            _domoocStopServiceBtn.Click += delegate
            {
                bool killTree = _state.KillProcessTree;
                RunToolOperation(tool, "停止服务…", () => _context.Runner.StopAnswerServiceIfOwned(killTree).Message);
            };
            DockPanel.SetDock(_domoocStopServiceBtn, Dock.Right);
            svcRow.Children.Add(_domoocStopServiceBtn);

            _domoocServiceLine = Theme.MutedText("本地题库服务 (127.0.0.1:8791)：检测中…");
            _domoocServiceLine.VerticalAlignment = VerticalAlignment.Center;
            svcRow.Children.Add(_domoocServiceLine);
            card2.Children.Add(svcRow);

            body.Children.Add(Theme.Card(card2));
            TriggerAsyncPortProbe();
        }

        /* ---------------- Xuexitong Workspace ---------------- */

        private void BuildXuexitongWorkspace(StackPanel body, ToolDefinition tool)
        {
            string configPath = _context.ConfigPath(tool);
            XuexitongAccountSettings settings = null;
            string loadError = null;
            try
            {
                settings = XuexitongAccountSettings.Load(configPath);
            }
            catch (Exception error)
            {
                loadError = error.Message;
            }

            // Card 1: Account
            if (settings == null)
            {
                body.Children.Add(Theme.ActionBanner("无法读取 task\\tool\\account_info.json：" + loadError, StatusTone.Danger, "探测启动路径", delegate { OnProbeToolPath(tool); }));
            }
            else
            {
                FormDraft draft = GetDraft(tool.Id);

                TextBox username = Theme.TextField(string.Empty, false);
                username.Name = "XuexitongUsername";
                BindText(username, draft, "accountUsername", settings.Username);

                SecretFieldControl password = new SecretFieldControl("XuexitongPassword", settings.PasswordConfigured, "已保存（留空保留）", "输入学习通密码");
                BindSecret(password, draft, true);

                StackPanel card1 = new StackPanel();
                card1.Children.Add(CardHeader("学习通账号", BuildAccountProfileBar(
                    tool.Id,
                    delegate { return username.Text; },
                    password,
                    delegate { return ReadJsonPasswordIfSameUser(configPath, "phone_number", "password", username.Text.Trim()); },
                    delegate(string u, string p)
                    {
                        username.Text = u;
                        password.SecretText = p;
                        password.SetClearRequested(false);
                        draft.Values["accountUsername"] = u;
                        draft.AccountSecret = p;
                        draft.ClearAccountSecret = false;
                        MarkDirty(draft);
                    })));
                card1.Children.Add(TwoColGrid(
                    Theme.Field("手机号 / 账号", username),
                    Theme.Field("密码", password.Container)));

                Border card1Border = Theme.Card(card1);
                card1Border.Margin = new Thickness(0, 0, 0, 12);
                body.Children.Add(card1Border);

                _saveCurrentAction = delegate
                {
                    string name = username.Text.Trim();
                    SecretChange change = password.ClearRequested ? SecretChange.Clear
                        : (!string.IsNullOrEmpty(password.SecretText) ? SecretChange.Replace : SecretChange.Keep);
                    if (name.Length == 0 || (name != settings.Username && (change != SecretChange.Replace || password.SecretText.Length == 0)))
                    {
                        Alert("请填写账号；更换账号时需要同时填写新密码。", "账号配置");
                        return false;
                    }
                    if (!CanSaveToolConfig(tool)) return false;
                    try
                    {
                        settings.Save(_context.Backups, name, change, password.SecretText);
                        PruneBackupsAfterSave(tool);
                        _drafts.Remove(tool.Id);
                        _context.Log.Info("保存学习通账号配置（已备份）");
                        ShowToast("已保存学习通账号（已自动备份）");
                        RenderActiveView();
                        return true;
                    }
                    catch (Exception error)
                    {
                        _context.Log.Error("保存学习通账号失败: " + error.GetType().Name);
                        Alert("保存失败：" + error.Message, "账号配置");
                        return false;
                    }
                };
            }

            // Card 2: Launch Entrypoint Switch (clean segmented toggle, NO scary red boxes!)
            StackPanel card2 = new StackPanel();
            ToolMode activeMode = CurrentMode;
            StackPanel seg = new StackPanel { Orientation = Orientation.Horizontal };
            for (int i = 0; i < tool.Modes.Count; i++)
            {
                ToolMode mode = tool.Modes[i];
                bool isSel = activeMode != null && string.Equals(activeMode.Id, mode.Id, StringComparison.OrdinalIgnoreCase);
                string btnLabel = string.Equals(mode.Id, "start", StringComparison.OrdinalIgnoreCase) ? "start.exe（默认）" : "main.exe（备选）";
                ToolMode captured = mode;
                Button segBtn = Theme.Button(btnLabel, isSel ? ButtonVariant.ChipActive : ButtonVariant.Chip, true);
                segBtn.Margin = new Thickness(i == 0 ? 0 : 6, 0, 0, 0);
                segBtn.Click += delegate
                {
                    CurrentMode = captured;
                    RenderActiveView();
                };
                seg.Children.Add(segBtn);
            }
            card2.Children.Add(CardHeader("启动入口", seg));
            card2.Children.Add(Theme.MutedText("若默认入口启动后没有出现窗口，切换到备选入口重试即可。"));
            body.Children.Add(Theme.Card(card2));
        }

        private void BuildGenericToolWorkspace(StackPanel body, ToolDefinition tool)
        {
            StackPanel card = new StackPanel();
            card.Children.Add(CardHeader("工具信息", null));
            card.Children.Add(Theme.Body(string.IsNullOrEmpty(tool.Description) ? "外部自定义工具入口（来自 launcher\\tools.json）。" : tool.Description));
            body.Children.Add(Theme.Card(card));
        }

        /* ---------------- Global Toolbox (Backups + Diagnostics + Logs) ---------------- */

        private void RenderToolboxView()
        {
            DockPanel header = new DockPanel { LastChildFill = true };
            StackPanel rightBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            Button viewLogBtn = Theme.Button("查看日志", ButtonVariant.Secondary, true);
            viewLogBtn.Margin = new Thickness(0, 0, 8, 0);
            viewLogBtn.Click += delegate { OnViewLog(); };
            Button openLogsBtn = Theme.Button("打开日志目录", ButtonVariant.Secondary, true);
            openLogsBtn.Click += delegate { OpenPath(_context.Paths.LogsDirectory); };
            rightBtns.Children.Add(viewLogBtn);
            rightBtns.Children.Add(openLogsBtn);
            DockPanel.SetDock(rightBtns, Dock.Right);
            header.Children.Add(rightBtns);

            StackPanel left = new StackPanel();
            left.Children.Add(Theme.Title("工具箱 · 备份与诊断"));
            left.Children.Add(Theme.MicroText("集中管理配置备份、运行环境与启动器日志"));
            header.Children.Add(left);
            _headerHost.Child = header;

            StackPanel body = new StackPanel { MaxWidth = 860 };

            // Card 1: Backups
            StackPanel backupCard = new StackPanel();
            List<ToolDefinition> configurable = new List<ToolDefinition>();
            foreach (ToolDefinition t in _context.Catalog.Tools)
                if (t.ConfigKind != ToolConfigKind.None) configurable.Add(t);

            ToolDefinition selectedBackupTool = _context.Catalog.Find(_backupSelectedToolId);
            if (selectedBackupTool == null || selectedBackupTool.ConfigKind == ToolConfigKind.None)
                selectedBackupTool = configurable.Count > 0 ? configurable[0] : null;
            if (selectedBackupTool != null) _backupSelectedToolId = selectedBackupTool.Id;

            StackPanel backupControls = new StackPanel { Orientation = Orientation.Horizontal };
            ComboBox toolSelector = Theme.Combo(null, null, false);
            toolSelector.MinWidth = 150;
            toolSelector.MinHeight = 28;
            int selIdx = 0;
            for (int i = 0; i < configurable.Count; i++)
            {
                toolSelector.Items.Add(new ComboBoxItem { Content = ShortToolName(configurable[i]), Tag = configurable[i] });
                if (selectedBackupTool != null && string.Equals(configurable[i].Id, selectedBackupTool.Id, StringComparison.OrdinalIgnoreCase))
                    selIdx = i;
            }
            if (configurable.Count > 0) toolSelector.SelectedIndex = selIdx;
            toolSelector.SelectionChanged += delegate
            {
                ComboBoxItem ci = toolSelector.SelectedItem as ComboBoxItem;
                ToolDefinition picked = ci == null ? null : ci.Tag as ToolDefinition;
                if (picked != null && !string.Equals(picked.Id, _backupSelectedToolId, StringComparison.OrdinalIgnoreCase))
                {
                    _backupSelectedToolId = picked.Id;
                    RenderToolboxView();
                }
            };
            backupControls.Children.Add(toolSelector);

            Button backupNow = Theme.Button("立即备份", ButtonVariant.Secondary, true);
            backupNow.Margin = new Thickness(8, 0, 0, 0);
            backupNow.IsEnabled = selectedBackupTool != null;
            backupNow.Click += delegate
            {
                if (selectedBackupTool == null) return;
                try
                {
                    BackupEntry entry = _context.Backups.Create(selectedBackupTool.Id, _context.ConfigPath(selectedBackupTool));
                    ShowToast(entry == null ? "当前工具没有可备份的配置文件" : "已备份 " + Path.GetFileName(entry.FilePath));
                    RenderToolboxView();
                }
                catch (Exception error) { Alert("备份失败：" + error.Message, "备份"); }
            };
            backupControls.Children.Add(backupNow);
            backupCard.Children.Add(CardHeader("配置自动备份（保留最近 30 份）", backupControls));

            if (selectedBackupTool != null)
            {
                IList<BackupEntry> entries = _context.Backups.List(selectedBackupTool.Id);
                if (entries.Count == 0)
                {
                    backupCard.Children.Add(Theme.MutedText("暂无备份记录，保存配置时会自动生成备份。"));
                }
                else
                {
                    int limit = Math.Min(entries.Count, 8);
                    for (int i = 0; i < limit; i++)
                    {
                        BackupEntry entry = entries[i];
                        DockPanel row = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 4, 0, 4) };
                        Button restore = Theme.Button("恢复", ButtonVariant.Ghost, true);
                        BackupEntry captured = entry;
                        restore.Click += delegate
                        {
                            if (!CanSaveToolConfig(selectedBackupTool) ||
                                !Confirm("用此备份覆盖当前配置？\n" + captured.DisplayName + "\n（覆盖前会自动备份当前文件）", "恢复备份", true))
                                return;
                            try
                            {
                                _context.Backups.Restore(selectedBackupTool.Id, captured.FilePath, _context.ConfigPath(selectedBackupTool));
                                _drafts.Remove(selectedBackupTool.Id);
                                ShowToast("已恢复备份（原文件已自动留档）");
                                RenderToolboxView();
                            }
                            catch (Exception error) { Alert("恢复失败：" + error.Message, "恢复备份"); }
                        };
                        DockPanel.SetDock(restore, Dock.Right);
                        row.Children.Add(restore);
                        TextBlock name = Theme.Body(entry.DisplayName);
                        name.VerticalAlignment = VerticalAlignment.Center;
                        row.Children.Add(name);
                        backupCard.Children.Add(row);
                    }
                    if (entries.Count > limit)
                        backupCard.Children.Add(Theme.MicroText("共 " + entries.Count + " 份，其余可在备份目录查看。"));
                }
            }

            Border backupBorder = Theme.Card(backupCard);
            backupBorder.Margin = new Thickness(0, 0, 0, 12);
            body.Children.Add(backupBorder);

            // Card 2: Environment Diagnostics (loaded async!)
            StackPanel envCard = new StackPanel();
            Button refreshEnv = Theme.Button("刷新检查", ButtonVariant.Secondary, true);
            refreshEnv.Click += delegate
            {
                _cachedEnvItems = null;
                LoadEnvironmentAsync();
            };
            envCard.Children.Add(CardHeader("运行环境检查", refreshEnv));

            if (_cachedEnvItems == null)
            {
                envCard.Children.Add(Theme.MutedText("正在后台检测系统环境与工具文件…"));
                LoadEnvironmentAsync();
            }
            else
            {
                for (int i = 0; i < _cachedEnvItems.Count; i++)
                {
                    ProbeItem item = _cachedEnvItems[i];
                    Grid row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    TextBlock n = Theme.Body(item.Name);
                    Grid.SetColumn(n, 0);
                    row.Children.Add(n);

                    TextBlock d = Theme.MutedText(item.Detail);
                    d.Margin = new Thickness(8, 0, 10, 0);
                    Grid.SetColumn(d, 1);
                    row.Children.Add(d);

                    string statusText = item.Ok ? (item.IsWarning ? "注意" : "正常") : (item.IsWarning ? "可选缺失" : "缺失");
                    Brush statusBrush = !item.Ok ? (item.IsWarning ? Theme.WarnInk : Theme.DangerInk) : (item.IsWarning ? Theme.WarnInk : Theme.OkInk);
                    TextBlock s = Theme.Label(statusText, Theme.FontMicro, statusBrush);
                    s.FontWeight = FontWeights.SemiBold;
                    Grid.SetColumn(s, 2);
                    row.Children.Add(s);

                    envCard.Children.Add(row);
                }
            }
            body.Children.Add(Theme.Card(envCard));

            _bodyScroll.Content = body;
            _bodyScroll.ScrollToTop();
        }

        private async void LoadEnvironmentAsync()
        {
            if (_envLoading) return;
            _envLoading = true;
            List<ProbeItem> items = null;
            string failure = null;
            try { items = await Task.Run(() => _context.Probe.Run(true)).ConfigureAwait(false); }
            catch (Exception error)
            {
                _context.Log.Error("运行环境检查失败：" + error.GetType().Name);
                failure = "运行环境检查失败：" + error.Message;
            }
            Dispatcher.BeginInvoke((Action)delegate
            {
                _envLoading = false;
                if (_closed) return;
                if (items != null) _cachedEnvItems = items;
                if (_activeView == "toolbox") RenderToolboxView();
                if (failure != null) ShowToast(failure);
            });
        }

        /* ---------------- Global Settings View ---------------- */

        private void RenderSettingsView()
        {
            DockPanel header = new DockPanel { LastChildFill = true };
            Button repoBtn = Theme.Button("项目仓库 ↗", ButtonVariant.Secondary, true);
            repoBtn.Click += delegate { OpenRepository(); };
            DockPanel.SetDock(repoBtn, Dock.Right);
            header.Children.Add(repoBtn);

            StackPanel left = new StackPanel();
            left.Children.Add(Theme.Title("启动器设置"));
            left.Children.Add(Theme.MicroText("外观主题、进程停止行为与工具路径管理"));
            header.Children.Add(left);
            _headerHost.Child = header;

            StackPanel body = new StackPanel { MaxWidth = 860 };

            // Card 1: Theme & Behavior
            StackPanel card1 = new StackPanel();
            StackPanel themeSeg = new StackPanel { Orientation = Orientation.Horizontal };
            Button darkBtn = Theme.Button("深色模式", _state.IsDarkTheme ? ButtonVariant.ChipActive : ButtonVariant.Chip, true);
            darkBtn.Name = "ThemeDarkButton";
            darkBtn.Margin = new Thickness(0, 0, 6, 0);
            darkBtn.Click += delegate { SetTheme(true); };
            Button lightBtn = Theme.Button("浅色模式", !_state.IsDarkTheme ? ButtonVariant.ChipActive : ButtonVariant.Chip, true);
            lightBtn.Name = "ThemeLightButton";
            lightBtn.Click += delegate { SetTheme(false); };
            themeSeg.Children.Add(darkBtn);
            themeSeg.Children.Add(lightBtn);
            card1.Children.Add(CardHeader("外观主题", themeSeg));

            CheckBox traySwitch = Theme.ToggleSwitch("关闭窗口时最小化到系统托盘（取消则直接退出）", _state.CloseToTray);
            traySwitch.Margin = new Thickness(0, 6, 0, 6);
            traySwitch.Click += delegate
            {
                _state.CloseToTray = traySwitch.IsChecked == true;
                _state.AskedClosePreference = true;
                _state.Save(_statePath);
                ShowToast(_state.CloseToTray ? "关闭窗口将隐藏到托盘" : "关闭窗口将直接退出");
            };
            card1.Children.Add(traySwitch);

            CheckBox killTreeSwitch = Theme.ToggleSwitch("停止工具时连同关联子进程一并结束（推荐）", _state.KillProcessTree);
            killTreeSwitch.Margin = new Thickness(0, 2, 0, 2);
            killTreeSwitch.Click += delegate
            {
                _state.KillProcessTree = killTreeSwitch.IsChecked == true;
                _state.Save(_statePath);
                ShowToast(_state.KillProcessTree ? "已开启进程树清理" : "已改为仅结束主进程");
            };
            card1.Children.Add(killTreeSwitch);

            Border card1Border = Theme.Card(card1);
            card1Border.Margin = new Thickness(0, 0, 0, 12);
            body.Children.Add(card1Border);

            // Card 2: Tool Path Management
            StackPanel card2 = new StackPanel();
            Button probeAllBtn = Theme.Button("一键自动探测", ButtonVariant.Secondary, true);
            probeAllBtn.Click += delegate { AutoProbeAllMissingTools(); };
            card2.Children.Add(CardHeader("工具目录管理", probeAllBtn));

            foreach (ToolDefinition tool in _context.Catalog.Tools)
            {
                ToolDefinition captured = tool;
                DockPanel row = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 5, 0, 5) };
                Button changeBtn = Theme.Button("重设路径", ButtonVariant.Ghost, true);
                changeBtn.Click += delegate { OnProbeToolPath(captured); };
                DockPanel.SetDock(changeBtn, Dock.Right);
                row.Children.Add(changeBtn);

                StackPanel info = new StackPanel();
                info.Children.Add(Theme.Body(ShortToolName(tool)));
                TextBlock p = Theme.MicroText(_context.ToolDirectory(tool));
                p.FontFamily = Theme.MonoFont;
                p.TextTrimming = TextTrimming.CharacterEllipsis;
                p.TextWrapping = TextWrapping.NoWrap;
                info.Children.Add(p);
                row.Children.Add(info);
                card2.Children.Add(row);
            }
            body.Children.Add(Theme.Card(card2));

            _bodyScroll.Content = body;
            _bodyScroll.ScrollToTop();
        }

        private void AutoProbeAllMissingTools()
        {
            if (_runtimeOperation != null)
            {
                ShowToast("正在处理工具操作，请稍后定位目录");
                return;
            }
            int updated = 0;
            foreach (ToolDefinition tool in _context.Catalog.Tools)
            {
                if (FindMissingRequiredFiles(tool).Count == 0 && Directory.Exists(_context.ToolDirectory(tool)))
                    continue;
                List<ToolPathCandidate> found = ToolPathProbe.Find(tool, _context.Paths.InstallRoot);
                if (found.Count == 1 && !IsToolRunning(tool) && !HasDirtyDraft(tool.Id))
                {
                    try
                    {
                        ToolPathProbe.Save(_context.Paths, tool, found[0], _context.Backups);
                        updated++;
                    }
                    catch { }
                }
            }
            ShowToast(updated > 0 ? "已自动定位 " + updated + " 个工具路径" : "未发现新的可自动定位目录，请点对应工具的“重设路径”手动选择");
            RenderActiveView();
        }

        /* ---------------- Launch / Stop (Async, Zero-Nag) ---------------- */

        private void OnLaunchCurrentTool()
        {
            ToolDefinition tool = _current;
            ToolMode mode = CurrentMode;
            if (tool == null || mode == null) return;

            if (HasDirtyDraft(tool.Id) && _saveCurrentAction != null)
            {
                if (!_saveCurrentAction()) return;
            }

            LaunchToolAsync(tool, mode);
        }

        private void LaunchToolAsync(ToolDefinition tool, ToolMode mode)
        {
            RunToolOperation(tool, "启动中…", delegate
            {
                PreflightReport report = _context.Runner.Preflight(tool, mode);
                foreach (PreflightItem item in report.Items)
                    if (!item.Ok && !item.Warning) return item.Name + "：" + item.Detail;
                return _context.Runner.Launch(tool, mode).Message;
            });
        }

        private void OnStopCurrentTool()
        {
            ToolDefinition tool = _current;
            if (tool == null) return;
            bool killTree = _state.KillProcessTree;
            RunToolOperation(tool, "停止中…", () => _context.Runner.StopTool(tool, true, killTree, 3000).Message);
        }

        private async void RunToolOperation(ToolDefinition tool, string progress, Func<string> operation)
        {
            if (_runtimeOperation != null)
            {
                ShowToast("正在处理工具操作，请稍候");
                return;
            }

            _runtimeOperation = progress;
            RefreshRuntimeStatus();
            string message;
            try { message = await Task.Run(operation).ConfigureAwait(false); }
            catch (Exception error)
            {
                _context.Log.Error("工具操作失败：" + tool.Id + " / " + error.GetType().Name);
                message = "工具操作失败：" + error.Message;
            }
            Dispatcher.BeginInvoke((Action)delegate
            {
                _runtimeOperation = null;
                if (_closed) return;
                if (_activeView == "tool" && _current == tool && tool.Id == "domooc") RenderActiveView();
                else RefreshRuntimeStatus();
                ShowToast(message);
            });
        }

        private bool CanSaveToolConfig(ToolDefinition tool)
        {
            if (_runtimeOperation != null)
            {
                ShowToast("正在处理工具操作，请稍后保存");
                return false;
            }
            if (!IsToolRunning(tool)) return true;
            ShowToast("请先关闭 " + ShortToolName(tool) + " 再保存配置");
            return false;
        }

        private bool IsToolRunning(ToolDefinition tool)
        {
            if (_context.Supervisor.IsRunning(tool.Id)) return true;
            foreach (ToolEntryPoint entry in tool.Entries)
            {
                string exe = Path.Combine(_context.ToolDirectory(tool), LauncherContext.NormalizeRelative(entry.ExeRelativePath));
                if (ProcessSupervisor.FindRunningByExecutable(exe).Count > 0) return true;
            }
            return false;
        }

        private void PruneBackupsAfterSave(ToolDefinition tool)
        {
            try { _context.Backups.Prune(tool.Id, 30); }
            catch (Exception error) { _context.Log.Error("清理旧备份失败：" + tool.Id + " / " + error.GetType().Name); }
        }

        /* ---------------- Path Probe & Log Dialogs ---------------- */

        private void OnProbeToolPath(ToolDefinition tool)
        {
            if (tool == null) return;
            Window dialog = new Window
            {
                Owner = this,
                Title = "探测启动路径 · " + ShortToolName(tool),
                Width = 680,
                Height = 440,
                MinWidth = 560,
                MinHeight = 360,
                Background = Theme.Background,
                Foreground = Theme.Ink,
                FontFamily = Theme.UiFont,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            ImageSource iconSource = Theme.LoadAppIcon();
            if (iconSource != null) dialog.Icon = iconSource;

            StackPanel panel = new StackPanel { Margin = new Thickness(18) };
            panel.Children.Add(Theme.SectionTitle("当前目录"));
            TextBlock curPath = Theme.MicroText(_context.ToolDirectory(tool));
            curPath.FontFamily = Theme.MonoFont;
            curPath.Margin = new Thickness(0, 4, 0, 10);
            panel.Children.Add(curPath);

            ListBox list = new ListBox
            {
                Height = 170,
                Background = Theme.InputBg,
                Foreground = Theme.Ink,
                BorderBrush = Theme.Line,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, 8)
            };
            panel.Children.Add(list);

            TextBlock status = Theme.MutedText(string.Empty);
            panel.Children.Add(status);

            StackPanel actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            Button scan = Theme.Button("重新扫描", ButtonVariant.Secondary, true);
            scan.Margin = new Thickness(0, 0, 8, 0);
            Button browse = Theme.Button("选择文件夹…", ButtonVariant.Secondary, true);
            browse.Margin = new Thickness(0, 0, 8, 0);
            Button apply = Theme.Button("使用所选路径", ButtonVariant.Primary, true);
            apply.IsEnabled = false;

            Action<string> search = delegate(string root)
            {
                list.Items.Clear();
                foreach (ToolPathCandidate candidate in ToolPathProbe.Find(tool, root)) list.Items.Add(candidate);
                status.Text = list.Items.Count == 0
                    ? "未在当前目录找到完整工具，请点“选择文件夹…”手动指定。"
                    : "找到 " + list.Items.Count + " 个可用目录，选择后点击应用。";
                apply.IsEnabled = false;
                if (list.Items.Count > 0) list.SelectedIndex = 0;
            };

            list.SelectionChanged += delegate { apply.IsEnabled = list.SelectedItem is ToolPathCandidate; };
            scan.Click += delegate { search(_context.Paths.InstallRoot); };
            browse.Click += delegate
            {
                using (System.Windows.Forms.FolderBrowserDialog picker = new System.Windows.Forms.FolderBrowserDialog())
                {
                    picker.Description = "选择脚本文件夹或包含脚本的上级文件夹";
                    picker.SelectedPath = _context.Paths.InstallRoot;
                    if (picker.ShowDialog() == System.Windows.Forms.DialogResult.OK) search(picker.SelectedPath);
                }
            };
            apply.Click += delegate
            {
                ToolPathCandidate candidate = list.SelectedItem as ToolPathCandidate;
                if (candidate == null) return;
                if (_runtimeOperation != null || IsToolRunning(tool) || HasDirtyDraft(tool.Id))
                {
                    status.Text = "请先结束工具操作，并保存或放弃草稿。";
                    return;
                }
                try
                {
                    ToolPathProbe.Save(_context.Paths, tool, candidate, _context.Backups);
                    _drafts.Remove(tool.Id);
                    _context.Log.Info("更新工具启动路径：" + tool.Id);
                    dialog.Close();
                    ShowToast("已更新 " + ShortToolName(tool) + " 路径");
                    RenderActiveView();
                }
                catch (Exception error) { status.Text = "保存路径失败：" + error.Message; }
            };

            actions.Children.Add(scan);
            actions.Children.Add(browse);
            actions.Children.Add(apply);
            panel.Children.Add(actions);

            dialog.Content = panel;
            search(_context.Paths.InstallRoot);
            dialog.ShowDialog();
        }

        private void OnViewLog()
        {
            Window window = new Window
            {
                Title = "启动器日志",
                Width = 860,
                Height = 520,
                Background = Theme.Background,
                Foreground = Theme.Ink,
                FontFamily = Theme.UiFont,
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            ImageSource iconSource = Theme.LoadAppIcon();
            if (iconSource != null) window.Icon = iconSource;

            DockPanel panel = new DockPanel { LastChildFill = true };
            StackPanel row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12) };
            Button open = Theme.Button("打开日志目录", ButtonVariant.Secondary, true);
            open.Margin = new Thickness(0, 0, 8, 0);
            open.Click += delegate { OpenPath(_context.Paths.LogsDirectory); };
            TextBox text = new TextBox
            {
                IsReadOnly = true,
                FontFamily = Theme.MonoFont,
                FontSize = Theme.FontSmall,
                Background = Theme.InputBg,
                Foreground = Theme.Ink,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(12),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Text = _context.Log.Tail(500)
            };
            Button refresh = Theme.Button("刷新", ButtonVariant.Secondary, true);
            refresh.Click += delegate { text.Text = _context.Log.Tail(500); };
            row.Children.Add(open);
            row.Children.Add(refresh);
            DockPanel.SetDock(row, Dock.Bottom);
            panel.Children.Add(row);
            panel.Children.Add(text);
            window.Content = panel;
            window.ShowDialog();
        }

        /* ---------------- Runtime Status & Async Port Probe ---------------- */

        private void RefreshRuntimeStatus()
        {
            RefreshSidebarStatus();

            if (_activeView != "tool" || _current == null) return;

            bool running = _context.Supervisor.IsRunning(_current.Id);
            OwnedProcess owned = _context.Supervisor.GetOwned(_current.Id);

            if (_statusPillBorder != null && _statusPillText != null)
            {
                bool missing = !Directory.Exists(_context.ToolDirectory(_current)) || FindMissingRequiredFiles(_current).Count > 0;
                if (running && owned != null)
                {
                    ApplyPillStyle(_statusPillBorder, _statusPillText, "● 运行中 · " + FormatDuration(DateTime.UtcNow - owned.StartedAtUtc), StatusTone.Success);
                }
                else if (missing)
                {
                    ApplyPillStyle(_statusPillBorder, _statusPillText, "缺少文件", StatusTone.Danger);
                }
                else
                {
                    ApplyPillStyle(_statusPillBorder, _statusPillText, "未运行", StatusTone.Neutral);
                }
            }

            if (_primaryActionBtn != null)
            {
                string wantText = _runtimeOperation ?? (running ? "■ 停止" : "▶ 启动");
                if (!string.Equals(Convert.ToString(_primaryActionBtn.Content), wantText, StringComparison.Ordinal))
                {
                    Button templateHost = Theme.Button(wantText, running ? ButtonVariant.Danger : ButtonVariant.Primary, false);
                    _primaryActionBtn.Content = wantText;
                    _primaryActionBtn.Template = templateHost.Template;
                }
                _primaryActionBtn.IsEnabled = _runtimeOperation == null;
            }

            if (string.Equals(_current.Id, "domooc", StringComparison.OrdinalIgnoreCase))
            {
                UpdateDomoocServiceStatus();
                TriggerAsyncPortProbe();
            }
        }

        private async void TriggerAsyncPortProbe()
        {
            if (_portProbeBusy) return;
            _portProbeBusy = true;
            PortState? state = null;
            try { state = await Task.Run(() => _context.Runner.AnswerServiceState()).ConfigureAwait(false); }
            catch (Exception error) { _context.Log.Error("探测题库端口失败：" + error.GetType().Name); }
            Dispatcher.BeginInvoke((Action)delegate
            {
                _portProbeBusy = false;
                if (state.HasValue) _cachedPortState = state.Value;
                if (!_closed && _domoocServiceLine != null) UpdateDomoocServiceStatus();
            });
        }

        private void UpdateDomoocServiceStatus()
        {
            if (_cachedPortState == PortState.OurService)
            {
                _domoocServiceLine.Text = "本地题库服务 (127.0.0.1:8791)：● 运行中";
                _domoocServiceLine.Foreground = Theme.OkInk;
            }
            else if (_cachedPortState == PortState.Foreign)
            {
                _domoocServiceLine.Text = "本地题库服务 (127.0.0.1:8791)：端口被占用，仅可启动浏览器";
                _domoocServiceLine.Foreground = Theme.DangerInk;
            }
            else
            {
                _domoocServiceLine.Text = "本地题库服务 (127.0.0.1:8791)：未运行";
                _domoocServiceLine.Foreground = Theme.Muted;
            }
            _domoocStopServiceBtn.Visibility = _context.Supervisor.IsRunning("domooc-answer-service")
                ? Visibility.Visible : Visibility.Collapsed;
            _domoocStopServiceBtn.IsEnabled = _runtimeOperation == null;
        }

        private void RefreshSidebarStatus()
        {
            foreach (ToolDefinition tool in _context.Catalog.Tools)
            {
                Border dot;
                if (_sidebarDots.TryGetValue(tool.Id, out dot) && dot != null)
                {
                    StatusTone tone = ToolDotTone(tool);
                    Border sample = Theme.StatusDot(tone);
                    dot.Background = sample.Background;
                    dot.Opacity = sample.Opacity;
                }
                TextBlock sub;
                if (_sidebarSubs.TryGetValue(tool.Id, out sub) && sub != null)
                {
                    sub.Text = ToolSubtitle(tool);
                }
            }
        }

        private StatusTone ToolDotTone(ToolDefinition tool)
        {
            if (_context.Supervisor.IsRunning(tool.Id)) return StatusTone.Success;
            if (HasDirtyDraft(tool.Id)) return StatusTone.Warning;
            if (!Directory.Exists(_context.ToolDirectory(tool)) || FindMissingRequiredFiles(tool).Count > 0)
                return StatusTone.Danger;
            if (string.Equals(tool.Id, "domooc", StringComparison.OrdinalIgnoreCase) && _context.Runner.HasDomoocLockFiles(tool))
                return StatusTone.Warning;
            return StatusTone.Neutral;
        }

        private string ToolSubtitle(ToolDefinition tool)
        {
            string baseSub;
            if (string.Equals(tool.Id, "autovisor", StringComparison.OrdinalIgnoreCase)) baseSub = "智慧树自动刷课";
            else if (string.Equals(tool.Id, "unipus", StringComparison.OrdinalIgnoreCase)) baseSub = "U 校园 · AI 助手";
            else if (string.Equals(tool.Id, "domooc", StringComparison.OrdinalIgnoreCase)) baseSub = "中国大学 MOOC";
            else if (string.Equals(tool.Id, "xuexitong", StringComparison.OrdinalIgnoreCase)) baseSub = "超星学习通";
            else baseSub = "自定义工具";

            if (HasDirtyDraft(tool.Id)) return baseSub + " · 未保存";
            return baseSub;
        }

        private static string ShortToolName(ToolDefinition tool)
        {
            if (string.Equals(tool.Id, "autovisor", StringComparison.OrdinalIgnoreCase)) return "Autovisor";
            if (string.Equals(tool.Id, "unipus", StringComparison.OrdinalIgnoreCase)) return "UnipusAI";
            if (string.Equals(tool.Id, "domooc", StringComparison.OrdinalIgnoreCase)) return "domooc";
            if (string.Equals(tool.Id, "xuexitong", StringComparison.OrdinalIgnoreCase)) return "学习通刷课";
            return tool.Name;
        }

        /* ---------------- Drafts & Binding ---------------- */

        private FormDraft GetDraft(string toolId)
        {
            FormDraft draft;
            if (!_drafts.TryGetValue(toolId, out draft))
            {
                draft = new FormDraft();
                _drafts[toolId] = draft;
            }
            return draft;
        }

        private bool HasDirtyDraft(string toolId)
        {
            FormDraft draft;
            return _drafts.TryGetValue(toolId, out draft) && draft.Dirty;
        }

        private void MarkDirty(FormDraft draft)
        {
            draft.Dirty = true;
            UpdateSaveBarVisibility();
            RefreshSidebarStatus();
        }

        private void UpdateSaveBarVisibility()
        {
            if (_saveBar == null) return;
            bool show = _activeView == "tool" && _current != null && HasDirtyDraft(_current.Id) && _saveCurrentAction != null;
            _saveBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        private void DiscardCurrentDraft()
        {
            if (_current == null) return;
            _drafts.Remove(_current.Id);
            ShowToast("已放弃未保存更改");
            RenderActiveView();
        }

        private void SaveCurrentForm(bool andLaunch)
        {
            if (_saveCurrentAction == null) return;
            bool ok = _saveCurrentAction();
            if (ok && andLaunch && _current != null)
            {
                ToolMode mode = CurrentMode;
                if (mode != null) LaunchToolAsync(_current, mode);
            }
        }

        private void BindText(TextBox box, FormDraft draft, string key, string baseline)
        {
            box.Text = draft.Values.ContainsKey(key) ? draft.Values[key] : (baseline ?? string.Empty);
            box.TextChanged += delegate
            {
                draft.Values[key] = box.Text;
                MarkDirty(draft);
            };
        }

        private void BindCombo(ComboBox combo, FormDraft draft, string key, string baseline)
        {
            string initial = draft.Values.ContainsKey(key) ? draft.Values[key] : (baseline ?? string.Empty);
            combo.Text = initial;
            combo.AddHandler(TextBoxBase.TextChangedEvent,
                new TextChangedEventHandler(delegate
                {
                    string current = combo.Text ?? string.Empty;
                    if (string.Equals(current, initial, StringComparison.Ordinal))
                    {
                        string existing;
                        if (!draft.Values.TryGetValue(key, out existing)) return;
                        if (string.Equals(existing, current, StringComparison.Ordinal)) return;
                        draft.Values[key] = current;
                        MarkDirty(draft);
                        return;
                    }
                    draft.Values[key] = current;
                    MarkDirty(draft);
                }));
        }

        private void BindCheck(CheckBox box, FormDraft draft, string key, bool baseline)
        {
            bool value = baseline;
            if (draft.Values.ContainsKey(key)) value = draft.Values[key] == "1";
            box.IsChecked = value;
            box.Click += delegate
            {
                draft.Values[key] = box.IsChecked == true ? "1" : "0";
                MarkDirty(draft);
            };
        }

        private void BindSecret(SecretFieldControl field, FormDraft draft, bool isAccount)
        {
            string initial = isAccount ? draft.AccountSecret : draft.Secret;
            bool clearFlag = isAccount ? draft.ClearAccountSecret : draft.ClearSecret;
            if (!string.IsNullOrEmpty(initial)) field.SecretText = initial;
            if (clearFlag) field.SetClearRequested(true);

            field.Changed += delegate
            {
                if (isAccount)
                {
                    draft.AccountSecret = field.SecretText;
                    draft.ClearAccountSecret = field.ClearRequested;
                }
                else
                {
                    draft.Secret = field.SecretText;
                    draft.ClearSecret = field.ClearRequested;
                }
                MarkDirty(draft);
            };
        }

        /* ---------------- Helpers ---------------- */

        private void ShowToast(string message)
        {
            if (_toastBorder == null || _toastText == null) return;
            _toastText.Text = message ?? string.Empty;
            _toastBorder.Margin = new Thickness(20, 0, 20, _saveBar.Visibility == Visibility.Visible ? 66 : 18);
            _toastBorder.Visibility = Visibility.Visible;
            if (_toastTimer != null)
            {
                _toastTimer.Stop();
                _toastTimer.Start();
            }
        }

        private static UIElement CardHeader(string title, UIElement rightElement)
        {
            DockPanel row = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 10) };
            if (rightElement != null)
            {
                DockPanel.SetDock(rightElement, Dock.Right);
                row.Children.Add(rightElement);
            }
            TextBlock t = Theme.SectionTitle(title);
            t.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(t);
            return row;
        }

        private static Grid TwoColGrid(UIElement left, UIElement right)
        {
            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(left, 0);
            Grid.SetColumn(right, 2);
            g.Children.Add(left);
            g.Children.Add(right);
            return g;
        }

        private static Grid ThreeColGrid(UIElement a, UIElement b, UIElement c)
        {
            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(a, 0);
            Grid.SetColumn(b, 2);
            Grid.SetColumn(c, 4);
            g.Children.Add(a);
            g.Children.Add(b);
            g.Children.Add(c);
            return g;
        }

        private static void ApplyPillStyle(Border pill, TextBlock label, string text, StatusTone tone)
        {
            Border template = Theme.StatusPill(text, tone);
            pill.Background = template.Background;
            pill.BorderBrush = template.BorderBrush;
            label.Text = text;
            TextBlock tLabel = template.Child as TextBlock;
            if (tLabel != null) label.Foreground = tLabel.Foreground;
        }

        private List<string> FindMissingRequiredFiles(ToolDefinition tool)
        {
            List<string> missing = new List<string>();
            string dir = _context.ToolDirectory(tool);
            if (!Directory.Exists(dir)) return missing;
            foreach (string req in tool.RequiredFiles)
            {
                string path = Path.Combine(dir, LauncherContext.NormalizeRelative(req));
                if (!File.Exists(path) && !Directory.Exists(path)) missing.Add(req);
            }
            return missing;
        }

        private static ToolMode FindMode(ToolDefinition tool, string modeId)
        {
            for (int i = 0; i < tool.Modes.Count; i++)
                if (string.Equals(tool.Modes[i].Id, modeId, StringComparison.OrdinalIgnoreCase))
                    return tool.Modes[i];
            return null;
        }

        private static List<string> ParseLines(string text)
        {
            List<string> lines = new List<string>();
            if (string.IsNullOrEmpty(text)) return lines;
            foreach (string line in text.Replace("\r\n", "\n").Split('\n'))
            {
                string trimmed = line.Trim();
                if (trimmed.Length > 0) lines.Add(trimmed);
            }
            return lines;
        }

        private static string FormatUrlLabel(string text)
        {
            int count = ParseLines(text).Count;
            return "课程链接（每行一条 · 共 " + count + " 门）";
        }

        private static string ReadIniPasswordIfSameUser(string iniPath, string username)
        {
            try
            {
                if (!File.Exists(iniPath)) return string.Empty;
                Config.IniDocument doc = Config.IniDocument.Parse(Config.TextFile.Read(iniPath).Text);
                string fileUser = doc.Get(AutovisorSettings.SectionAccount, "username", string.Empty).Trim();
                if (!string.Equals(fileUser, username, StringComparison.Ordinal)) return string.Empty;
                return doc.Get(AutovisorSettings.SectionAccount, "password", string.Empty);
            }
            catch { return string.Empty; }
        }

        private static string ReadJsonPasswordIfSameUser(string jsonPath, string userKey, string pwdKey, string username)
        {
            try
            {
                if (!File.Exists(jsonPath)) return string.Empty;
                Config.JsonValue root = Config.JsonDocument.Parse(File.ReadAllText(jsonPath, new System.Text.UTF8Encoding(false))).Root;
                if (root == null || root.Kind != Config.JsonKind.Object) return string.Empty;
                Config.JsonValue scope = root;
                Config.JsonValue nested = root.Get("unipusai");
                if (nested != null && nested.Kind == Config.JsonKind.Object && root.Get(userKey) == null)
                    scope = nested;
                Config.JsonValue u = scope.Get(userKey);
                Config.JsonValue p = scope.Get(pwdKey);
                if (u == null || u.Kind != Config.JsonKind.String || !string.Equals(u.Text.Trim(), username, StringComparison.Ordinal))
                    return string.Empty;
                return p != null && p.Kind == Config.JsonKind.String ? p.Text : string.Empty;
            }
            catch { return string.Empty; }
        }

        private bool Confirm(string text, string caption, bool warning)
        {
            if (ConfirmHook != null) return ConfirmHook(text, caption);
            MessageBoxResult result = MessageBox.Show(this, text, caption, MessageBoxButton.OKCancel,
                warning ? MessageBoxImage.Warning : MessageBoxImage.Question);
            return result == MessageBoxResult.OK;
        }

        private void Alert(string text, string caption)
        {
            if (AlertHook != null)
            {
                AlertHook(text, caption);
                return;
            }
            ShowToast(text);
        }

        private static string FormatDuration(TimeSpan span)
        {
            if (span.TotalHours >= 1) return ((int)span.TotalHours) + "小时" + span.Minutes + "分";
            if (span.TotalMinutes >= 1) return ((int)span.TotalMinutes) + "分" + span.Seconds + "秒";
            return ((int)span.TotalSeconds) + "秒";
        }

        private void OnOpenConfig(ToolDefinition tool)
        {
            if (tool == null) return;
            string path = _context.ConfigPath(tool);
            if (!File.Exists(path))
            {
                Alert("配置文件不存在：" + path, "找不到配置");
                return;
            }
            OpenWith("notepad.exe", path, "打开配置");
        }

        private void OpenPath(string path)
        {
            OpenWith("explorer.exe", path, "打开目录");
        }

        private void OpenRepository()
        {
            OpenUrl(RepositoryUrl, "项目仓库");
        }

        private void OpenUrl(string url, string title)
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            }
            catch (Exception error) { Alert("打开" + title + "失败：" + error.Message, title); }
        }

        private void OpenWith(string exePath, string argument, string title)
        {
            try
            {
                ProcessStartInfo info = new ProcessStartInfo();
                info.FileName = exePath;
                info.Arguments = ArgumentList.Join(new string[] { argument });
                info.UseShellExecute = false;
                Process.Start(info);
            }
            catch (Exception error) { Alert(title + "失败：" + error.Message, title); }
        }

        /* ---------------- Tray & Window Lifecycle ---------------- */

        private void BuildTray()
        {
            if (SuppressTrayForTests) return;
            _tray = new System.Windows.Forms.NotifyIcon();
            using (Stream iconStream = typeof(MainWindow).Assembly.GetManifestResourceStream("TimeSaver.AppIcon.ico"))
            using (System.Drawing.Icon embeddedIcon = new System.Drawing.Icon(iconStream))
            {
                _tray.Icon = (System.Drawing.Icon)embeddedIcon.Clone();
            }
            _tray.Text = "Time Saver";
            _tray.Visible = true;
            _tray.DoubleClick += delegate { ShowFromTray(); };

            System.Windows.Forms.ContextMenuStrip menu = new System.Windows.Forms.ContextMenuStrip();
            menu.Items.Add("显示主窗口", null, delegate { ShowFromTray(); });
            menu.Items.Add("退出", null, delegate { ExitApplication(); });
            _tray.ContextMenuStrip = menu;
        }

        private void ShowFromTray()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        private void ExitApplication()
        {
            _exiting = true;
            Close();
        }

        private void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (!_exiting && _state.CloseToTray)
            {
                e.Cancel = true;
                SaveState();
                Hide();
                if (!_state.AskedClosePreference)
                {
                    _state.AskedClosePreference = true;
                    SaveState();
                    if (_tray != null)
                    {
                        _tray.ShowBalloonTip(2500, "Time Saver 已最小化到托盘",
                            "右键托盘图标可彻底退出。",
                            System.Windows.Forms.ToolTipIcon.Info);
                    }
                }
                return;
            }
            SaveState();
        }

        private void SaveState()
        {
            if (WindowState == WindowState.Normal)
            {
                _state.Left = Left;
                _state.Top = Top;
                _state.Width = Width;
                _state.Height = Height;
            }
            _state.Maximized = WindowState == WindowState.Maximized;
            _state.Save(_statePath);
        }

        private void OnClosed(object sender, EventArgs e)
        {
            _closed = true;
            _drafts.Clear();
            _saveCurrentAction = null;
            if (_timer != null) _timer.Stop();
            if (_toastTimer != null) _toastTimer.Stop();
            if (_tray != null)
            {
                _tray.Visible = false;
                System.Drawing.Icon icon = _tray.Icon;
                System.Windows.Forms.ContextMenuStrip menu = _tray.ContextMenuStrip;
                _tray.Dispose();
                if (menu != null) menu.Dispose();
                if (icon != null) icon.Dispose();
            }
            _context.Log.Info("启动器退出");
        }
    }
}
