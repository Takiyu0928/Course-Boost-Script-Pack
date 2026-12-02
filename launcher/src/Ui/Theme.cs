using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TimeSaver.Ui
{
    public enum ButtonVariant
    {
        Primary,
        Secondary,
        Danger,
        Ghost,
        Chip,
        ChipActive
    }

    public enum StatusTone
    {
        Neutral,
        Success,
        Warning,
        Danger
    }

    /// <summary>
    /// Composite password/secret input with show/hide toggle and inline clear trigger.
    /// Exposes the real WPF PasswordBox so keyboard focus, accessibility and tests work naturally.
    /// </summary>
    public sealed class SecretFieldControl
    {
        public Border Container;
        public PasswordBox PasswordBox;
        public TextBox PlainBox;
        public Button ToggleButton;
        public Button ClearButton;
        public bool ClearRequested;

        private bool _syncing;
        private bool _showingPlain;

        public event Action Changed;

        public string SecretText
        {
            get { return _showingPlain ? (PlainBox.Text ?? string.Empty) : (PasswordBox.Password ?? string.Empty); }
            set
            {
                string next = value ?? string.Empty;
                _syncing = true;
                try
                {
                    PasswordBox.Password = next;
                    if (_showingPlain) PlainBox.Text = next;
                    if (next.Length > 0) ClearRequested = false;
                }
                finally
                {
                    _syncing = false;
                }
                UpdateVisualHint();
            }
        }

        private readonly TextBlock _placeholder;
        private readonly string _configuredHint;
        private readonly string _emptyHint;
        private bool _isConfigured;

        public SecretFieldControl(string name, bool isConfigured, string configuredHint, string emptyHint)
        {
            _isConfigured = isConfigured;
            _configuredHint = configuredHint;
            _emptyHint = emptyHint;

            Container = new Border();
            Container.Background = Theme.InputBg;
            Container.BorderBrush = Theme.Line;
            Container.BorderThickness = new Thickness(1);
            Container.CornerRadius = new CornerRadius(6);
            Container.Padding = new Thickness(8, 0, 4, 0);
            Container.MinHeight = 32;

            Grid grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _placeholder = new TextBlock();
            _placeholder.FontFamily = Theme.UiFont;
            _placeholder.FontSize = Theme.FontSmall;
            _placeholder.Foreground = Theme.Muted;
            _placeholder.VerticalAlignment = VerticalAlignment.Center;
            _placeholder.IsHitTestVisible = false;
            _placeholder.Margin = new Thickness(2, 0, 0, 0);
            Grid.SetColumn(_placeholder, 0);
            grid.Children.Add(_placeholder);

            PasswordBox = new PasswordBox();
            if (!string.IsNullOrEmpty(name)) PasswordBox.Name = name;
            PasswordBox.FontFamily = Theme.UiFont;
            PasswordBox.FontSize = Theme.FontBody;
            PasswordBox.Foreground = Theme.Ink;
            PasswordBox.CaretBrush = Theme.Ink;
            PasswordBox.Background = Brushes.Transparent;
            PasswordBox.BorderThickness = new Thickness(0);
            PasswordBox.VerticalContentAlignment = VerticalAlignment.Center;
            PasswordBox.Padding = new Thickness(0, 5, 0, 5);
            Grid.SetColumn(PasswordBox, 0);
            grid.Children.Add(PasswordBox);

            PlainBox = new TextBox();
            PlainBox.FontFamily = Theme.UiFont;
            PlainBox.FontSize = Theme.FontBody;
            PlainBox.Foreground = Theme.Ink;
            PlainBox.CaretBrush = Theme.Ink;
            PlainBox.Background = Brushes.Transparent;
            PlainBox.BorderThickness = new Thickness(0);
            PlainBox.VerticalContentAlignment = VerticalAlignment.Center;
            PlainBox.Padding = new Thickness(0, 5, 0, 5);
            PlainBox.IsUndoEnabled = false;
            System.Windows.Input.InputMethod.SetIsInputMethodEnabled(PlainBox, false);
            PlainBox.Visibility = Visibility.Collapsed;
            Grid.SetColumn(PlainBox, 0);
            grid.Children.Add(PlainBox);

            ToggleButton = Theme.InlineActionButton("显示");
            ToggleButton.ToolTip = "显示或隐藏输入内容";
            Grid.SetColumn(ToggleButton, 1);
            grid.Children.Add(ToggleButton);

            ClearButton = Theme.InlineActionButton("清除");
            ClearButton.ToolTip = "保存时清除已保存的密码/密钥";
            ClearButton.Visibility = isConfigured ? Visibility.Visible : Visibility.Collapsed;
            Grid.SetColumn(ClearButton, 2);
            grid.Children.Add(ClearButton);

            Container.Child = grid;

            PasswordBox.PasswordChanged += delegate
            {
                if (_syncing) return;
                _syncing = true;
                try
                {
                    if (PasswordBox.Password.Length > 0) ClearRequested = false;
                }
                finally { _syncing = false; }
                UpdateVisualHint();
                if (Changed != null) Changed();
            };

            PlainBox.TextChanged += delegate
            {
                if (_syncing) return;
                _syncing = true;
                try
                {
                    PasswordBox.Password = PlainBox.Text;
                    if (PlainBox.Text.Length > 0) ClearRequested = false;
                }
                finally { _syncing = false; }
                UpdateVisualHint();
                if (Changed != null) Changed();
            };

            ToggleButton.Click += delegate
            {
                _showingPlain = !_showingPlain;
                _syncing = true;
                try { PlainBox.Text = _showingPlain ? PasswordBox.Password : string.Empty; }
                finally { _syncing = false; }
                if (_showingPlain)
                {
                    PlainBox.Visibility = Visibility.Visible;
                    PasswordBox.Visibility = Visibility.Collapsed;
                    ToggleButton.Content = "隐藏";
                    PlainBox.Focus();
                    PlainBox.CaretIndex = PlainBox.Text.Length;
                }
                else
                {
                    PlainBox.Visibility = Visibility.Collapsed;
                    PasswordBox.Visibility = Visibility.Visible;
                    ToggleButton.Content = "显示";
                    PasswordBox.Focus();
                }
            };

            ClearButton.Click += delegate
            {
                ClearRequested = !ClearRequested;
                if (ClearRequested)
                {
                    _syncing = true;
                    try
                    {
                        PasswordBox.Password = string.Empty;
                        PlainBox.Text = string.Empty;
                    }
                    finally { _syncing = false; }
                }
                UpdateVisualHint();
                if (Changed != null) Changed();
            };

            UpdateVisualHint();
        }

        public void SetClearRequested(bool clear)
        {
            ClearRequested = clear;
            UpdateVisualHint();
        }

        private void UpdateVisualHint()
        {
            bool hasInput = PasswordBox.Password.Length > 0;
            _placeholder.Visibility = hasInput ? Visibility.Collapsed : Visibility.Visible;
            if (ClearRequested)
            {
                _placeholder.Text = "保存后将清除已存内容（再次点击可撤销）";
                _placeholder.Foreground = Theme.DangerInk;
                ClearButton.Content = "撤销";
            }
            else
            {
                _placeholder.Text = _isConfigured ? _configuredHint : _emptyHint;
                _placeholder.Foreground = Theme.Muted;
                ClearButton.Content = "清除";
            }
        }
    }

    /// <summary>
    /// Dual-theme (Dark / Light) visual design system for Time Saver.
    /// Zero external packages: uses native WPF styles and ControlTemplates via XamlReader.
    /// </summary>
    public static class Theme
    {
        public static bool IsDark { get; private set; }

        public static string HexBackground { get; private set; }
        public static string HexSidebar { get; private set; }
        public static string HexCard { get; private set; }
        public static string HexInput { get; private set; }
        public static string HexHover { get; private set; }
        public static string HexSelected { get; private set; }
        public static string HexInk { get; private set; }
        public static string HexMuted { get; private set; }
        public static string HexLine { get; private set; }
        public static string HexAccent { get; private set; }
        public static string HexAccentHover { get; private set; }
        public static string HexAccentText { get; private set; }
        public static string HexOk { get; private set; }
        public static string HexOkBg { get; private set; }
        public static string HexWarn { get; private set; }
        public static string HexWarnBg { get; private set; }
        public static string HexDanger { get; private set; }
        public static string HexDangerBg { get; private set; }
        public static string HexToastBg { get; private set; }
        public static string HexToastInk { get; private set; }

        public static Brush Background { get; private set; }
        public static Brush SidebarBg { get; private set; }
        public static Brush CardBg { get; private set; }
        public static Brush InputBg { get; private set; }
        public static Brush HoverBg { get; private set; }
        public static Brush SelectedBg { get; private set; }
        public static Brush Ink { get; private set; }
        public static Brush Muted { get; private set; }
        public static Brush Line { get; private set; }
        public static Brush Accent { get; private set; }
        public static Brush AccentHover { get; private set; }
        public static Brush AccentText { get; private set; }
        public static Brush OkInk { get; private set; }
        public static Brush OkBg { get; private set; }
        public static Brush WarnInk { get; private set; }
        public static Brush WarnBg { get; private set; }
        public static Brush DangerInk { get; private set; }
        public static Brush DangerBg { get; private set; }
        public static Brush ToastBg { get; private set; }
        public static Brush ToastInk { get; private set; }

        public static readonly FontFamily UiFont = new FontFamily("Microsoft YaHei UI, Segoe UI, Tahoma, sans-serif");
        public static readonly FontFamily MonoFont = new FontFamily("Consolas, Cascadia Mono, Courier New, monospace");

        public const double FontTitle = 18;
        public const double FontSection = 13;
        public const double FontBody = 13;
        public const double FontSmall = 12;
        public const double FontMicro = 11;

        static Theme()
        {
            Apply(true);
        }

        public static void Apply(bool dark)
        {
            IsDark = dark;
            if (dark)
            {
                HexBackground = "#121418";
                HexSidebar = "#171A20";
                HexCard = "#1B1F26";
                HexInput = "#111317";
                HexHover = "#232833";
                HexSelected = "#232A38";
                HexInk = "#F1F3F6";
                HexMuted = "#949DAE";
                HexLine = "#2A303C";
                HexAccent = "#3B82F6";
                HexAccentHover = "#2563EB";
                HexAccentText = "#FFFFFF";
                HexOk = "#22C55E";
                HexOkBg = "#13291E";
                HexWarn = "#F59E0B";
                HexWarnBg = "#2B2110";
                HexDanger = "#EF4444";
                HexDangerBg = "#2B1618";
                HexToastBg = "#F1F3F6";
                HexToastInk = "#111317";
            }
            else
            {
                HexBackground = "#FFFFFF";
                HexSidebar = "#F5F7FA";
                HexCard = "#F8F9FB";
                HexInput = "#FFFFFF";
                HexHover = "#EBEEF4";
                HexSelected = "#E8F0FE";
                HexInk = "#111827";
                HexMuted = "#64748B";
                HexLine = "#E2E8F0";
                HexAccent = "#2563EB";
                HexAccentHover = "#1D4ED8";
                HexAccentText = "#FFFFFF";
                HexOk = "#16A34A";
                HexOkBg = "#ECFDF3";
                HexWarn = "#D97706";
                HexWarnBg = "#FFFBEB";
                HexDanger = "#DC2626";
                HexDangerBg = "#FEF2F2";
                HexToastBg = "#111827";
                HexToastInk = "#FFFFFF";
            }

            Background = Frozen(HexBackground);
            SidebarBg = Frozen(HexSidebar);
            CardBg = Frozen(HexCard);
            InputBg = Frozen(HexInput);
            HoverBg = Frozen(HexHover);
            SelectedBg = Frozen(HexSelected);
            Ink = Frozen(HexInk);
            Muted = Frozen(HexMuted);
            Line = Frozen(HexLine);
            Accent = Frozen(HexAccent);
            AccentHover = Frozen(HexAccentHover);
            AccentText = Frozen(HexAccentText);
            OkInk = Frozen(HexOk);
            OkBg = Frozen(HexOkBg);
            WarnInk = Frozen(HexWarn);
            WarnBg = Frozen(HexWarnBg);
            DangerInk = Frozen(HexDanger);
            DangerBg = Frozen(HexDangerBg);
            ToastBg = Frozen(HexToastBg);
            ToastInk = Frozen(HexToastInk);
        }

        private static Brush Frozen(string hex)
        {
            SolidColorBrush brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }

        public static ImageSource LoadAppIcon()
        {
            using (Stream iconStream = typeof(Theme).Assembly.GetManifestResourceStream("TimeSaver.AppIcon.ico"))
            {
                if (iconStream == null) return null;
                return BitmapFrame.Create(iconStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            }
        }

        public static TextBlock Label(string text, double size, Brush brush)
        {
            TextBlock block = new TextBlock();
            block.Text = text ?? string.Empty;
            block.FontFamily = UiFont;
            block.FontSize = size;
            block.Foreground = brush;
            block.TextWrapping = TextWrapping.Wrap;
            return block;
        }

        public static TextBlock Title(string text)
        {
            TextBlock block = Label(text, FontTitle, Ink);
            block.FontWeight = FontWeights.SemiBold;
            return block;
        }

        public static TextBlock SectionTitle(string text)
        {
            TextBlock block = Label(text, FontSection, Ink);
            block.FontWeight = FontWeights.SemiBold;
            return block;
        }

        public static TextBlock Body(string text) { return Label(text, FontBody, Ink); }
        public static TextBlock MutedText(string text) { return Label(text, FontSmall, Muted); }
        public static TextBlock MicroText(string text) { return Label(text, FontMicro, Muted); }

        public static Border Card(UIElement content)
        {
            Border border = new Border();
            border.Background = CardBg;
            border.BorderBrush = Line;
            border.BorderThickness = new Thickness(1);
            border.CornerRadius = new CornerRadius(8);
            border.Padding = new Thickness(14, 12, 14, 12);
            border.Child = content;
            return border;
        }

        public static Border StatusPill(string text, StatusTone tone)
        {
            Brush fg = Muted;
            Brush bg = CardBg;
            Brush bd = Line;
            if (tone == StatusTone.Success) { fg = OkInk; bg = OkBg; bd = OkInk; }
            else if (tone == StatusTone.Warning) { fg = WarnInk; bg = WarnBg; bd = WarnInk; }
            else if (tone == StatusTone.Danger) { fg = DangerInk; bg = DangerBg; bd = DangerInk; }

            Border pill = new Border();
            pill.Background = bg;
            pill.BorderBrush = bd;
            pill.BorderThickness = new Thickness(1);
            pill.CornerRadius = new CornerRadius(10);
            pill.Padding = new Thickness(8, 2, 8, 2);
            pill.VerticalAlignment = VerticalAlignment.Center;
            TextBlock label = Label(text, FontMicro, fg);
            label.FontWeight = FontWeights.SemiBold;
            label.TextWrapping = TextWrapping.NoWrap;
            pill.Child = label;
            return pill;
        }

        public static Border StatusDot(StatusTone tone)
        {
            Brush color = Muted;
            double opacity = 0.45;
            if (tone == StatusTone.Success) { color = OkInk; opacity = 1.0; }
            else if (tone == StatusTone.Warning) { color = WarnInk; opacity = 1.0; }
            else if (tone == StatusTone.Danger) { color = DangerInk; opacity = 1.0; }

            Border dot = new Border();
            dot.Width = 8;
            dot.Height = 8;
            dot.CornerRadius = new CornerRadius(4);
            dot.Background = color;
            dot.Opacity = opacity;
            dot.VerticalAlignment = VerticalAlignment.Center;
            return dot;
        }

        public static Button Button(string text, ButtonVariant variant, bool compact)
        {
            string bg, fg, bd, hoverBg, hoverBd;
            double radius = 6;
            FontWeight weight = FontWeights.SemiBold;

            if (variant == ButtonVariant.Primary)
            {
                bg = HexAccent; fg = HexAccentText; bd = HexAccent;
                hoverBg = HexAccentHover; hoverBd = HexAccentHover;
            }
            else if (variant == ButtonVariant.Danger)
            {
                bg = HexDangerBg; fg = HexDanger; bd = HexDanger;
                hoverBg = HexDanger; hoverBd = HexDanger;
            }
            else if (variant == ButtonVariant.Ghost)
            {
                bg = "Transparent"; fg = HexMuted; bd = "Transparent";
                hoverBg = HexHover; hoverBd = HexLine;
                weight = FontWeights.Normal;
            }
            else if (variant == ButtonVariant.Chip)
            {
                bg = HexInput; fg = HexInk; bd = HexLine;
                hoverBg = HexHover; hoverBd = HexAccent;
                radius = 12;
                weight = FontWeights.Normal;
            }
            else if (variant == ButtonVariant.ChipActive)
            {
                bg = HexSelected; fg = HexAccent; bd = HexAccent;
                hoverBg = HexSelected; hoverBd = HexAccent;
                radius = 12;
                weight = FontWeights.SemiBold;
            }
            else
            {
                bg = HexCard; fg = HexInk; bd = HexLine;
                hoverBg = HexHover; hoverBd = HexLine;
                weight = FontWeights.Medium;
            }

            string hoverFg = variant == ButtonVariant.Danger ? "#FFFFFF" : fg;
            if (variant == ButtonVariant.Ghost) hoverFg = HexInk;

            Button btn = new Button();
            btn.Content = text;
            btn.FontFamily = UiFont;
            btn.FontSize = compact ? FontSmall : FontBody;
            btn.FontWeight = weight;
            btn.Padding = compact ? new Thickness(10, 4, 10, 4) : new Thickness(14, 6, 14, 6);
            btn.Cursor = Cursors.Hand;
            btn.VerticalAlignment = VerticalAlignment.Center;
            btn.Template = BuildButtonTemplate(bg, fg, bd, hoverBg, hoverFg, hoverBd, radius);
            return btn;
        }

        public static Button InlineActionButton(string text)
        {
            Button btn = new Button();
            btn.Content = text;
            btn.FontFamily = UiFont;
            btn.FontSize = FontMicro;
            btn.Padding = new Thickness(6, 3, 6, 3);
            btn.Margin = new Thickness(2, 0, 0, 0);
            btn.Cursor = Cursors.Hand;
            btn.VerticalAlignment = VerticalAlignment.Center;
            btn.Template = BuildButtonTemplate("Transparent", HexMuted, "Transparent", HexHover, HexInk, "Transparent", 4);
            return btn;
        }

        public static Button SidebarNavButton(string text, bool active)
        {
            Button btn = new Button();
            btn.Content = text;
            btn.FontFamily = UiFont;
            btn.FontSize = FontSmall;
            btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            btn.Padding = new Thickness(10, 7, 10, 7);
            btn.HorizontalContentAlignment = HorizontalAlignment.Left;
            btn.Cursor = Cursors.Hand;
            string bg = active ? HexSelected : "Transparent";
            string fg = active ? HexInk : HexMuted;
            string bd = active ? HexLine : "Transparent";
            btn.Template = BuildButtonTemplate(bg, fg, bd, HexHover, HexInk, HexLine, 7);
            return btn;
        }

        private static ControlTemplate BuildButtonTemplate(
            string bg, string fg, string bd, string hoverBg, string hoverFg, string hoverBd, double radius)
        {
            string xaml =
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Button'>" +
                "<Border x:Name='bd' Background='" + bg + "' BorderBrush='" + bd + "' BorderThickness='1' " +
                "CornerRadius='" + radius + "' Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>" +
                "<ContentPresenter x:Name='cp' HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}' " +
                "VerticalAlignment='{TemplateBinding VerticalContentAlignment}' TextElement.Foreground='" + fg + "'/>" +
                "</Border>" +
                "<ControlTemplate.Triggers>" +
                "<Trigger Property='IsMouseOver' Value='True'>" +
                "<Setter TargetName='bd' Property='Background' Value='" + hoverBg + "'/>" +
                "<Setter TargetName='bd' Property='BorderBrush' Value='" + hoverBd + "'/>" +
                "<Setter TargetName='cp' Property='TextElement.Foreground' Value='" + hoverFg + "'/>" +
                "</Trigger>" +
                "<Trigger Property='IsPressed' Value='True'>" +
                "<Setter TargetName='bd' Property='Opacity' Value='0.82'/>" +
                "</Trigger>" +
                "<Trigger Property='IsEnabled' Value='False'>" +
                "<Setter TargetName='bd' Property='Opacity' Value='0.42'/>" +
                "</Trigger>" +
                "</ControlTemplate.Triggers>" +
                "</ControlTemplate>";
            return (ControlTemplate)XamlReader.Parse(xaml);
        }

        public static Style SidebarListItemStyle()
        {
            string xaml =
                "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ListBoxItem'>" +
                "<Setter Property='Padding' Value='10,8,10,8'/>" +
                "<Setter Property='Margin' Value='0,0,0,4'/>" +
                "<Setter Property='Cursor' Value='Hand'/>" +
                "<Setter Property='FocusVisualStyle' Value='{x:Null}'/>" +
                "<Setter Property='Template'>" +
                "<Setter.Value>" +
                "<ControlTemplate TargetType='ListBoxItem'>" +
                "<Border x:Name='bd' Background='Transparent' BorderBrush='Transparent' BorderThickness='1' CornerRadius='8' Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>" +
                "<ContentPresenter/>" +
                "</Border>" +
                "<ControlTemplate.Triggers>" +
                "<Trigger Property='IsMouseOver' Value='True'>" +
                "<Setter TargetName='bd' Property='Background' Value='" + HexHover + "'/>" +
                "</Trigger>" +
                "<Trigger Property='IsSelected' Value='True'>" +
                "<Setter TargetName='bd' Property='Background' Value='" + HexSelected + "'/>" +
                "<Setter TargetName='bd' Property='BorderBrush' Value='" + HexAccent + "'/>" +
                "</Trigger>" +
                "</ControlTemplate.Triggers>" +
                "</ControlTemplate>" +
                "</Setter.Value>" +
                "</Setter>" +
                "</Style>";
            return (Style)XamlReader.Parse(xaml);
        }

        public static TextBox TextField(string value, bool multiline)
        {
            TextBox box = new TextBox();
            box.Text = value ?? string.Empty;
            box.FontFamily = multiline ? MonoFont : UiFont;
            box.FontSize = multiline ? FontSmall : FontBody;
            box.Foreground = Ink;
            box.CaretBrush = Ink;
            box.Background = InputBg;
            box.BorderBrush = Line;
            box.BorderThickness = new Thickness(1);
            box.Padding = new Thickness(8, 6, 8, 6);
            box.AcceptsReturn = multiline;
            box.TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap;
            if (multiline)
            {
                box.MinHeight = 68;
                box.MaxHeight = 150;
                box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            }
            box.Template = BuildTextBoxTemplate();
            return box;
        }

        private static ControlTemplate BuildTextBoxTemplate()
        {
            string xaml =
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='TextBox'>" +
                "<Border x:Name='bd' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' " +
                "BorderThickness='1' CornerRadius='6' SnapsToDevicePixels='True'>" +
                "<ScrollViewer x:Name='PART_ContentHost' Margin='0' VerticalAlignment='Center'/>" +
                "</Border>" +
                "<ControlTemplate.Triggers>" +
                "<Trigger Property='IsKeyboardFocused' Value='True'>" +
                "<Setter TargetName='bd' Property='BorderBrush' Value='" + HexAccent + "'/>" +
                "</Trigger>" +
                "<Trigger Property='IsEnabled' Value='False'>" +
                "<Setter TargetName='bd' Property='Opacity' Value='0.5'/>" +
                "</Trigger>" +
                "</ControlTemplate.Triggers>" +
                "</ControlTemplate>";
            return (ControlTemplate)XamlReader.Parse(xaml);
        }

        public static CheckBox ToggleSwitch(string text, bool isChecked)
        {
            CheckBox box = new CheckBox();
            box.Content = text;
            box.IsChecked = isChecked;
            box.FontFamily = UiFont;
            box.FontSize = FontSmall;
            box.Foreground = Ink;
            box.Cursor = Cursors.Hand;
            box.VerticalContentAlignment = VerticalAlignment.Center;
            box.Margin = new Thickness(0, 3, 14, 3);
            box.Template = BuildToggleSwitchTemplate();
            return box;
        }

        private static ControlTemplate BuildToggleSwitchTemplate()
        {
            string trackOff = IsDark ? "#333A48" : "#CBD5E1";
            string thumb = "#FFFFFF";
            string xaml =
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='CheckBox'>" +
                "<StackPanel Orientation='Horizontal' VerticalAlignment='Center'>" +
                "<Border x:Name='track' Width='32' Height='18' CornerRadius='9' Background='" + trackOff + "' Padding='2' VerticalAlignment='Center'>" +
                "<Border x:Name='thumb' Width='14' Height='14' CornerRadius='7' Background='" + thumb + "' HorizontalAlignment='Left'/>" +
                "</Border>" +
                "<ContentPresenter Margin='8,0,0,0' VerticalAlignment='Center'/>" +
                "</StackPanel>" +
                "<ControlTemplate.Triggers>" +
                "<Trigger Property='IsChecked' Value='True'>" +
                "<Setter TargetName='track' Property='Background' Value='" + HexAccent + "'/>" +
                "<Setter TargetName='thumb' Property='HorizontalAlignment' Value='Right'/>" +
                "</Trigger>" +
                "<Trigger Property='IsEnabled' Value='False'>" +
                "<Setter Property='Opacity' Value='0.45'/>" +
                "</Trigger>" +
                "</ControlTemplate.Triggers>" +
                "</ControlTemplate>";
            return (ControlTemplate)XamlReader.Parse(xaml);
        }

        public static ComboBox Combo(string[] items, string selected, bool editable)
        {
            ComboBox combo = new ComboBox();
            combo.FontFamily = UiFont;
            combo.FontSize = FontBody;
            combo.Foreground = Ink;
            combo.Background = InputBg;
            combo.BorderBrush = Line;
            combo.BorderThickness = new Thickness(1);
            combo.MinHeight = 32;
            combo.IsEditable = editable;
            combo.ItemContainerStyle = BuildComboItemStyle();
            combo.Template = BuildComboBoxTemplate(editable);
            if (items != null) foreach (string item in items) combo.Items.Add(item);
            if (selected != null)
            {
                if (editable) combo.Text = selected;
                else combo.SelectedItem = selected;
            }
            return combo;
        }

        private static Style BuildComboItemStyle()
        {
            string xaml =
                "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ComboBoxItem'>" +
                "<Setter Property='Foreground' Value='" + HexInk + "'/>" +
                "<Setter Property='Background' Value='Transparent'/>" +
                "<Setter Property='Padding' Value='10,6,10,6'/>" +
                "<Setter Property='Cursor' Value='Hand'/>" +
                "<Setter Property='Template'>" +
                "<Setter.Value>" +
                "<ControlTemplate TargetType='ComboBoxItem'>" +
                "<Border x:Name='bd' Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}' CornerRadius='4'>" +
                "<ContentPresenter/>" +
                "</Border>" +
                "<ControlTemplate.Triggers>" +
                "<Trigger Property='IsHighlighted' Value='True'>" +
                "<Setter TargetName='bd' Property='Background' Value='" + HexHover + "'/>" +
                "</Trigger>" +
                "<Trigger Property='IsSelected' Value='True'>" +
                "<Setter TargetName='bd' Property='Background' Value='" + HexSelected + "'/>" +
                "</Trigger>" +
                "</ControlTemplate.Triggers>" +
                "</ControlTemplate>" +
                "</Setter.Value>" +
                "</Setter>" +
                "</Style>";
            return (Style)XamlReader.Parse(xaml);
        }

        private static ControlTemplate BuildComboBoxTemplate(bool editable)
        {
            string inner = editable
                ? "<TextBox x:Name='PART_EditableTextBox' Margin='8,0,26,0' Background='Transparent' BorderThickness='0' " +
                  "Foreground='" + HexInk + "' CaretBrush='" + HexInk + "' VerticalAlignment='Center' Focusable='True'/>"
                : "<ContentPresenter x:Name='ContentSite' IsHitTestVisible='False' Content='{TemplateBinding SelectionBoxItem}' " +
                  "ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}' Margin='9,0,26,0' VerticalAlignment='Center' HorizontalAlignment='Left'/>";

            string xaml =
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ComboBox'>" +
                "<Grid>" +
                "<ToggleButton x:Name='ToggleButton' Focusable='False' ClickMode='Press' " +
                "IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'>" +
                "<ToggleButton.Template>" +
                "<ControlTemplate TargetType='ToggleButton'>" +
                "<Border x:Name='bd' Background='" + HexInput + "' BorderBrush='" + HexLine + "' BorderThickness='1' CornerRadius='6'>" +
                "<Grid>" +
                "<Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='24'/></Grid.ColumnDefinitions>" +
                "<TextBlock Grid.Column='1' Text='▾' Foreground='" + HexMuted + "' FontSize='11' HorizontalAlignment='Center' VerticalAlignment='Center'/>" +
                "</Grid>" +
                "</Border>" +
                "<ControlTemplate.Triggers>" +
                "<Trigger Property='IsMouseOver' Value='True'><Setter TargetName='bd' Property='BorderBrush' Value='" + HexAccent + "'/></Trigger>" +
                "</ControlTemplate.Triggers>" +
                "</ControlTemplate>" +
                "</ToggleButton.Template>" +
                "</ToggleButton>" +
                inner +
                "<Popup x:Name='PART_Popup' Placement='Bottom' IsOpen='{TemplateBinding IsDropDownOpen}' AllowsTransparency='True' Focusable='False' PopupAnimation='Fade'>" +
                "<Border MinWidth='{TemplateBinding ActualWidth}' MaxHeight='240' Margin='0,4,0,0' Padding='4' " +
                "Background='" + HexCard + "' BorderBrush='" + HexLine + "' BorderThickness='1' CornerRadius='6'>" +
                "<ScrollViewer VerticalScrollBarVisibility='Auto'><StackPanel IsItemsHost='True'/></ScrollViewer>" +
                "</Border>" +
                "</Popup>" +
                "</Grid>" +
                "</ControlTemplate>";
            return (ControlTemplate)XamlReader.Parse(xaml);
        }

        public static StackPanel Field(string label, UIElement input)
        {
            StackPanel panel = new StackPanel();
            panel.Orientation = Orientation.Vertical;
            panel.Margin = new Thickness(0, 0, 0, 8);
            TextBlock caption = Label(label, FontMicro, Muted);
            caption.Margin = new Thickness(0, 0, 0, 4);
            panel.Children.Add(caption);
            panel.Children.Add(input);
            return panel;
        }

        public static Border ActionBanner(string message, StatusTone tone, string buttonText, RoutedEventHandler onAction)
        {
            Brush fg = tone == StatusTone.Danger ? DangerInk : WarnInk;
            Brush bg = tone == StatusTone.Danger ? DangerBg : WarnBg;

            Border banner = new Border();
            banner.Background = bg;
            banner.BorderBrush = fg;
            banner.BorderThickness = new Thickness(1);
            banner.CornerRadius = new CornerRadius(7);
            banner.Padding = new Thickness(12, 8, 12, 8);

            DockPanel layout = new DockPanel();
            layout.LastChildFill = true;
            if (!string.IsNullOrEmpty(buttonText) && onAction != null)
            {
                Button action = Button(buttonText, ButtonVariant.Secondary, true);
                action.Margin = new Thickness(12, 0, 0, 0);
                action.Click += onAction;
                DockPanel.SetDock(action, Dock.Right);
                layout.Children.Add(action);
            }

            TextBlock text = Label(message, FontSmall, Ink);
            text.VerticalAlignment = VerticalAlignment.Center;
            layout.Children.Add(text);
            banner.Child = layout;
            return banner;
        }

        public static Expander AdvancedExpander(string header, UIElement content)
        {
            Expander exp = new Expander();
            exp.Header = header;
            exp.Content = content;
            exp.FontFamily = UiFont;
            exp.FontSize = FontSmall;
            exp.Foreground = Muted;
            exp.Padding = new Thickness(0, 8, 0, 0);
            exp.Margin = new Thickness(0, 2, 0, 0);
            return exp;
        }

        public static Border ModeCard(string title, string desc, bool selected, Action onClick)
        {
            Border card = new Border();
            card.Background = selected ? SelectedBg : InputBg;
            card.BorderBrush = selected ? Accent : Line;
            card.BorderThickness = new Thickness(selected ? 1.5 : 1);
            card.CornerRadius = new CornerRadius(8);
            card.Padding = new Thickness(12, 10, 12, 10);
            card.Cursor = Cursors.Hand;

            StackPanel body = new StackPanel();
            TextBlock t = Label(title, FontBody, Ink);
            t.FontWeight = FontWeights.SemiBold;
            body.Children.Add(t);
            TextBlock d = Label(desc, FontMicro, Muted);
            d.Margin = new Thickness(0, 4, 0, 0);
            body.Children.Add(d);
            card.Child = body;

            card.MouseLeftButtonUp += delegate { if (onClick != null) onClick(); };
            card.MouseEnter += delegate { if (!selected) card.Background = HoverBg; };
            card.MouseLeave += delegate { if (!selected) card.Background = InputBg; };
            return card;
        }

        public static ContextMenu StyledContextMenu()
        {
            ContextMenu menu = new ContextMenu();
            menu.Background = CardBg;
            menu.Foreground = Ink;
            menu.BorderBrush = Line;
            menu.BorderThickness = new Thickness(1);
            menu.FontFamily = UiFont;
            menu.FontSize = FontSmall;
            return menu;
        }
    }
}
