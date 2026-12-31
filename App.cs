using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;
using WF = System.Windows.Forms;
using MediaColor = System.Windows.Media.Color;
using MediaBrushes = System.Windows.Media.Brushes;
using MediaBrush = System.Windows.Media.Brush;
using MediaFontFamily = System.Windows.Media.FontFamily;
using IOPath = System.IO.Path;

namespace RgbLite
{
    public class MainWindow : Window
    {
        readonly string _baseDir;
        readonly string _layoutPath;
        readonly string _settingsPath;
        readonly string _presetsPath;
        readonly string _layoutPresetsPath;
        readonly string _pluginsDir;
        string _effectsRoot;
        readonly bool _previewMode;
        readonly bool _startSilent;
        readonly EventWaitHandle _wakeEvent;
        Thread _wakeThread;

        readonly RgbAppSettings _settings;
        readonly PresetStore _presets;
        readonly LayoutPresetStore _layoutPresets;
        EffectPreset _activePreset;
        LayoutPreset _activeLayoutPreset;
        bool _suppressUiEvents;
        readonly DispatcherTimer _saveTimer;

        ChassisLayout _layout;
        List<LedComponent> _orderedComps = new List<LedComponent>();
        int _yicoTotalLeds;
        LedComponent _selectedComp;
        bool _suppressTransformEvents;

        readonly DeviceManager _deviceMgr;
        readonly KeyboardReactiveMonitor _kbMonitor = new KeyboardReactiveMonitor();
        bool _effectSupportsTap;
        List<EffectItem> _allEffects;
        EffectItem _currentEffect;

        // Background hardware dispatch worker
        readonly AutoResetEvent _frameSignal = new AutoResetEvent(false);
        readonly object _frameLock = new object();
        Dictionary<string, byte[]> _pendingCompRgb;
        Dictionary<string, byte[]> _solidKeepaliveMap;
        Thread _hwThread;
        volatile bool _running = true;
        volatile bool _suspended = false;
        volatile bool _ramSyncEnabled = true;
        volatile int _brightnessPct = 100;
        volatile int _renderFps = 30;
        volatile int _targetFps = 30;
        volatile bool _showOverlay = true;
        volatile int _seekChannel = 0;
        byte _solidR = 0x00, _solidG = 0xB8, _solidB = 0xFF;

        // Selected device transform editor bar (fixed 36px height slot so canvas NEVER jumps on click!)
        readonly Border _transformBar;
        readonly Border _multiSelBar;
        readonly TextBlock _selCompNameText;
        readonly Slider _rotSlider;
        readonly TextBlock _rotValText;
        readonly Slider _scaleSlider;
        readonly TextBlock _scaleValText;
        readonly CheckBox _flipToggle;
        readonly List<List<LayoutItemDto>> _layoutUndoStack = new List<List<LayoutItemDto>>();
        long _lastTransformUndoTicks;
        long _lastNudgeUndoTicks;

        // WebView2 host
        WebView2 _webView;
        bool _webViewReady;
        bool _webViewInitializing;
        string _lastInjectedScriptId;
        readonly Border _solidPreviewBox;

        // UI controls
        readonly TextBlock _searchPlaceholder;
        readonly Button _quickSolidBtn;
        readonly Button _quickOffBtn;
        readonly Button _sidebarDevBtn;
        readonly Button _tabEffectsBtn;
        readonly Button _tabPresetsBtn;
        readonly Grid _effectsViewPanel;
        readonly Grid _presetsViewPanel;
        readonly TextBox _searchBox;
        readonly ListBox _effectList;
        readonly ListBox _presetList;
        readonly TextBlock _presetEmptyText;
        readonly Border _savePresetBar;
        readonly TextBox _presetNameBox;
        readonly ComboBox _presetLayoutBindBox;
        readonly ComboBox _layoutPresetBox;
        readonly Border _saveLayoutBar;
        readonly TextBox _layoutNameBox;
        sealed class LayoutBindOption
        {
            public string Id;
            public string Name;
            public string Label;
            public override string ToString() { return Label; }
        }
        readonly TextBlock _effectTitleText;
        readonly TextBlock _effectDescText;
        readonly Border _deviceSummaryPill;
        readonly Border _deviceSummaryDot;
        readonly TextBlock _deviceSummaryText;
        readonly TextBlock _fpsMemText;
        readonly Button _overlayBtn;
        readonly Slider _brightSlider;
        readonly TextBlock _brightValText;
        readonly StackPanel _paramsPanel;
        readonly TextBlock _paramsEmptyText;

        readonly DispatcherTimer _uiTimer;
        readonly WF.NotifyIcon _trayIcon;
        bool _reallyExit;
        bool _inTray;
        double _savedLeft = double.NaN;
        double _savedTop = double.NaN;
        int _frameCounter;
        long _fpsLastTicks = Stopwatch.GetTimestamp();
        int _measuredFps;

        // Status brushes (semantic)
        static readonly SolidColorBrush BrushGreen         = Freeze(new SolidColorBrush(MediaColor.FromRgb(46, 178, 114)));
        static readonly SolidColorBrush BrushAmber         = Freeze(new SolidColorBrush(MediaColor.FromRgb(225, 165, 42)));
        static readonly SolidColorBrush BrushRed           = Freeze(new SolidColorBrush(MediaColor.FromRgb(232, 86, 84)));

        // Live mutable theme brushes (unfrozen so changing .Color repaints every WPF element instantly)
        static readonly SolidColorBrush BrushMuted         = new SolidColorBrush(MediaColor.FromRgb(142, 149, 160));
        static readonly SolidColorBrush BrushTextPrimary   = new SolidColorBrush(MediaColor.FromRgb(243, 243, 243));
        static readonly SolidColorBrush BrushTextSecondary = new SolidColorBrush(MediaColor.FromRgb(154, 158, 166));
        static readonly SolidColorBrush BrushAccentCyan    = new SolidColorBrush(MediaColor.FromRgb(96, 205, 255));
        static readonly SolidColorBrush BrushCardBg        = new SolidColorBrush(MediaColor.FromArgb(18, 255, 255, 255));
        static readonly SolidColorBrush BrushCardBorder    = new SolidColorBrush(MediaColor.FromArgb(24, 255, 255, 255));
        static readonly SolidColorBrush BrushSubTileBg     = new SolidColorBrush(MediaColor.FromArgb(12, 255, 255, 255));
        static readonly SolidColorBrush BrushSubTileBorder = new SolidColorBrush(MediaColor.FromArgb(18, 255, 255, 255));
        static readonly SolidColorBrush BrushTabActiveBg   = new SolidColorBrush(MediaColor.FromArgb(30, 255, 255, 255));
        static readonly SolidColorBrush BrushSwatchBorder  = new SolidColorBrush(MediaColor.FromArgb(75, 255, 255, 255));
        static readonly SolidColorBrush BrushDivider       = new SolidColorBrush(MediaColor.FromArgb(20, 255, 255, 255));

        static T Freeze<T>(T f) where T : Freezable { if (f.CanFreeze) f.Freeze(); return f; }

        static void SyncThemeBrushes()
        {
            BrushAccentCyan.Color = ThemeManager.AccentColor;
            if (ThemeManager.IsLightTheme)
            {
                BrushTextPrimary.Color   = MediaColor.FromRgb(24, 24, 27);
                BrushTextSecondary.Color = MediaColor.FromRgb(95, 100, 110);
                BrushMuted.Color         = MediaColor.FromRgb(130, 136, 146);
                BrushCardBg.Color        = MediaColor.FromArgb(185, 255, 255, 255);
                BrushCardBorder.Color    = MediaColor.FromArgb(26, 0, 0, 0);
                BrushSubTileBg.Color     = MediaColor.FromArgb(120, 255, 255, 255);
                BrushSubTileBorder.Color = MediaColor.FromArgb(22, 0, 0, 0);
                BrushTabActiveBg.Color   = MediaColor.FromArgb(225, 255, 255, 255);
                BrushSwatchBorder.Color  = MediaColor.FromArgb(60, 0, 0, 0);
                BrushDivider.Color       = MediaColor.FromArgb(18, 0, 0, 0);
            }
            else
            {
                BrushTextPrimary.Color   = MediaColor.FromRgb(243, 243, 243);
                BrushTextSecondary.Color = MediaColor.FromRgb(154, 158, 166);
                BrushMuted.Color         = MediaColor.FromRgb(142, 149, 160);
                BrushCardBg.Color        = MediaColor.FromArgb(18, 255, 255, 255);
                BrushCardBorder.Color    = MediaColor.FromArgb(24, 255, 255, 255);
                BrushSubTileBg.Color     = MediaColor.FromArgb(12, 255, 255, 255);
                BrushSubTileBorder.Color = MediaColor.FromArgb(18, 255, 255, 255);
                BrushTabActiveBg.Color   = MediaColor.FromArgb(30, 255, 255, 255);
                BrushSwatchBorder.Color  = MediaColor.FromArgb(75, 255, 255, 255);
                BrushDivider.Color       = MediaColor.FromArgb(20, 255, 255, 255);
            }
        }

        public MainWindow(bool previewMode = false, bool silentArg = false, EventWaitHandle wakeEvent = null)
        {
            _previewMode = previewMode;
            _wakeEvent = wakeEvent;
            _baseDir = AppDomain.CurrentDomain.BaseDirectory;
            _layoutPath = IOPath.Combine(_baseDir, "layout.json");
            _settingsPath = IOPath.Combine(_baseDir, "settings.json");
            _presetsPath = IOPath.Combine(_baseDir, "presets.json");
            _layoutPresetsPath = IOPath.Combine(_baseDir, "layouts.json");
            _pluginsDir = IOPath.Combine(_baseDir, "Plugins");

            _settings = previewMode ? new RgbAppSettings() : RgbAppSettings.Load(_settingsPath);
            _presets = previewMode ? new PresetStore() : PresetStore.Load(_presetsPath);
            _layoutPresets = previewMode ? new LayoutPresetStore() : LayoutPresetStore.Load(_layoutPresetsPath);
            _startSilent = !previewMode && (silentArg || _settings.SilentStart);
            _effectsRoot = RgbAppSettings.ResolveEffectsFolder(_settings.EffectsFolder);
            if (!previewMode && string.Equals(_effectsRoot, RgbAppSettings.DefaultEffectsFolder, StringComparison.OrdinalIgnoreCase))
            {
                try { if (!Directory.Exists(_effectsRoot)) Directory.CreateDirectory(_effectsRoot); } catch { }
            }
            _brightnessPct = _settings.BrightnessPct;
            _renderFps = _settings.RenderFps;
            _targetFps = _settings.TargetFps;
            _showOverlay = _settings.ShowOverlay;
            _ramSyncEnabled = _settings.RamSyncEnabled;
            ParseHexToSolid(_settings.SolidColorHex);

            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _saveTimer.Tick += (s, e) => { _saveTimer.Stop(); SaveSettingsNow(); };

            _layout = previewMode ? BuildSampleLayout() : ChassisLayout.LoadOrImport(_baseDir);
            RebuildChannelOrdering();

            _allEffects = EffectCatalog.Scan(_effectsRoot);

            if (!previewMode)
            {
                _deviceMgr = new DeviceManager();
                _deviceMgr.LoadPlugins(_pluginsDir, _baseDir);
                if (_deviceMgr.SyncFixedGeometryComponents(_layout))
                    _layout.SaveToDir(_baseDir);
                RebuildChannelOrdering();
            }

            EnsureDefaultLayoutPreset();

            ThemeManager.RefreshFromSystem();
            SyncThemeBrushes();
            ThemeManager.InstallResources(this);

            Title = "RgbLite — 轻量化灯光控制";
            try { Icon = LoadWindowIcon(); } catch { }
            Width = 1060;
            Height = 665;
            MinWidth = 980;
            MinHeight = 620;
            if (_startSilent)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = -32000;
                Top = -32000;
                Opacity = 0;
                ShowInTaskbar = false;
            }
            else
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
            FontFamily = new MediaFontFamily("Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI");
            Foreground = BrushTextPrimary;
            SetResourceReference(BackgroundProperty, "WindowFallbackBgBrush");
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

            SourceInitialized += (s, e) =>
            {
                ThemeManager.ApplyBackdropToWindow(this);
                if (!_previewMode)
                {
                    _kbMonitor.AttachToWindow(this);
                    _kbMonitor.KeyPressed += OnReactiveKeyPressed;
                }
            };

            // 3-column Fluent layout: Left Effects | Center Live Stage | Right Params
            var root = new Grid { Margin = new Thickness(18, 14, 18, 16) };
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(236) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(252) });

            // =================================================================
            // LEFT PANEL: Navigation Sidebar (Effects, Presets, Global Actions)
            // =================================================================
            var leftCard = MakeCard();
            var leftGrid = new Grid();
            leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 0: Header
            leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 1: Segmented tabs
            leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 2: Content
            leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 3: Footer nav (Devices & Settings)

            var leftHdr = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            leftHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            leftHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            leftHdr.Children.Add(new TextBlock
            {
                Text = "灯效库",
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushTextPrimary,
                VerticalAlignment = VerticalAlignment.Center
            });

            var refreshEffBtn = new Button
            {
                Style = (Style)FindResource("FluentGhostButtonStyle"),
                Content = "刷新",
                Height = 24,
                FontSize = 11.5,
                Padding = new Thickness(7, 0, 7, 0),
                ToolTip = "重新扫描当前灯效文件夹"
            };
            refreshEffBtn.Click += (s, e) => ReloadEffectsCatalog(true);
            Grid.SetColumn(refreshEffBtn, 1);
            leftHdr.Children.Add(refreshEffBtn);

            Grid.SetRow(leftHdr, 0);
            leftGrid.Children.Add(leftHdr);

            // Segmented tab bar: 全部灯效 | 我的预设 (N)
            var tabBar = new Border
            {
                Background = BrushSubTileBg,
                BorderBrush = BrushSubTileBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(2),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var tabGrid = new Grid();
            tabGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tabGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _tabEffectsBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "全部灯效",
                Height = 25,
                FontSize = 11.5,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(4, 0, 4, 0)
            };
            _tabEffectsBtn.Click += (s, e) => SwitchLeftTab(false);
            Grid.SetColumn(_tabEffectsBtn, 0);
            tabGrid.Children.Add(_tabEffectsBtn);

            _tabPresetsBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "我的预设",
                Height = 25,
                FontSize = 11.5,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(4, 0, 4, 0)
            };
            _tabPresetsBtn.Click += (s, e) => SwitchLeftTab(true);
            Grid.SetColumn(_tabPresetsBtn, 1);
            tabGrid.Children.Add(_tabPresetsBtn);

            tabBar.Child = tabGrid;
            Grid.SetRow(tabBar, 1);
            leftGrid.Children.Add(tabBar);

            // View 1: All Effects (Search + Pinned Quick Modes + Hairline + HTML Effects List)
            _effectsViewPanel = new Grid();
            _effectsViewPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Search
            _effectsViewPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Quick solid/off
            _effectsViewPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // List

            _searchBox = new TextBox
            {
                Style = (Style)FindResource("FluentTextBoxStyle"),
                Height = 30,
                ToolTip = "输入关键词筛选 SignalRGB 灯效"
            };
            _searchBox.TextChanged += (s, e) => FilterEffects();
            var searchWrap = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            _searchPlaceholder = new TextBlock
            {
                Text = string.Format("搜索 {0} 个灯效...", Math.Max(0, _allEffects.Count - 2)),
                FontSize = 12,
                Foreground = BrushMuted,
                Margin = new Thickness(11, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            _searchBox.TextChanged += (s, e) => _searchPlaceholder.Visibility = string.IsNullOrEmpty(_searchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            searchWrap.Children.Add(_searchBox);
            searchWrap.Children.Add(_searchPlaceholder);
            Grid.SetRow(searchWrap, 0);
            _effectsViewPanel.Children.Add(searchWrap);

            // Pinned built-in quick modes (separated cleanly from 3rd-party HTML effects)
            var quickStack = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
            var quickRow = new Grid();
            quickRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            quickRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            quickRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _quickSolidBtn = new Button
            {
                Style = (Style)FindResource("FluentGhostButtonStyle"),
                Content = "纯色常亮",
                Height = 26,
                FontSize = 11.5,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                ToolTip = "极省模式：不启动 WebView2，常驻仅 ~20 MB 内存"
            };
            _quickSolidBtn.Click += (s, e) => SelectBuiltInEffect(false);
            Grid.SetColumn(_quickSolidBtn, 0);
            quickRow.Children.Add(_quickSolidBtn);

            _quickOffBtn = new Button
            {
                Style = (Style)FindResource("FluentGhostButtonStyle"),
                Content = "一键关灯",
                Height = 26,
                FontSize = 11.5,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                ToolTip = "关闭全部机箱、内存与外设灯光"
            };
            _quickOffBtn.Click += (s, e) => SelectBuiltInEffect(true);
            Grid.SetColumn(_quickOffBtn, 2);
            quickRow.Children.Add(_quickOffBtn);

            quickStack.Children.Add(quickRow);
            quickStack.Children.Add(new Border
            {
                Height = 1,
                Background = BrushDivider,
                Margin = new Thickness(2, 8, 2, 0)
            });
            Grid.SetRow(quickStack, 1);
            _effectsViewPanel.Children.Add(quickStack);

            _effectList = new ListBox
            {
                Background = MediaBrushes.Transparent,
                BorderThickness = new Thickness(0),
                ItemContainerStyle = (Style)FindResource("FluentListBoxItemStyle")
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(_effectList, ScrollBarVisibility.Disabled);
            FilterEffects();
            _effectList.SelectionChanged += (s, e) =>
            {
                if (_suppressUiEvents) return;
                var item = _effectList.SelectedItem as EffectItem;
                if (item != null)
                {
                    _activePreset = null;
                    _settings.LastPresetId = null;
                    ApplyCachedParamsToEffect(item);
                    SelectEffect(item);
                    ScheduleSaveSettings();
                }
            };
            Grid.SetRow(_effectList, 2);
            _effectsViewPanel.Children.Add(_effectList);

            Grid.SetRow(_effectsViewPanel, 2);
            leftGrid.Children.Add(_effectsViewPanel);

            // View 2: My Saved Presets
            _presetsViewPanel = new Grid { Visibility = Visibility.Collapsed };
            _presetsViewPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _presetsViewPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var presetListWrap = new Grid();
            _presetList = new ListBox
            {
                Background = MediaBrushes.Transparent,
                BorderThickness = new Thickness(0),
                ItemContainerStyle = (Style)FindResource("FluentListBoxItemStyle")
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(_presetList, ScrollBarVisibility.Disabled);
            _presetList.SelectionChanged += (s, e) =>
            {
                if (_suppressUiEvents) return;
                var preset = _presetList.SelectedItem as EffectPreset;
                if (preset != null) ApplyPreset(preset);
            };
            _presetEmptyText = new TextBlock
            {
                Text = "暂无已保存的预设。\n\n选好灯效并调完参数后，点击右侧「＋ 保存预设」即可收藏，下次打开自动播放。",
                FontSize = 12,
                Foreground = BrushTextSecondary,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(6, 14, 6, 0),
                IsHitTestVisible = false
            };
            presetListWrap.Children.Add(_presetList);
            presetListWrap.Children.Add(_presetEmptyText);
            Grid.SetRow(presetListWrap, 0);
            _presetsViewPanel.Children.Add(presetListWrap);

            var presetActions = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            presetActions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            presetActions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            presetActions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var updatePresetBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "更新当前",
                Height = 26,
                FontSize = 11.5,
                ToolTip = "将当前屏幕上的参数覆盖保存到选中的预设"
            };
            updatePresetBtn.Click += (s, e) => UpdateSelectedPreset();
            Grid.SetColumn(updatePresetBtn, 0);
            presetActions.Children.Add(updatePresetBtn);

            var delPresetBtn = new Button
            {
                Style = (Style)FindResource("FluentGhostButtonStyle"),
                Content = "删除预设",
                Height = 26,
                FontSize = 11.5,
                Foreground = BrushRed
            };
            delPresetBtn.Click += (s, e) => DeleteSelectedPreset();
            Grid.SetColumn(delPresetBtn, 2);
            presetActions.Children.Add(delPresetBtn);

            Grid.SetRow(presetActions, 1);
            _presetsViewPanel.Children.Add(presetActions);

            Grid.SetRow(_presetsViewPanel, 2);
            leftGrid.Children.Add(_presetsViewPanel);

            // Row 3: Sidebar bottom global navigation (Win11 Settings / macOS Sidebar pattern)
            var navFooter = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            navFooter.Children.Add(new Border
            {
                Height = 1,
                Background = BrushDivider,
                Margin = new Thickness(0, 0, 0, 8)
            });
            var navRow = new Grid();
            navRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            navRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            navRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _sidebarDevBtn = new Button
            {
                Style = (Style)FindResource("FluentGhostButtonStyle"),
                Content = "设备管理",
                Height = 28,
                FontSize = 12,
                Padding = new Thickness(8, 0, 8, 0),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                ToolTip = "管理 YICO 8 通道子设备、添加风扇/灯带、定位通道、管理内存与外设"
            };
            _sidebarDevBtn.Click += (s, e) => OpenDeviceManagerDialog();
            Grid.SetColumn(_sidebarDevBtn, 0);
            navRow.Children.Add(_sidebarDevBtn);

            var settingsBtn = new Button
            {
                Style = (Style)FindResource("FluentGhostButtonStyle"),
                Content = "⚙ 设置",
                Height = 28,
                FontSize = 12,
                Padding = new Thickness(10, 0, 10, 0),
                ToolTip = "开机自启动、帧率/内存同步、灯效目录与插件设置"
            };
            settingsBtn.Click += (s, e) => OpenSettingsDialog();
            Grid.SetColumn(settingsBtn, 2);
            navRow.Children.Add(settingsBtn);

            navFooter.Children.Add(navRow);
            Grid.SetRow(navFooter, 3);
            leftGrid.Children.Add(navFooter);

            SwitchLeftTab(false);
            RefreshPresetListUi();

            leftCard.Child = leftGrid;
            Grid.SetColumn(leftCard, 0);
            root.Children.Add(leftCard);

            // =================================================================
            // CENTER PANEL: Clean Title Header + Live 16:10 Canvas + Brightness
            // =================================================================
            var centerGrid = new Grid();
            centerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            centerGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            centerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Row 0: Lightweight borderless single-line header (Title + compact hardware summary pill)
            var headerBar = new Grid { Margin = new Thickness(2, 2, 2, 10) };
            headerBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _effectTitleText = new TextBlock
            {
                Text = "准备就绪",
                FontSize = 16.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushTextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            // Detached backing TextBlock (kept non-visual so transient status logs never clutter the Fluent title bar)
            _effectDescText = new TextBlock();
            Grid.SetColumn(_effectTitleText, 0);
            headerBar.Children.Add(_effectTitleText);

            // Compact single-line hardware status summary pill (hover for full device details, click for Device Manager)
            _deviceSummaryPill = new Border
            {
                Background = BrushCardBg,
                BorderBrush = BrushCardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(11, 5, 11, 5),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand
            };
            var pillInner = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _deviceSummaryDot = new Border
            {
                Width = 7,
                Height = 7,
                CornerRadius = new CornerRadius(3.5),
                Background = BrushGreen,
                Margin = new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            _deviceSummaryText = new TextBlock
            {
                Text = "设备检测中…",
                FontSize = 11.5,
                Foreground = BrushTextPrimary,
                VerticalAlignment = VerticalAlignment.Center
            };
            pillInner.Children.Add(_deviceSummaryDot);
            pillInner.Children.Add(_deviceSummaryText);
            _deviceSummaryPill.Child = pillInner;
            _deviceSummaryPill.MouseLeftButtonDown += (s, e) => OpenDeviceManagerDialog();
            RebuildDevicePills();
            Grid.SetColumn(_deviceSummaryPill, 1);
            headerBar.Children.Add(_deviceSummaryPill);

            Grid.SetRow(headerBar, 0);
            centerGrid.Children.Add(headerBar);

            // Live 16:10 Canvas Viewport + Single-Row Toolbar + Contextual Transform Bar
            var stageCard = MakeCard(new Thickness(14, 11, 14, 12));
            var stageInner = new Grid();
            stageInner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 0: Unified canvas toolbar
            stageInner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 1: Inline Save Layout Input
            stageInner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 2: 320x200 Canvas
            stageInner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 3: Contextual Transform Bar / Hint

            // Row 0: Single clean toolbar (Layout selector + Save | FPS + Grid toggle + Overflow '⋯' menu)
            var stageToolbar = new Grid { Margin = new Thickness(0, 0, 0, 9) };
            stageToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            stageToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            stageToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var leftTools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            leftTools.Children.Add(new TextBlock
            {
                Text = "布局",
                FontSize = 11.5,
                Foreground = BrushTextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 0)
            });

            _layoutPresetBox = new ComboBox
            {
                Style = (Style)FindResource("FluentComboBoxStyle"),
                Height = 26,
                MinWidth = 108,
                MaxWidth = 190,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "一键切换已保存的画布设备摆位方案"
            };
            _layoutPresetBox.SelectionChanged += (s, e) =>
            {
                if (_suppressUiEvents) return;
                var lp = _layoutPresetBox.SelectedItem as LayoutPreset;
                if (lp != null) ApplyLayoutPreset(lp, true);
            };
            leftTools.Children.Add(_layoutPresetBox);

            var updateLpBtn = new Button
            {
                Style = (Style)FindResource("FluentGhostButtonStyle"),
                Content = "保存",
                Height = 26,
                FontSize = 11.5,
                Padding = new Thickness(8, 0, 8, 0),
                Margin = new Thickness(4, 0, 0, 0),
                ToolTip = "将当前画布上的设备位置覆盖保存到选中的布局预设"
            };
            updateLpBtn.Click += (s, e) => UpdateActiveLayoutPreset();
            leftTools.Children.Add(updateLpBtn);

            Grid.SetColumn(leftTools, 0);
            stageToolbar.Children.Add(leftTools);

            var rightTools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _fpsMemText = new TextBlock
            {
                Text = "320×200 · 实时预览",
                FontSize = 11.5,
                Foreground = BrushMuted,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 10, 0)
            };
            rightTools.Children.Add(_fpsMemText);

            _overlayBtn = new Button
            {
                Style = (Style)FindResource("FluentGhostButtonStyle"),
                Content = "网格",
                Height = 26,
                FontSize = 11.5,
                Padding = new Thickness(8, 0, 8, 0),
                Margin = new Thickness(0, 0, 4, 0),
                ToolTip = "显示或隐藏画布上的设备边框与灯珠网格"
            };
            _overlayBtn.Click += (s, e) =>
            {
                _showOverlay = !_showOverlay;
                _settings.ShowOverlay = _showOverlay;
                SyncOverlayButtonVisual();
                PushConfigToWebView();
                ScheduleSaveSettings();
            };
            SyncOverlayButtonVisual();
            rightTools.Children.Add(_overlayBtn);

            // Overflow '⋯' menu consolidating low-frequency & destructive layout/config actions
            var moreMenu = new ContextMenu { Style = (Style)FindResource("FluentContextMenuStyle") };
            var miSaveAs = new MenuItem { Header = "另存为新布局…" };
            miSaveAs.Click += (s, e) => OpenSaveLayoutBar();
            moreMenu.Items.Add(miSaveAs);

            var miDelLayout = new MenuItem { Header = "删除当前布局", Foreground = BrushRed };
            miDelLayout.Click += (s, e) => DeleteActiveLayoutPreset();
            moreMenu.Items.Add(miDelLayout);

            moreMenu.Items.Add(new Separator { Background = BrushDivider, Margin = new Thickness(8, 4, 8, 4) });

            var miImport = new MenuItem { Header = "导入便携配置 (.json)…" };
            miImport.Click += (s, e) => ImportPortableConfig();
            moreMenu.Items.Add(miImport);

            var miExport = new MenuItem { Header = "导出便携配置 (.json)…" };
            miExport.Click += (s, e) => ExportPortableConfig();
            moreMenu.Items.Add(miExport);

            var miSignalRgb = new MenuItem { Header = "从 SignalRGB 导入…" };
            miSignalRgb.Click += (s, e) => ReimportLayout();
            moreMenu.Items.Add(miSignalRgb);

            var moreBtn = new Button
            {
                Style = (Style)FindResource("FluentGhostButtonStyle"),
                Content = "⋯",
                Width = 28,
                Height = 26,
                FontSize = 14,
                Padding = new Thickness(0, -2, 0, 0),
                ToolTip = "更多布局与配置导入导出选项"
            };
            moreBtn.Click += (s, e) =>
            {
                moreMenu.PlacementTarget = moreBtn;
                moreMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
                moreMenu.IsOpen = true;
            };
            rightTools.Children.Add(moreBtn);

            Grid.SetColumn(rightTools, 2);
            stageToolbar.Children.Add(rightTools);
            Grid.SetRow(stageToolbar, 0);
            stageInner.Children.Add(stageToolbar);

            // Row 1: Inline Save Layout Preset Strip (sits above WebView2, zero airspace overlap)
            _saveLayoutBar = new Border
            {
                Background = BrushSubTileBg,
                BorderBrush = BrushAccentCyan,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 0, 0, 8),
                Visibility = Visibility.Collapsed
            };
            var slGrid = new Grid();
            slGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            slGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            slGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            slGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            slGrid.Children.Add(new TextBlock
            {
                Text = "布局名称（同名将覆盖）：",
                FontSize = 11.5,
                Foreground = BrushTextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            });
            _layoutNameBox = new TextBox { Style = (Style)FindResource("FluentTextBoxStyle"), Height = 26, Margin = new Thickness(0, 0, 6, 0) };
            _layoutNameBox.KeyDown += (s, e) => { if (e.Key == Key.Enter) ConfirmSaveLayoutPreset(); else if (e.Key == Key.Escape) ThemeManager.AnimateCollapse(_saveLayoutBar, -6, 110); };
            Grid.SetColumn(_layoutNameBox, 1);
            slGrid.Children.Add(_layoutNameBox);

            var okLpBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "保存",
                Height = 26,
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(0, 0, 4, 0),
                Foreground = BrushAccentCyan
            };
            okLpBtn.Click += (s, e) => ConfirmSaveLayoutPreset();
            Grid.SetColumn(okLpBtn, 2);
            slGrid.Children.Add(okLpBtn);

            var cancelLpBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "取消",
                Height = 26,
                Padding = new Thickness(10, 0, 10, 0)
            };
            cancelLpBtn.Click += (s, e) => ThemeManager.AnimateCollapse(_saveLayoutBar, -6, 110);
            Grid.SetColumn(cancelLpBtn, 3);
            slGrid.Children.Add(cancelLpBtn);

            _saveLayoutBar.Child = slGrid;
            Grid.SetRow(_saveLayoutBar, 1);
            stageInner.Children.Add(_saveLayoutBar);

            var viewportBezel = new Border
            {
                Background = new SolidColorBrush(MediaColor.FromRgb(10, 12, 16)),
                BorderBrush = new SolidColorBrush(MediaColor.FromArgb(40, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(4)
            };
            var viewportHost = new Grid();

            _solidPreviewBox = new Border
            {
                CornerRadius = new CornerRadius(5),
                Background = new SolidColorBrush(MediaColor.FromRgb(_solidR, _solidG, _solidB)),
                Visibility = Visibility.Collapsed,
                Child = new TextBlock
                {
                    Text = "纯色直控模式（WebView2 已休眠 · 极低内存）",
                    FontSize = 13,
                    Foreground = BrushTextPrimary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Background = new SolidColorBrush(MediaColor.FromArgb(140, 0, 0, 0)),
                    Padding = new Thickness(12, 6, 12, 6)
                }
            };
            viewportHost.Children.Add(_solidPreviewBox);

            if (!previewMode)
            {
                _webView = new WebView2
                {
                    DefaultBackgroundColor = System.Drawing.Color.Black
                };
                viewportHost.Children.Add(_webView);
            }
            else
            {
                // Static mock preview for offline visual verification
                var mockBg = new Border
                {
                    CornerRadius = new CornerRadius(5),
                    Background = new LinearGradientBrush(
                        MediaColor.FromRgb(16, 48, 86),
                        MediaColor.FromRgb(110, 28, 92),
                        35),
                    Child = new TextBlock
                    {
                        Text = "SignalRGB 320×200 实时画布与 196 颗灯珠布局预览",
                        FontSize = 13,
                        Foreground = BrushTextPrimary,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                viewportHost.Children.Add(mockBg);
            }

            viewportBezel.Child = viewportHost;
            viewportBezel.HorizontalAlignment = HorizontalAlignment.Center;
            viewportBezel.VerticalAlignment = VerticalAlignment.Center;

            // Aspect-ratio locked container: inner WebView2 canvas ALWAYS stays exact 320:200 (16:10) at any window size!
            var viewportSlot = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                ClipToBounds = true
            };
            viewportSlot.Children.Add(viewportBezel);
            viewportSlot.SizeChanged += (s, e) =>
            {
                double availW = e.NewSize.Width;
                double availH = e.NewSize.Height;
                if (availW < 24 || availH < 24) return;
                const double bezelChrome = 10.0; // (4px padding + 1px border) * 2 sides
                double innerAvailW = Math.Max(16, availW - bezelChrome);
                double innerAvailH = Math.Max(10, availH - bezelChrome);
                double fitW = innerAvailW;
                double fitH = fitW * (200.0 / 320.0);
                if (fitH > innerAvailH)
                {
                    fitH = innerAvailH;
                    fitW = fitH * (320.0 / 200.0);
                }
                viewportBezel.Width = Math.Floor(fitW) + bezelChrome;
                viewportBezel.Height = Math.Floor(fitH) + bezelChrome;
            };

            Grid.SetRow(viewportSlot, 2);
            stageInner.Children.Add(viewportSlot);

            // Fixed-height (36px) contextual footer: calm empty breathing space when idle; swaps cleanly in-place on selection with ZERO canvas jump
            var transformFooter = new Grid { Height = 36, Margin = new Thickness(0, 8, 0, 0) };

            _transformBar = new Border
            {
                Background = BrushSubTileBg,
                BorderBrush = BrushSubTileBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 0, 6, 0),
                Visibility = Visibility.Collapsed
            };
            var tfGrid = new Grid { VerticalAlignment = VerticalAlignment.Center };
            tfGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tfGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var tfControls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            // Group 1: Rotation + boxed -90° / +90° quick buttons
            tfControls.Children.Add(new TextBlock { Text = "旋转", FontSize = 11.5, Foreground = BrushTextSecondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            _rotSlider = new Slider { Style = (Style)FindResource("FluentSliderStyle"), Width = 72, Minimum = 0, Maximum = 359, Value = 0, VerticalAlignment = VerticalAlignment.Center };
            ConfigurePrecisionSlider(_rotSlider, 1, 15);
            _rotSlider.ValueChanged += (s, e) => OnTransformControlChanged();
            tfControls.Children.Add(_rotSlider);

            _rotValText = new TextBlock { Text = "0°", FontSize = 11.5, Foreground = BrushTextPrimary, MinWidth = 26, TextAlignment = TextAlignment.Right, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 6, 0) };
            tfControls.Children.Add(MakeClickableValueBadge(_rotValText, _rotSlider, 1, "°"));

            var rotLeftBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "-90°",
                Height = 22,
                FontSize = 11,
                Padding = new Thickness(6, 0, 6, 0),
                Margin = new Thickness(0, 0, 4, 0),
                ToolTip = "逆时针旋转 90°"
            };
            rotLeftBtn.Click += (s, e) => RotateSelectedBy(-90);
            tfControls.Children.Add(rotLeftBtn);

            var rotRightBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "+90°",
                Height = 22,
                FontSize = 11,
                Padding = new Thickness(6, 0, 6, 0),
                ToolTip = "顺时针旋转 90°"
            };
            rotRightBtn.Click += (s, e) => RotateSelectedBy(90);
            tfControls.Children.Add(rotRightBtn);

            tfControls.Children.Add(new Border { Width = 1, Height = 14, Background = BrushDivider, Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });

            // Group 2: Scale
            tfControls.Children.Add(new TextBlock { Text = "缩放", FontSize = 11.5, Foreground = BrushTextSecondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            _scaleSlider = new Slider { Style = (Style)FindResource("FluentSliderStyle"), Width = 60, Minimum = 0.5, Maximum = 12.0, Value = 3.0, VerticalAlignment = VerticalAlignment.Center };
            ConfigurePrecisionSlider(_scaleSlider, 0.1, 0.5);
            _scaleSlider.ValueChanged += (s, e) => OnTransformControlChanged();
            tfControls.Children.Add(_scaleSlider);

            _scaleValText = new TextBlock { Text = "3.0", FontSize = 11.5, Foreground = BrushTextPrimary, MinWidth = 24, TextAlignment = TextAlignment.Right, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0) };
            tfControls.Children.Add(MakeClickableValueBadge(_scaleValText, _scaleSlider, 0.1, ""));

            tfControls.Children.Add(new Border { Width = 1, Height = 14, Background = BrushDivider, Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });

            // Group 3: Flip
            tfControls.Children.Add(new TextBlock { Text = "翻转", FontSize = 11.5, Foreground = BrushTextSecondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            _flipToggle = new CheckBox { Style = (Style)FindResource("FluentToggleStyle"), VerticalAlignment = VerticalAlignment.Center };
            _flipToggle.Checked += (s, e) => OnTransformControlChanged();
            _flipToggle.Unchecked += (s, e) => OnTransformControlChanged();
            tfControls.Children.Add(_flipToggle);

            Grid.SetColumn(tfControls, 0);
            tfGrid.Children.Add(tfControls);

            var closeSelBtn = new Button
            {
                Style = (Style)FindResource("FluentGhostButtonStyle"),
                Content = "完成",
                Height = 24,
                FontSize = 11.5,
                Foreground = BrushAccentCyan,
                Padding = new Thickness(8, 0, 8, 0),
                Margin = new Thickness(6, 0, 0, 0)
            };
            closeSelBtn.Click += (s, e) => ClearSelectedComponent();
            Grid.SetColumn(closeSelBtn, 1);
            tfGrid.Children.Add(closeSelBtn);

            _transformBar.Child = tfGrid;
            transformFooter.Children.Add(_transformBar);

            // Multi-selection bar (also exact 36px height)
            _multiSelBar = new Border
            {
                Background = BrushSubTileBg,
                BorderBrush = BrushSubTileBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 0, 6, 0),
                Visibility = Visibility.Collapsed
            };
            var multiGrid = new Grid { VerticalAlignment = VerticalAlignment.Center };
            multiGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            multiGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _selCompNameText = new TextBlock
            {
                Text = "",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushAccentCyan,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            multiGrid.Children.Add(_selCompNameText);

            var closeMultiBtn = new Button
            {
                Style = (Style)FindResource("FluentGhostButtonStyle"),
                Content = "完成",
                Height = 24,
                FontSize = 11.5,
                Foreground = BrushAccentCyan,
                Padding = new Thickness(8, 0, 8, 0)
            };
            closeMultiBtn.Click += (s, e) => ClearSelectedComponent();
            Grid.SetColumn(closeMultiBtn, 1);
            multiGrid.Children.Add(closeMultiBtn);

            _multiSelBar.Child = multiGrid;
            transformFooter.Children.Add(_multiSelBar);

            Grid.SetRow(transformFooter, 3);
            stageInner.Children.Add(transformFooter);

            RefreshLayoutPresetListUi();

            stageCard.Child = stageInner;
            Grid.SetRow(stageCard, 1);
            centerGrid.Children.Add(stageCard);

            // Bottom Global Control Bar (Full-width Fluent brightness bar matching Win11 Quick Settings & macOS Control Center)
            var ctrlCard = MakeCard(new Thickness(14, 10, 14, 10));
            ctrlCard.Margin = new Thickness(0, 10, 0, 0);

            var brRow = new Grid { VerticalAlignment = VerticalAlignment.Center };
            brRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            brRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            brRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var brLbl = new TextBlock { Text = "全局亮度", FontSize = 12.5, Foreground = BrushTextPrimary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            Grid.SetColumn(brLbl, 0);
            brRow.Children.Add(brLbl);

            _brightSlider = new Slider { Style = (Style)FindResource("FluentSliderStyle"), Minimum = 0, Maximum = 100, Value = _brightnessPct, VerticalAlignment = VerticalAlignment.Center };
            ConfigurePrecisionSlider(_brightSlider, 1, 5);
            _brightSlider.ValueChanged += (s, e) =>
            {
                _brightnessPct = (int)Math.Round(_brightSlider.Value);
                _brightValText.Text = _brightnessPct + "%";
                if (_suppressUiEvents) return;
                _settings.BrightnessPct = _brightnessPct;
                PushConfigToWebView();
                if (_currentEffect != null && (_currentEffect.IsBuiltInSolid || _currentEffect.IsBuiltInOff))
                    SendSolidOrOffNow();
                ScheduleSaveSettings();
            };
            Grid.SetColumn(_brightSlider, 1);
            brRow.Children.Add(_brightSlider);

            _brightValText = new TextBlock { Text = _brightnessPct + "%", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = BrushAccentCyan, MinWidth = 40, TextAlignment = TextAlignment.Right, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            var brightValBadge = MakeClickableValueBadge(_brightValText, _brightSlider, 1, "%");
            Grid.SetColumn(brightValBadge, 2);
            brRow.Children.Add(brightValBadge);

            ctrlCard.Child = brRow;
            Grid.SetRow(ctrlCard, 2);
            centerGrid.Children.Add(ctrlCard);

            Grid.SetColumn(centerGrid, 2);
            root.Children.Add(centerGrid);

            // =================================================================
            // RIGHT PANEL: Clean Inspector (Dynamic Effect Parameters + Save Preset)
            // =================================================================
            var rightCard = MakeCard();
            var rightGrid = new Grid();
            rightGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rightGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var rightHdr = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            rightHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rightHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            rightHdr.Children.Add(new TextBlock
            {
                Text = "灯效参数",
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushTextPrimary,
                VerticalAlignment = VerticalAlignment.Center
            });
            var savePresetBtn = new Button
            {
                Style = (Style)FindResource("FluentAccentButtonStyle"),
                Content = "＋ 保存预设",
                Height = 26,
                FontSize = 11.5,
                Padding = new Thickness(10, 0, 10, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                ToolTip = "将当前灯效及参数保存为预设"
            };
            savePresetBtn.Click += (s, e) => OpenSavePresetBar();
            Grid.SetColumn(savePresetBtn, 1);
            rightHdr.Children.Add(savePresetBtn);
            Grid.SetRow(rightHdr, 0);
            rightGrid.Children.Add(rightHdr);

            // Inline Save Preset Input Strip
            _savePresetBar = new Border
            {
                Background = BrushSubTileBg,
                BorderBrush = BrushAccentCyan,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8),
                Margin = new Thickness(0, 0, 0, 10),
                Visibility = Visibility.Collapsed
            };
            var spSave = new StackPanel();
            spSave.Children.Add(new TextBlock { Text = "预设名称（同名将更新覆盖）", FontSize = 11, Foreground = BrushTextSecondary, Margin = new Thickness(0, 0, 0, 5) });
            _presetNameBox = new TextBox { Style = (Style)FindResource("FluentTextBoxStyle"), Height = 28, Margin = new Thickness(0, 0, 0, 6) };
            _presetNameBox.KeyDown += (s, e) => { if (e.Key == Key.Enter) ConfirmSavePreset(); else if (e.Key == Key.Escape) ThemeManager.AnimateCollapse(_savePresetBar, -6, 110); };
            spSave.Children.Add(_presetNameBox);
            spSave.Children.Add(new TextBlock { Text = "切换预设时联动布局", FontSize = 11, Foreground = BrushTextSecondary, Margin = new Thickness(0, 0, 0, 4) });
            _presetLayoutBindBox = new ComboBox { Style = (Style)FindResource("FluentComboBoxStyle"), Height = 26, Margin = new Thickness(0, 0, 0, 7) };
            spSave.Children.Add(_presetLayoutBindBox);
            var saveBtnRow = new Grid();
            saveBtnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            saveBtnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            saveBtnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var okSaveBtn = new Button
            {
                Style = (Style)FindResource("FluentAccentButtonStyle"),
                Content = "保存",
                Height = 25
            };
            okSaveBtn.Click += (s, e) => ConfirmSavePreset();
            Grid.SetColumn(okSaveBtn, 0);
            saveBtnRow.Children.Add(okSaveBtn);
            var cancelSaveBtn = new Button
            {
                Style = (Style)FindResource("FluentGhostButtonStyle"),
                Content = "取消",
                Height = 25
            };
            cancelSaveBtn.Click += (s, e) => ThemeManager.AnimateCollapse(_savePresetBar, -6, 110);
            Grid.SetColumn(cancelSaveBtn, 2);
            saveBtnRow.Children.Add(cancelSaveBtn);
            spSave.Children.Add(saveBtnRow);
            _savePresetBar.Child = spSave;
            Grid.SetRow(_savePresetBar, 1);
            rightGrid.Children.Add(_savePresetBar);

            var paramsScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            _paramsPanel = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
            _paramsEmptyText = new TextBlock
            {
                Text = "选择左侧灯效后显示可调参数",
                FontSize = 12,
                Foreground = BrushTextSecondary,
                TextWrapping = TextWrapping.Wrap
            };
            _paramsPanel.Children.Add(_paramsEmptyText);
            paramsScroll.Content = _paramsPanel;
            Grid.SetRow(paramsScroll, 2);
            rightGrid.Children.Add(paramsScroll);

            rightCard.Child = rightGrid;
            Grid.SetColumn(rightCard, 4);
            root.Children.Add(rightCard);

            Content = root;

            // Global Ctrl+Z undo & Arrow-key precision nudge for selected canvas device(s)
            PreviewKeyDown += (s, e) =>
            {
                var focused = Keyboard.FocusedElement;
                if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && e.Key == Key.Z)
                {
                    if (!(focused is TextBox))
                    {
                        UndoLastLayoutEdit();
                        e.Handled = true;
                    }
                    return;
                }

                if ((_transformBar.Visibility == Visibility.Visible || _multiSelBar.Visibility == Visibility.Visible) &&
                    (e.Key == Key.Up || e.Key == Key.Down || e.Key == Key.Left || e.Key == Key.Right))
                {
                    if (focused is TextBox || focused is Slider || focused is ComboBox || focused is ComboBoxItem || focused is ListBox || focused is ListBoxItem)
                        return;

                    double step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 5.0 : 1.0;
                    double dx = e.Key == Key.Left ? -step : (e.Key == Key.Right ? step : 0.0);
                    double dy = e.Key == Key.Up ? -step : (e.Key == Key.Down ? step : 0.0);
                    if (_webViewReady && _webView != null && _webView.CoreWebView2 != null)
                    {
                        string code = string.Format(
                            System.Globalization.CultureInfo.InvariantCulture,
                            "window.__rgbNudgeSelected && window.__rgbNudgeSelected({0:0.#}, {1:0.#});",
                            dx, dy);
                        _webView.CoreWebView2.ExecuteScriptAsync(code);
                    }
                    else if (_selectedComp != null)
                    {
                        ApplyNudgeToSelectedSingle(dx, dy);
                    }
                    e.Handled = true;
                }
            };

            if (!previewMode)
            {
                _trayIcon = new WF.NotifyIcon
                {
                    Icon = LoadTrayIcon(),
                    Text = "RgbLite — 轻量化灯光控制",
                    Visible = true
                };
                RebuildTrayMenu();
                _trayIcon.MouseClick += (s, e) =>
                {
                    if (e.Button == WF.MouseButtons.Left) Dispatcher.Invoke(RestoreFromTray);
                };

                Closing += (s, e) =>
                {
                    if (!_reallyExit)
                    {
                        e.Cancel = true;
                        HideToTray();
                    }
                };

                SystemEvents.PowerModeChanged += OnPowerModeChanged;
                SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

                // Start background hardware dispatch thread
                _hwThread = new Thread(HardwareWorkerLoop) { IsBackground = true, Name = "RgbHwWorker" };
                _hwThread.Start();

                _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };
                _uiTimer.Tick += (s, e) => UpdateStatusIndicators();
                _uiTimer.Start();

                if (_wakeEvent != null)
                {
                    _wakeThread = new Thread(() =>
                    {
                        while (_running)
                        {
                            if (_wakeEvent.WaitOne(500) && _running)
                            {
                                Dispatcher.BeginInvoke(new Action(RestoreFromTray));
                            }
                        }
                    }) { IsBackground = true, Name = "RgbWakeListener" };
                    _wakeThread.Start();
                }

                Loaded += async (s, e) =>
                {
                    bool willUseBuiltIn = WillRestoreBuiltInEffect();
                    if (!willUseBuiltIn)
                    {
                        await InitWebViewAsync();
                    }
                    RestoreLastPlayback();
                    UpdateStatusIndicators();

                    if (_startSilent)
                    {
                        HideToTray();
                    }
                };
            }
            else
            {
                if (_allEffects.Count > 2)
                {
                    _effectList.SelectedIndex = 0;
                    BuildParamsUi(_allEffects[2]);
                }
            }
        }

        bool WillRestoreBuiltInEffect()
        {
            if (!string.IsNullOrEmpty(_settings.LastPresetId))
            {
                var p = _presets.FindById(_settings.LastPresetId);
                if (p != null)
                {
                    var pe = EffectCatalog.FindByKeyOrName(_allEffects, p.EffectKey, p.EffectName);
                    if (pe != null) return pe.IsBuiltInSolid || pe.IsBuiltInOff;
                }
            }
            var e = EffectCatalog.FindByKeyOrName(_allEffects, _settings.LastEffectKey, _settings.LastEffectName);
            return e != null && (e.IsBuiltInSolid || e.IsBuiltInOff);
        }

        async System.Threading.Tasks.Task InitWebViewAsync()
        {
            if (_webViewReady || _webViewInitializing || _webView == null) return;
            _webViewInitializing = true;
            try
            {
                string userData = IOPath.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "RgbLite", "WebView2");
                Directory.CreateDirectory(userData);

                var opts = new CoreWebView2EnvironmentOptions(
                    "--disable-background-timer-throttling --disable-renderer-backgrounding " +
                    "--disable-backgrounding-occluded-windows " +
                    "--disable-features=CalculateNativeWinOcclusion,IntensiveWakeUpThrottling");
                var env = await CoreWebView2Environment.CreateAsync(null, userData, opts);
                await _webView.EnsureCoreWebView2Async(env);

                var core = _webView.CoreWebView2;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.IsZoomControlEnabled = false;

                ApplyVirtualHostMapping();

                core.WebMessageReceived += OnWebMessageReceived;
                _webViewReady = true;
            }
            catch (Exception ex)
            {
                _effectDescText.Text = "WebView2 初始化失败: " + ex.Message;
            }
            finally
            {
                _webViewInitializing = false;
            }
        }

        void ApplyVirtualHostMapping()
        {
            if (_webView == null || _webView.CoreWebView2 == null) return;
            if (!string.IsNullOrEmpty(_effectsRoot) && Directory.Exists(_effectsRoot))
            {
                _webView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    "effects.local", _effectsRoot, CoreWebView2HostResourceAccessKind.Allow);
            }
        }

        void OnWebMessageReceived(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                string msg = e.TryGetWebMessageAsString();
                if (string.IsNullOrEmpty(msg)) return;

                if (msg.StartsWith("F:"))
                {
                    byte[] raw = Convert.FromBase64String(msg.Substring(2));
                    DispatchSampledFrame(raw);
                    Interlocked.Increment(ref _frameCounter);
                }
                else if (msg == "K:1" || msg == "K:0")
                {
                    _effectSupportsTap = (msg == "K:1");
                    _kbMonitor.SetActive(_effectSupportsTap);
                    if (_effectSupportsTap && _effectDescText != null)
                    {
                        string cur = _effectDescText.Text ?? "";
                        if (cur.IndexOf("按键联动", StringComparison.Ordinal) < 0)
                            _effectDescText.Text = string.IsNullOrWhiteSpace(cur)
                                ? "已自动启用全局按键联动（打字即触发画布波纹）"
                                : (cur + " · 已启用全局按键联动");
                    }
                }
                else if (msg.StartsWith("S:"))
                {
                    string selId = msg.Substring(2);
                    SelectComponentById(selId);
                }
                else if (msg.StartsWith("SM:"))
                {
                    int cnt;
                    if (int.TryParse(msg.Substring(3), out cnt) && cnt > 1)
                        ShowMultiSelectionState(cnt);
                    else
                        SelectComponentById("");
                }
                else if (msg == "UNDO")
                {
                    UndoLastLayoutEdit();
                }
                else if (msg.StartsWith("NUDGE:"))
                {
                    // Arrow-key precision nudge from canvas: NUDGE:[{"id":"...","x":123.0,"y":56.0},...]
                    var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                    var items = js.Deserialize<List<Dictionary<string, object>>>(msg.Substring(6));
                    if (items != null && items.Count > 0)
                    {
                        long now = Stopwatch.GetTimestamp();
                        double elapsedMs = (now - _lastNudgeUndoTicks) * 1000.0 / Stopwatch.Frequency;
                        if (_lastNudgeUndoTicks == 0 || elapsedMs > 500.0)
                            PushLayoutUndoSnapshot();
                        _lastNudgeUndoTicks = now;

                        bool anyChanged = false;
                        foreach (var it in items)
                        {
                            if (it == null || !it.ContainsKey("id") || !it.ContainsKey("x") || !it.ContainsKey("y")) continue;
                            string id = Convert.ToString(it["id"]);
                            double nx = Convert.ToDouble(it["x"], System.Globalization.CultureInfo.InvariantCulture);
                            double ny = Convert.ToDouble(it["y"], System.Globalization.CultureInfo.InvariantCulture);
                            foreach (var c in _layout.Components)
                            {
                                if (c.Id == id)
                                {
                                    c.X = Math.Round(nx, 1);
                                    c.Y = Math.Round(ny, 1);
                                    anyChanged = true;
                                    break;
                                }
                            }
                        }
                        if (anyChanged && !_previewMode) _layout.SaveLayoutOnly(_baseDir);
                    }
                }
                else if (msg.StartsWith("MM:"))
                {
                    // Batch group drag on preview canvas: MM:[{"id":"...","x":123.4,"y":56.7},...]
                    var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                    var items = js.Deserialize<List<Dictionary<string, object>>>(msg.Substring(3));
                    if (items != null && items.Count > 0)
                    {
                        PushLayoutUndoSnapshot();
                        bool anyChanged = false;
                        foreach (var it in items)
                        {
                            if (it == null || !it.ContainsKey("id") || !it.ContainsKey("x") || !it.ContainsKey("y")) continue;
                            string id = Convert.ToString(it["id"]);
                            double nx = Convert.ToDouble(it["x"], System.Globalization.CultureInfo.InvariantCulture);
                            double ny = Convert.ToDouble(it["y"], System.Globalization.CultureInfo.InvariantCulture);
                            foreach (var c in _layout.Components)
                            {
                                if (c.Id == id)
                                {
                                    c.X = Math.Round(nx, 1);
                                    c.Y = Math.Round(ny, 1);
                                    anyChanged = true;
                                    break;
                                }
                            }
                        }
                        if (anyChanged) _layout.SaveLayoutOnly(_baseDir);
                    }
                }
                else if (msg.StartsWith("M:"))
                {
                    // Device dragged on preview canvas: M:<id>:<x>:<y>
                    string[] parts = msg.Split(':');
                    if (parts.Length >= 4)
                    {
                        double nx, ny;
                        if (double.TryParse(parts[parts.Length - 2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out nx) &&
                            double.TryParse(parts[parts.Length - 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out ny))
                        {
                            string id = string.Join(":", parts, 1, parts.Length - 3);
                            foreach (var c in _layout.Components)
                            {
                                if (c.Id == id)
                                {
                                    PushLayoutUndoSnapshot();
                                    c.X = Math.Round(nx, 1);
                                    c.Y = Math.Round(ny, 1);
                                    _layout.SaveLayoutOnly(_baseDir);
                                    break;
                                }
                            }
                        }
                    }
                }
            }
            catch { }
        }

        void ApplyNudgeToSelectedSingle(double dx, double dy)
        {
            if (_selectedComp == null) return;
            long now = Stopwatch.GetTimestamp();
            double elapsedMs = (now - _lastNudgeUndoTicks) * 1000.0 / Stopwatch.Frequency;
            if (_lastNudgeUndoTicks == 0 || elapsedMs > 500.0)
                PushLayoutUndoSnapshot();
            _lastNudgeUndoTicks = now;

            _selectedComp.X = Math.Round(Math.Max(-20, Math.Min(310, _selectedComp.X + dx)), 1);
            _selectedComp.Y = Math.Round(Math.Max(-20, Math.Min(190, _selectedComp.Y + dy)), 1);
            if (!_previewMode) _layout.SaveLayoutOnly(_baseDir);
        }

        void ShowMultiSelectionState(int count)
        {
            _selectedComp = null;
            _selCompNameText.Text = string.Format("已多选 {0} 个设备 · 拖动或按方向键微调 · Ctrl+Z 撤回", count);
            SetFooterMode(2);
        }

        // mode: 0 = clean empty 36px breathing slot, 1 = single device transform bar, 2 = multi-select bar
        void SetFooterMode(int mode)
        {
            _transformBar.Visibility = mode == 1 ? Visibility.Visible : Visibility.Collapsed;
            _multiSelBar.Visibility = mode == 2 ? Visibility.Visible : Visibility.Collapsed;
            if (IsLoaded)
            {
                if (mode == 1) ThemeManager.AnimateEntrance(_transformBar, 4, 150);
                else if (mode == 2) ThemeManager.AnimateEntrance(_multiSelBar, 4, 150);
            }
        }

        void PushLayoutUndoSnapshot()
        {
            if (_layout == null) return;
            var snap = CloneCurrentLayoutItems();
            if (_layoutUndoStack.Count > 0 && AreLayoutSnapshotsEqual(_layoutUndoStack[_layoutUndoStack.Count - 1], snap))
                return;
            _layoutUndoStack.Add(snap);
            if (_layoutUndoStack.Count > 50)
                _layoutUndoStack.RemoveAt(0);
        }

        static bool AreLayoutSnapshotsEqual(List<LayoutItemDto> a, List<LayoutItemDto> b)
        {
            if (a == null || b == null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                if (a[i].Id != b[i].Id ||
                    Math.Abs(a[i].X - b[i].X) > 0.01 ||
                    Math.Abs(a[i].Y - b[i].Y) > 0.01 ||
                    Math.Abs(a[i].Scale - b[i].Scale) > 0.005 ||
                    Math.Abs(a[i].Rotation - b[i].Rotation) > 0.01 ||
                    a[i].Flipped != b[i].Flipped)
                    return false;
            }
            return true;
        }

        void UndoLastLayoutEdit()
        {
            if (_layoutUndoStack.Count == 0 || _layout == null) return;
            var snap = _layoutUndoStack[_layoutUndoStack.Count - 1];
            _layoutUndoStack.RemoveAt(_layoutUndoStack.Count - 1);

            var byId = new Dictionary<string, LayoutItemDto>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in snap)
                if (it != null && !string.IsNullOrEmpty(it.Id)) byId[it.Id] = it;

            foreach (var c in _layout.Components)
            {
                LayoutItemDto dto;
                if (byId.TryGetValue(c.Id, out dto))
                {
                    c.X = dto.X;
                    c.Y = dto.Y;
                    c.Scale = dto.Scale > 0 ? dto.Scale : 1.0;
                    c.Rotation = dto.Rotation;
                    c.Flipped = dto.Flipped;
                }
            }

            if (!_previewMode) _layout.SaveLayoutOnly(_baseDir);

            if (_selectedComp != null)
            {
                _suppressTransformEvents = true;
                double rot = ChassisLayout.NormalizeDeg(_selectedComp.Rotation);
                _rotSlider.Value = Math.Min(359, Math.Max(0, rot));
                _rotValText.Text = Math.Round(rot).ToString("0") + "°";
                _scaleSlider.Value = Math.Min(12.0, Math.Max(0.5, _selectedComp.Scale));
                _scaleValText.Text = _selectedComp.Scale.ToString("0.0");
                _flipToggle.IsChecked = _selectedComp.Flipped;
                _suppressTransformEvents = false;
            }

            if (_webViewReady && _webView != null && _webView.CoreWebView2 != null)
            {
                string json = BuildLayoutJsJson();
                _webView.CoreWebView2.ExecuteScriptAsync("window.__rgbReloadComps && window.__rgbReloadComps(" + json + ");");
            }

            if (_effectDescText != null)
            {
                _effectDescText.Text = _layoutUndoStack.Count > 0
                    ? string.Format("已撤回上一步画布调整（还可撤回 {0} 步）", _layoutUndoStack.Count)
                    : "已撤回上一步画布调整";
            }
        }

        void SelectComponentById(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                _selectedComp = null;
                SetFooterMode(0);
                return;
            }
            foreach (var c in _layout.Components)
            {
                if (c.Id == id)
                {
                    _selectedComp = c;
                    _suppressTransformEvents = true;
                    _transformBar.ToolTip = string.Format("当前选中：{0}（黄圈 = 第1颗灯珠 · Ctrl+Z 撤回）", c.Name);
                    double rot = ChassisLayout.NormalizeDeg(c.Rotation);
                    _rotSlider.Value = Math.Min(359, Math.Max(0, rot));
                    _rotValText.Text = Math.Round(rot).ToString("0") + "°";
                    _scaleSlider.Value = Math.Min(12.0, Math.Max(0.5, c.Scale));
                    _scaleValText.Text = c.Scale.ToString("0.0");
                    _flipToggle.IsChecked = c.Flipped;
                    _suppressTransformEvents = false;
                    SetFooterMode(1);
                    return;
                }
            }
        }

        void ClearSelectedComponent()
        {
            _selectedComp = null;
            SetFooterMode(0);
            if (_webViewReady && _webView != null && _webView.CoreWebView2 != null)
                _webView.CoreWebView2.ExecuteScriptAsync("window.__rgbSelectComp && window.__rgbSelectComp('');");
        }

        void RotateSelectedBy(double deltaDeg)
        {
            if (_selectedComp == null) return;
            PushLayoutUndoSnapshot();
            _lastTransformUndoTicks = Stopwatch.GetTimestamp();
            double next = ChassisLayout.NormalizeDeg(_selectedComp.Rotation + deltaDeg);
            _rotSlider.Value = Math.Min(359, Math.Max(0, next));
        }

        void OnTransformControlChanged()
        {
            if (_suppressTransformEvents || _selectedComp == null) return;
            long now = Stopwatch.GetTimestamp();
            double elapsedMs = (now - _lastTransformUndoTicks) * 1000.0 / Stopwatch.Frequency;
            if (_lastTransformUndoTicks == 0 || elapsedMs > 500.0)
            {
                PushLayoutUndoSnapshot();
            }
            _lastTransformUndoTicks = now;

            _selectedComp.Rotation = Math.Round(_rotSlider.Value);
            _selectedComp.Scale = Math.Round(_scaleSlider.Value, 1);
            _selectedComp.Flipped = _flipToggle.IsChecked == true;

            _rotValText.Text = _selectedComp.Rotation.ToString("0") + "°";
            _scaleValText.Text = _selectedComp.Scale.ToString("0.0");
            _layout.SaveLayoutOnly(_baseDir);

            if (_webViewReady && _webView != null && _webView.CoreWebView2 != null)
            {
                var js = new JavaScriptSerializer();
                string code = string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    "window.__rgbUpdateComp && window.__rgbUpdateComp({0}, {1:0.#}, {2:0.##}, {3});",
                    js.Serialize(_selectedComp.Id),
                    _selectedComp.Rotation,
                    _selectedComp.Scale,
                    _selectedComp.Flipped ? "true" : "false");
                _webView.CoreWebView2.ExecuteScriptAsync(code);
            }
        }

        void DispatchSampledFrame(byte[] allLedRgb)
        {
            if (_seekChannel > 0) return;

            LedComponent[] compsSnapshot;
            lock (_frameLock) { compsSnapshot = _orderedComps.ToArray(); }

            var map = new Dictionary<string, byte[]>(compsSnapshot.Length);
            int offset = 0;
            foreach (var comp in compsSnapshot)
            {
                int len = comp.LedCount * 3;
                byte[] buf = new byte[len];
                if (comp.Enabled && comp.Brightness > 0 && offset + len <= allLedRgb.Length)
                {
                    if (comp.Brightness >= 100)
                    {
                        Buffer.BlockCopy(allLedRgb, offset, buf, 0, len);
                    }
                    else
                    {
                        double k = comp.Brightness / 100.0;
                        for (int i = 0; i < len; i++)
                            buf[i] = (byte)Math.Round(allLedRgb[offset + i] * k);
                    }
                }
                map[comp.Id] = buf;
                offset += len;
            }

            lock (_frameLock)
            {
                _solidKeepaliveMap = map;
                _pendingCompRgb = map;
            }
            _frameSignal.Set();
        }

        void HardwareWorkerLoop()
        {
            long lastDispatchTicks = 0;
            while (_running)
            {
                int seekCh = _seekChannel;
                _frameSignal.WaitOne(seekCh > 0 ? 45 : 200);
                if (!_running) break;
                if (_suspended) continue;

                seekCh = _seekChannel;
                if (seekCh > 0 && _deviceMgr != null)
                {
                    SendSeekPulseFrame(seekCh);
                    lastDispatchTicks = Stopwatch.GetTimestamp();
                    continue;
                }

                Dictionary<string, byte[]> frameMap;
                Dictionary<string, byte[]> keepaliveMap;
                lock (_frameLock)
                {
                    frameMap = _pendingCompRgb;
                    _pendingCompRgb = null;
                    keepaliveMap = _solidKeepaliveMap;
                }

                if (frameMap != null && _deviceMgr != null)
                {
                    _deviceMgr.DispatchFrame(_layout, frameMap, _ramSyncEnabled);
                    lastDispatchTicks = Stopwatch.GetTimestamp();
                }
                else if (keepaliveMap != null && _deviceMgr != null)
                {
                    // Periodic ~2.2 Hz keepalive in Solid / Off mode so hardware MCUs (e.g. keyboards, controllers)
                    // never time out and revert to onboard rainbow lighting
                    long now = Stopwatch.GetTimestamp();
                    double elapsedMs = (now - lastDispatchTicks) * 1000.0 / Stopwatch.Frequency;
                    if (lastDispatchTicks == 0 || elapsedMs >= 450.0)
                    {
                        _deviceMgr.DispatchFrame(_layout, keepaliveMap, _ramSyncEnabled);
                        lastDispatchTicks = now;
                    }
                }
            }
        }

        void SendSeekPulseFrame(int seekCh)
        {
            // Smooth ~1.4 Hz cyan breathing wave on the target YICO channel (full single-channel limit: 132 LEDs)
            double t = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
            double wave = 0.20 + 0.80 * (0.5 + 0.5 * Math.Sin(t * 2.0 * Math.PI * 1.4));
            byte g = (byte)Math.Round(215 * wave);
            byte b = (byte)Math.Round(255 * wave);

            const int YicoChannelMaxLeds = 132;
            int targetLeds = YicoChannelMaxLeds;

            var seekLayout = new ChassisLayout();
            var seekComp = new LedComponent
            {
                Id = "__seek__",
                Kind = "yico",
                Channel = seekCh,
                LedCount = targetLeds,
                Enabled = true,
                Brightness = 100
            };
            seekLayout.Components.Add(seekComp);

            byte[] buf = new byte[targetLeds * 3];
            for (int i = 0; i < targetLeds; i++)
            {
                buf[i * 3] = 0;
                buf[i * 3 + 1] = g;
                buf[i * 3 + 2] = b;
            }
            var map = new Dictionary<string, byte[]>();
            map[seekComp.Id] = buf;

            // Keep RAM off during YICO channel seek so user visually focuses on the target fan cable
            foreach (var c in _layout.Components)
            {
                if (c.Kind == "ram")
                {
                    seekLayout.Components.Add(c);
                    map[c.Id] = new byte[c.LedCount * 3];
                }
            }

            _deviceMgr.DispatchFrame(seekLayout, map, _ramSyncEnabled);
        }

        void RebuildChannelOrdering()
        {
            var next = new List<LedComponent>(_layout.Components.Count);
            int[] yicoCounts = new int[8];

            for (int ch = 1; ch <= 8; ch++)
            {
                foreach (var c in _layout.Components)
                {
                    if (c.Kind == "yico" && c.Channel == ch)
                    {
                        next.Add(c);
                        yicoCounts[ch - 1] += c.LedCount;
                    }
                }
            }

            foreach (var c in _layout.Components)
            {
                if (c.Kind != "yico") next.Add(c);
            }

            lock (_frameLock)
            {
                _orderedComps = next;
            }

            _yicoTotalLeds = 0;
            foreach (int n in yicoCounts) _yicoTotalLeds += n;
        }

        void SyncOverlayButtonVisual()
        {
            if (_overlayBtn == null) return;
            _overlayBtn.Background = _showOverlay ? BrushTabActiveBg : MediaBrushes.Transparent;
            _overlayBtn.Foreground = _showOverlay ? BrushAccentCyan : BrushTextSecondary;
        }

        void SyncQuickModeButtons()
        {
            bool isSolid = _currentEffect != null && _currentEffect.IsBuiltInSolid;
            bool isOff = _currentEffect != null && _currentEffect.IsBuiltInOff;
            if (_quickSolidBtn != null)
            {
                _quickSolidBtn.Background = isSolid ? BrushTabActiveBg : MediaBrushes.Transparent;
                _quickSolidBtn.Foreground = isSolid ? BrushAccentCyan : BrushTextSecondary;
            }
            if (_quickOffBtn != null)
            {
                _quickOffBtn.Background = isOff ? BrushTabActiveBg : MediaBrushes.Transparent;
                _quickOffBtn.Foreground = isOff ? BrushAccentCyan : BrushTextSecondary;
            }
        }

        void SelectBuiltInEffect(bool turnOff)
        {
            EffectItem target = null;
            foreach (var e in _allEffects)
            {
                if (turnOff ? e.IsBuiltInOff : e.IsBuiltInSolid) { target = e; break; }
            }
            if (target == null) return;
            _activePreset = null;
            _settings.LastPresetId = null;
            _suppressUiEvents = true;
            _effectList.SelectedItem = null;
            _suppressUiEvents = false;
            SelectEffect(target);
            ScheduleSaveSettings();
        }

        void FilterEffects()
        {
            string q = (_searchBox.Text ?? "").Trim();
            var filtered = new List<EffectItem>();
            foreach (var e in _allEffects)
            {
                if (e.IsBuiltInSolid || e.IsBuiltInOff) continue;
                if (q.Length == 0 ||
                    e.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    (e.Description != null && e.Description.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0))
                    filtered.Add(e);
            }
            _effectList.ItemsSource = filtered;
        }

        void OnReactiveKeyPressed(double gridX, double gridY)
        {
            if (!_effectSupportsTap || !_webViewReady || _webView == null || _webView.CoreWebView2 == null) return;
            double cx, cy;
            KeyboardReactiveMonitor.MapKeyToCanvas(_layout, gridX, gridY, out cx, out cy);
            string script = string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                "window.__rgbTriggerTap && window.__rgbTriggerTap({0:0.0}, {1:0.0});",
                cx, cy);
            try { _webView.CoreWebView2.ExecuteScriptAsync(script); } catch { }
        }

        async void SelectEffect(EffectItem item)
        {
            _effectSupportsTap = false;
            _kbMonitor.SetActive(false);
            _currentEffect = item;
            _settings.LastEffectKey = item.RelativeKey;
            _settings.LastEffectName = item.Name;

            string titlePrefix = _activePreset != null ? ("预设 · " + _activePreset.Name + "  (" + item.Name + ")") : item.Name;
            _effectTitleText.Text = titlePrefix;
            _effectDescText.Text = string.IsNullOrWhiteSpace(item.Description) ? (item.FilePath ?? "") : item.Description;
            SyncQuickModeButtons();

            BuildParamsUi(item);
            if (_previewMode) return;

            if (item.IsBuiltInSolid || item.IsBuiltInOff)
            {
                _solidPreviewBox.Visibility = Visibility.Visible;
                if (_webView != null)
                {
                    _webView.Visibility = Visibility.Collapsed;
                    if (_webViewReady) _webView.CoreWebView2.Navigate("about:blank");
                }
                SendSolidOrOffNow();
                return;
            }

            lock (_frameLock) { _solidKeepaliveMap = null; }
            _solidPreviewBox.Visibility = Visibility.Collapsed;
            if (_webView != null) _webView.Visibility = Visibility.Visible;
            if (_inTray && !IsVisible)
            {
                ShowInTaskbar = false;
                Opacity = 0;
                Left = -32000;
                Top = -32000;
                SetToolWindowStyle(true);
                Show();
            }
            if (!_webViewReady)
            {
                await InitWebViewAsync();
                if (!_webViewReady) return;
            }

            try
            {
                var core = _webView.CoreWebView2;
                if (!string.IsNullOrEmpty(_lastInjectedScriptId))
                {
                    core.RemoveScriptToExecuteOnDocumentCreated(_lastInjectedScriptId);
                    _lastInjectedScriptId = null;
                }

                string shim = BuildSignalRgbShimScript(item);
                _lastInjectedScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(shim);

                // Navigate via mapped virtual host so relative assets inside the effect folder work
                string rel = item.FilePath.Substring(_effectsRoot.Length).TrimStart('\\', '/').Replace('\\', '/');
                string[] segs = rel.Split('/');
                for (int i = 0; i < segs.Length; i++) segs[i] = Uri.EscapeDataString(segs[i]);
                string url = "https://effects.local/" + string.Join("/", segs);
                core.Navigate(url);
            }
            catch (Exception ex)
            {
                _effectDescText.Text = "加载灯效失败: " + ex.Message;
            }
        }

        void SendSolidOrOffNow()
        {
            if (_previewMode) return;
            bool off = _currentEffect != null && _currentEffect.IsBuiltInOff;
            double scale = off ? 0.0 : (_brightnessPct / 100.0);
            byte r = (byte)Math.Round(_solidR * scale);
            byte g = (byte)Math.Round(_solidG * scale);
            byte b = (byte)Math.Round(_solidB * scale);

            _solidPreviewBox.Background = new SolidColorBrush(MediaColor.FromRgb(r, g, b));

            var map = new Dictionary<string, byte[]>(_orderedComps.Count);
            foreach (var comp in _orderedComps)
            {
                byte[] buf = new byte[comp.LedCount * 3];
                if (!off && comp.Enabled && comp.Brightness > 0)
                {
                    double ck = comp.Brightness / 100.0;
                    byte cr = (byte)Math.Round(r * ck);
                    byte cg = (byte)Math.Round(g * ck);
                    byte cb = (byte)Math.Round(b * ck);
                    for (int i = 0; i < comp.LedCount; i++)
                    {
                        buf[i * 3]     = cr;
                        buf[i * 3 + 1] = cg;
                        buf[i * 3 + 2] = cb;
                    }
                }
                map[comp.Id] = buf;
            }

            lock (_frameLock)
            {
                _solidKeepaliveMap = map;
                _pendingCompRgb = map;
            }
            _frameSignal.Set();
        }

        void BuildParamsUi(EffectItem item)
        {
            _paramsPanel.Children.Clear();

            if (item.IsBuiltInOff)
            {
                _paramsPanel.Children.Add(new TextBlock { Text = "已关闭全部机箱与内存灯光。", FontSize = 12, Foreground = BrushTextSecondary });
                if (IsLoaded) ThemeManager.AnimateEntrance(_paramsPanel, 8, 170);
                return;
            }

            if (item.IsBuiltInSolid)
            {
                AddSolidColorSwatches();
                if (IsLoaded) ThemeManager.AnimateEntrance(_paramsPanel, 8, 170);
                return;
            }

            if (item.Params.Count == 0)
            {
                _paramsPanel.Children.Add(new TextBlock { Text = "该灯效没有额外可调参数。", FontSize = 12, Foreground = BrushTextSecondary });
                if (IsLoaded) ThemeManager.AnimateEntrance(_paramsPanel, 8, 170);
                return;
            }

            for (int pi = 0; pi < item.Params.Count; pi++)
            {
                var param = item.Params[pi];
                if (pi > 0)
                {
                    _paramsPanel.Children.Add(new Border
                    {
                        Height = 1,
                        Background = BrushDivider,
                        Margin = new Thickness(0, 10, 0, 10)
                    });
                }

                var sp = new StackPanel();

                if (param.Type == "boolean")
                {
                    var row = new Grid();
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.Children.Add(new TextBlock { Text = param.Label, FontSize = 12.5, Foreground = BrushTextPrimary, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
                    var cb = new CheckBox
                    {
                        Style = (Style)FindResource("FluentToggleStyle"),
                        IsChecked = (param.CurrentValue == "1" || param.CurrentValue.Equals("true", StringComparison.OrdinalIgnoreCase)),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    cb.Checked += (s, e) => { param.CurrentValue = "1"; PushParamToWebView(param); };
                    cb.Unchecked += (s, e) => { param.CurrentValue = "0"; PushParamToWebView(param); };
                    Grid.SetColumn(cb, 1);
                    row.Children.Add(cb);
                    sp.Children.Add(row);
                }
                else if (param.Type == "combobox" && param.Values != null && param.Values.Length > 0)
                {
                    sp.Children.Add(new TextBlock { Text = param.Label, FontSize = 12, Foreground = BrushTextSecondary, Margin = new Thickness(0, 0, 0, 6) });
                    int selIdx = Array.IndexOf(param.Values, param.CurrentValue);
                    if (selIdx < 0) selIdx = 0;
                    var combo = new ComboBox
                    {
                        Style = (Style)FindResource("FluentComboBoxStyle"),
                        ItemsSource = param.Values,
                        SelectedIndex = selIdx
                    };
                    combo.SelectionChanged += (s, e) =>
                    {
                        if (combo.SelectedItem != null)
                        {
                            param.CurrentValue = combo.SelectedItem.ToString();
                            PushParamToWebView(param);
                        }
                    };
                    sp.Children.Add(combo);
                }
                else if (param.Type == "color")
                {
                    // Clean single-row Inspector color control (click swatch for HSV picker + quick palette)
                    var row = new Grid();
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.Children.Add(new TextBlock { Text = param.Label, FontSize = 12.5, Foreground = BrushTextPrimary, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0) });

                    var colorCtrl = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                    var swatch = new Border
                    {
                        Width = 22, Height = 22, CornerRadius = new CornerRadius(5),
                        BorderBrush = BrushSwatchBorder,
                        BorderThickness = new Thickness(1),
                        Background = TryParseHexBrush(param.CurrentValue),
                        Cursor = Cursors.Hand,
                        Margin = new Thickness(0, 0, 6, 0),
                        ToolTip = "点击打开取色盘与快捷色板"
                    };
                    var hexBox = new TextBox
                    {
                        Style = (Style)FindResource("FluentTextBoxStyle"),
                        Text = param.CurrentValue,
                        Width = 74,
                        Height = 24,
                        FontSize = 11.5,
                        Padding = new Thickness(6, 0, 6, 0),
                        HorizontalContentAlignment = HorizontalAlignment.Center
                    };
                    hexBox.TextChanged += (s, e) =>
                    {
                        string v = hexBox.Text.Trim();
                        if (v.Length == 7 && v.StartsWith("#"))
                        {
                            swatch.Background = TryParseHexBrush(v);
                            param.CurrentValue = v;
                            PushParamToWebView(param);
                        }
                    };
                    swatch.MouseLeftButtonDown += (s, e) =>
                    {
                        OpenColorPicker(param.Label, param.CurrentValue, pickedHex =>
                        {
                            hexBox.Text = pickedHex;
                        });
                    };
                    colorCtrl.Children.Add(swatch);
                    colorCtrl.Children.Add(hexBox);
                    Grid.SetColumn(colorCtrl, 1);
                    row.Children.Add(colorCtrl);
                    sp.Children.Add(row);
                }
                else // number slider
                {
                    double cur;
                    if (!double.TryParse(param.CurrentValue, out cur)) cur = param.Min;
                    double min = param.Min;
                    double max = param.Max > param.Min ? param.Max : (min + 100);
                    double initVal = Math.Round(Math.Max(min, Math.Min(max, cur)));

                    var sl = new Slider
                    {
                        Style = (Style)FindResource("FluentSliderStyle"),
                        Minimum = min,
                        Maximum = max,
                        Value = initVal
                    };
                    ConfigurePrecisionSlider(sl, 1, Math.Max(1, Math.Round((max - min) / 10.0)));

                    var hdr = new Grid { Margin = new Thickness(0, 0, 0, 5) };
                    hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    hdr.Children.Add(new TextBlock { Text = param.Label, FontSize = 12.5, Foreground = BrushTextPrimary, VerticalAlignment = VerticalAlignment.Center });
                    var valTxt = new TextBlock { Text = initVal.ToString("0"), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = BrushAccentCyan, VerticalAlignment = VerticalAlignment.Center };
                    var valBadge = MakeClickableValueBadge(valTxt, sl, 1, "");
                    Grid.SetColumn(valBadge, 1);
                    hdr.Children.Add(valBadge);
                    sp.Children.Add(hdr);

                    sl.ValueChanged += (s, e) =>
                    {
                        double v = Math.Round(sl.Value);
                        string vs = v.ToString("0");
                        if (valTxt.Text == vs && param.CurrentValue == vs) return;
                        valTxt.Text = vs;
                        param.CurrentValue = vs;
                        PushParamToWebView(param);
                    };

                    var slRow = new Grid();
                    slRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    slRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    slRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var minusBtn = new Button
                    {
                        Style = (Style)FindResource("FluentGhostButtonStyle"),
                        Content = "−",
                        Width = 20,
                        Height = 20,
                        FontSize = 13,
                        Padding = new Thickness(0, -1, 0, 0),
                        Margin = new Thickness(0, 0, 4, 0),
                        HorizontalContentAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        ToolTip = "减少 1（Shift 点击 ±5，亦可在滑块上滚轮或按方向键微调）"
                    };
                    minusBtn.Click += (s, e) =>
                    {
                        double step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 5 : 1;
                        sl.Value = Math.Max(min, Math.Round(sl.Value) - step);
                    };
                    Grid.SetColumn(minusBtn, 0);
                    slRow.Children.Add(minusBtn);

                    Grid.SetColumn(sl, 1);
                    slRow.Children.Add(sl);

                    var plusBtn = new Button
                    {
                        Style = (Style)FindResource("FluentGhostButtonStyle"),
                        Content = "+",
                        Width = 20,
                        Height = 20,
                        FontSize = 13,
                        Padding = new Thickness(0, -1, 0, 0),
                        Margin = new Thickness(4, 0, 0, 0),
                        HorizontalContentAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        ToolTip = "增加 1（Shift 点击 ±5，亦可在滑块上滚轮或按方向键微调）"
                    };
                    plusBtn.Click += (s, e) =>
                    {
                        double step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 5 : 1;
                        sl.Value = Math.Min(max, Math.Round(sl.Value) + step);
                    };
                    Grid.SetColumn(plusBtn, 2);
                    slRow.Children.Add(plusBtn);

                    sp.Children.Add(slRow);
                }

                _paramsPanel.Children.Add(sp);
            }

            _paramsPanel.Children.Add(new Border
            {
                Height = 1,
                Background = BrushDivider,
                Margin = new Thickness(0, 12, 0, 8)
            });

            var resetBtn = new Button
            {
                Style = (Style)FindResource("FluentGhostButtonStyle"),
                Content = "恢复此灯效默认参数",
                Height = 28,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 8)
            };
            resetBtn.Click += (s, e) => ResetCurrentEffectParams();
            _paramsPanel.Children.Add(resetBtn);
            if (IsLoaded) ThemeManager.AnimateEntrance(_paramsPanel, 8, 170);
        }

        void ConfigurePrecisionSlider(Slider sl, double step, double largeStep)
        {
            if (sl == null) return;
            sl.IsSnapToTickEnabled = true;
            sl.TickFrequency = step;
            sl.SmallChange = step;
            sl.LargeChange = largeStep;
            sl.Focusable = true;
            sl.PreviewMouseLeftButtonDown += (s, e) => { sl.Focus(); };
            sl.PreviewMouseWheel += (s, e) =>
            {
                double mul = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 5.0 : 1.0;
                double delta = (e.Delta > 0 ? step : -step) * mul;
                double next = sl.Value + delta;
                if (step >= 1.0)
                    next = Math.Round(next / step) * step;
                else
                    next = Math.Round(next, 2);
                next = Math.Max(sl.Minimum, Math.Min(sl.Maximum, next));
                sl.Value = next;
                e.Handled = true;
            };
        }

        UIElement MakeClickableValueBadge(TextBlock valTxt, Slider sl, double step, string suffix)
        {
            var host = new Grid
            {
                HorizontalAlignment = valTxt.HorizontalAlignment,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = valTxt.Margin
            };
            valTxt.Margin = new Thickness(0);
            valTxt.Cursor = Cursors.Hand;
            valTxt.ToolTip = "点击直接输入精确数值（回车确认）";

            var editBox = new TextBox
            {
                Style = (Style)FindResource("FluentTextBoxStyle"),
                Width = double.NaN,
                MinWidth = 24,
                MaxWidth = 84,
                Height = 21,
                FontSize = 11.5,
                Padding = new Thickness(6, 0, 6, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };

            bool editing = false;
            Action<bool> finishEdit = commit =>
            {
                if (!editing) return;
                editing = false;
                if (commit)
                {
                    string raw = (editBox.Text ?? "").Trim();
                    if (!string.IsNullOrEmpty(suffix) && raw.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                        raw = raw.Substring(0, raw.Length - suffix.Length).Trim();
                    double parsed;
                    if (double.TryParse(raw, out parsed))
                    {
                        if (step >= 1.0) parsed = Math.Round(parsed / step) * step;
                        else parsed = Math.Round(parsed, 2);
                        parsed = Math.Max(sl.Minimum, Math.Min(sl.Maximum, parsed));
                        sl.Value = parsed;
                    }
                }
                editBox.Visibility = Visibility.Collapsed;
                valTxt.Visibility = Visibility.Visible;
            };

            valTxt.MouseLeftButtonDown += (s, e) =>
            {
                if (!sl.IsEnabled) return;
                editing = true;
                string curText = (valTxt.Text ?? "").Trim();
                if (!string.IsNullOrEmpty(suffix) && curText.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    curText = curText.Substring(0, curText.Length - suffix.Length).Trim();
                editBox.Text = curText;
                valTxt.Visibility = Visibility.Collapsed;
                editBox.Visibility = Visibility.Visible;
                editBox.Focus();
                editBox.SelectAll();
                e.Handled = true;
            };

            editBox.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { finishEdit(true); e.Handled = true; }
                else if (e.Key == Key.Escape) { finishEdit(false); e.Handled = true; }
            };
            editBox.LostKeyboardFocus += (s, e) => finishEdit(true);

            host.Children.Add(valTxt);
            host.Children.Add(editBox);
            return host;
        }

        void OpenColorPicker(string label, string currentHex, Action<string> onLiveColorChanged)
        {
            ResourceDictionary res = Resources.MergedDictionaries.Count > 0 ? Resources.MergedDictionaries[0] : null;
            var picker = new FluentColorPickerWindow(this, label, currentHex, res, onLiveColorChanged);
            picker.ShowDialog();
        }

        void ResetCurrentEffectParams()
        {
            if (_currentEffect == null || _currentEffect.Params.Count == 0) return;
            foreach (var p in _currentEffect.Params)
            {
                p.CurrentValue = p.DefaultValue;
                PushParamToWebView(p);
            }
            if (!string.IsNullOrEmpty(_currentEffect.RelativeKey))
                _settings.EffectParamsCache.Remove(_currentEffect.RelativeKey);
            BuildParamsUi(_currentEffect);
            ScheduleSaveSettings();
        }

        void AddSolidColorSwatches()
        {
            var hdr = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            hdr.Children.Add(new TextBlock { Text = "纯色直控（点击色块打开色盘）", FontSize = 12, Foreground = BrushTextSecondary, VerticalAlignment = VerticalAlignment.Center });

            string curHex = string.Format("#{0:X2}{1:X2}{2:X2}", _solidR, _solidG, _solidB);
            var swatch = new Border
            {
                Width = 22, Height = 22, CornerRadius = new CornerRadius(5),
                BorderBrush = BrushSwatchBorder,
                BorderThickness = new Thickness(1),
                Background = TryParseHexBrush(curHex),
                Cursor = Cursors.Hand,
                ToolTip = "点击打开取色盘选择任意颜色"
            };
            Grid.SetColumn(swatch, 1);
            hdr.Children.Add(swatch);
            _paramsPanel.Children.Add(hdr);

            var hexBox = new TextBox
            {
                Style = (Style)FindResource("FluentTextBoxStyle"),
                Text = curHex,
                Margin = new Thickness(0, 0, 0, 10)
            };
            hexBox.TextChanged += (s, e) =>
            {
                string t = hexBox.Text.Trim().TrimStart('#');
                if (t.Length == 6)
                {
                    try
                    {
                        _solidR = Convert.ToByte(t.Substring(0, 2), 16);
                        _solidG = Convert.ToByte(t.Substring(2, 2), 16);
                        _solidB = Convert.ToByte(t.Substring(4, 2), 16);
                        string full = "#" + t.ToUpperInvariant();
                        _settings.SolidColorHex = full;
                        swatch.Background = TryParseHexBrush(full);
                        SendSolidOrOffNow();
                        ScheduleSaveSettings();
                    }
                    catch { }
                }
            };
            swatch.MouseLeftButtonDown += (s, e) =>
            {
                string cur = string.Format("#{0:X2}{1:X2}{2:X2}", _solidR, _solidG, _solidB);
                OpenColorPicker("纯色常亮", cur, pickedHex => { hexBox.Text = pickedHex; });
            };
            _paramsPanel.Children.Add(hexBox);

            var wrap = new WrapPanel();
            string[] colors = new string[] { "#00B8FF", "#FF1800", "#FF6B00", "#FFD000", "#00E676", "#00E5FF", "#3B82F6", "#8B5CF6", "#EC4899", "#FFFFFF" };
            foreach (string hex in colors)
            {
                string hCopy = hex;
                var sw = new Border
                {
                    Width = 34, Height = 34, CornerRadius = new CornerRadius(6),
                    Margin = new Thickness(0, 0, 8, 8),
                    Background = TryParseHexBrush(hCopy),
                    BorderBrush = BrushCardBorder, BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand
                };
                sw.MouseDown += (s, e) => { hexBox.Text = hCopy; };
                wrap.Children.Add(sw);
            }
            _paramsPanel.Children.Add(wrap);
        }

        string BuildSignalRgbShimScript(EffectItem item)
        {
            var js = new JavaScriptSerializer();
            var sb = new StringBuilder();

            // 1. Initialize & lock SignalRGB <meta property> globals BEFORE effect script executes
            //    so hardcoded `var bgColor = "#default"` lines inside the effect cannot overwrite preset values!
            sb.AppendLine("(function(){");
            sb.AppendLine("window.engine = window.engine || { audio: { freq: new Int8Array(200), level: 0 }, zone: {} };");
            sb.AppendLine("window.__rgbValues = {};");
            sb.AppendLine("window.__rgbLockProps = true;");
            sb.AppendLine("window.__rgbSetProp = function(k, v) { window.__rgbValues[k] = v; var fn = window['on' + k + 'Changed']; if (typeof fn === 'function') { try { fn(); } catch(e) {} } };");
            sb.AppendLine("window.__rgbDefProp = function(k, v) { window.__rgbValues[k] = v; try { Object.defineProperty(window, k, { configurable: true, enumerable: true, get: function(){ return window.__rgbValues[k]; }, set: function(nv){ if (!window.__rgbLockProps) window.__rgbValues[k] = nv; } }); } catch(e) { window[k] = v; } };");

            var initPropsSb = new StringBuilder();
            foreach (var p in item.Params)
            {
                string propJson = js.Serialize(p.Property);
                string valExpr = FormatJsParamValue(p);
                sb.AppendFormat("window.__rgbDefProp({0}, {1});\n", propJson, valExpr);
                initPropsSb.AppendFormat("window.__rgbSetProp({0}, {1});\n", propJson, valExpr);
            }
            sb.AppendLine("window.__rgbApplyMetaProps = function() {\n" + initPropsSb.ToString() + "};");

            // 2. Hook getContext for preserveDrawingBuffer + willReadFrequently
            sb.AppendLine(@"
var origGetContext = HTMLCanvasElement.prototype.getContext;
HTMLCanvasElement.prototype.getContext = function(type, attrs) {
  attrs = attrs ? Object.assign({}, attrs) : {};
  if (type === '2d') { attrs.willReadFrequently = true; }
  else if (type && type.indexOf('webgl') >= 0) { attrs.preserveDrawingBuffer = true; }
  var ctx = origGetContext.call(this, type, attrs);
  if (this.id !== '__rgbOverlay') {
    var cur = window.__rgbliteCanvas;
    var curIsDom = cur && (cur.id === 'exCanvas' || cur.isConnected);
    var thisIsDom = (this.id === 'exCanvas' || this.isConnected);
    if (!curIsDom || thisIsDom) {
      if (type === '2d') { window.__rgblite2d = ctx; window.__rgbliteGl = null; }
      else if (type && type.indexOf('webgl') >= 0) { window.__rgbliteGl = ctx; window.__rgblite2d = null; }
      window.__rgbliteCanvas = this;
    }
  }
  return ctx;
};
// Keep animation cadence at SignalRGB's native 60 FPS (16ms), decoupled from hardware USB send FPS
try {
  Object.defineProperty(document, 'hidden', { get: function() { return false; }, configurable: true });
  Object.defineProperty(document, 'visibilityState', { get: function() { return 'visible'; }, configurable: true });
} catch(e) {}
window.requestAnimationFrame = function(cb) {
  return setTimeout(function(){ cb(performance.now()); }, Math.max(16, Math.round(1000 / (window.__rgbRenderFps || 30))));
};
window.cancelAnimationFrame = function(id) { clearTimeout(id); };
");

            // 3. Serialize layout & LED sampling points
            sb.Append("window.__rgbComps = ").Append(BuildLayoutJsJson()).AppendLine(";");
            sb.AppendFormat("window.__rgbBrightness = {0};\n", _brightnessPct);
            sb.AppendFormat("window.__rgbRenderFps = {0};\n", _renderFps);
            sb.AppendFormat("window.__rgbFps = {0};\n", _targetFps);
            sb.AppendFormat("window.__rgbShowOverlay = {0};\n", _showOverlay ? "true" : "false");
            sb.AppendFormat("window.__rgbInTray = {0};\n", _inTray ? "true" : "false");
            sb.AppendFormat("window.__rgbAccent = '#{0:X2}{1:X2}{2:X2}';\n",
                ThemeManager.AccentColor.R, ThemeManager.AccentColor.G, ThemeManager.AccentColor.B);
            sb.AppendFormat("window.__rgbTitle = {0};\n", js.Serialize("RgbLite - " + (item.Name ?? "Effect")));

            // 4. DOMContentLoaded: style canvas, attach interactive overlay & start sampler loop
            sb.AppendLine(@"
window.addEventListener('DOMContentLoaded', function() {
  if (window.__rgbTitle) document.title = window.__rgbTitle;
  window.__rgbLockProps = false;
  if (typeof window.__rgbApplyMetaProps === 'function') window.__rgbApplyMetaProps();
  document.documentElement.style.cssText = 'margin:0;padding:0;width:100%;height:100%;overflow:hidden;background:#000;';
  document.body.style.cssText = 'margin:0;padding:0;width:100%;height:100%;overflow:hidden;background:#000;';
  var mainCanvas = document.getElementById('exCanvas') || document.querySelector('canvas');
  if (mainCanvas) {
    mainCanvas.style.cssText = 'position:fixed;left:0;top:0;width:100vw;height:100vh;display:block;';
    window.__rgbliteCanvas = mainCanvas;
  }
  var ov = document.createElement('canvas');
  ov.id = '__rgbOverlay';
  ov.style.cssText = 'position:fixed;left:0;top:0;width:100vw;height:100vh;z-index:99999;pointer-events:auto;';
  document.body.appendChild(ov);

  function computeLedPoints(comp) {
    var w = Math.max(1, comp.w), h = Math.max(1, comp.h);
    var cxL = (w - 1) / 2.0, cyL = (h - 1) / 2.0;
    var rad = comp.rot * Math.PI / 180.0, cos = Math.cos(rad), sin = Math.sin(rad);
    var cX = comp.x + (w * comp.scale) / 2.0, cY = comp.y + (h * comp.scale) / 2.0;
    var pts = [];
    var minX = 9999, minY = 9999, maxX = -9999, maxY = -9999;
    for (var i = 0; i < comp.leds; i++) {
      var lx = i < comp.coords.length ? comp.coords[i][0] : i;
      var ly = i < comp.coords.length ? comp.coords[i][1] : 0;
      if (comp.flip) lx = (w - 1) - lx;
      var dx = (lx - cxL) * comp.scale, dy = (ly - cyL) * comp.scale;
      var gx = Math.max(0, Math.min(319, cX + dx * cos - dy * sin));
      var gy = Math.max(0, Math.min(199, cY + dx * sin + dy * cos));
      if (gx < minX) minX = gx; if (gx > maxX) maxX = gx;
      if (gy < minY) minY = gy; if (gy > maxY) maxY = gy;
      pts.push([gx, gy]);
    }
    comp._pts = pts;
    comp._box = [minX - 4, minY - 4, maxX + 4, maxY + 4];
  }
  function recomputeAll() { for (var i = 0; i < window.__rgbComps.length; i++) computeLedPoints(window.__rgbComps[i]); }
  recomputeAll();

  window.__rgbSelectedIds = [];
  function isSelectedId(id) { return window.__rgbSelectedIds.indexOf(id) >= 0; }
  function notifySelection() {
    if (!window.chrome || !window.chrome.webview) return;
    if (window.__rgbSelectedIds.length === 0) window.chrome.webview.postMessage('S:');
    else if (window.__rgbSelectedIds.length === 1) window.chrome.webview.postMessage('S:' + window.__rgbSelectedIds[0]);
    else window.chrome.webview.postMessage('SM:' + window.__rgbSelectedIds.length);
  }
  window.__rgbSelectComp = function(id) { window.__rgbSelectedIds = id ? [id] : []; };
  window.__rgbTriggerTap = function(x, y) {
    if (typeof window.onCanvasTapped === 'function') {
      try {
        var c = window.__rgbliteCanvas || document.getElementById('exCanvas') || document.querySelector('canvas');
        var tx = x, ty = y;
        if (c && c.width > 0 && c.height > 0 && (c.width !== 320 || c.height !== 200)) {
          tx = x * c.width / 320.0;
          ty = y * c.height / 200.0;
        }
        window.onCanvasTapped(tx, ty);
      } catch(e) {}
    }
  };
  function notifyTapSupport() {
    if (window.chrome && window.chrome.webview) {
      window.chrome.webview.postMessage(typeof window.onCanvasTapped === 'function' ? 'K:1' : 'K:0');
    }
  }
  notifyTapSupport();
  setTimeout(notifyTapSupport, 200);
  window.__rgbReloadComps = function(newComps) {
    window.__rgbComps = newComps || [];
    recomputeAll();
    // Drop any selected IDs that no longer exist or are disabled
    var valid = [];
    for (var i = 0; i < window.__rgbSelectedIds.length; i++) {
      var sid = window.__rgbSelectedIds[i];
      for (var j = 0; j < window.__rgbComps.length; j++) {
        if (window.__rgbComps[j].id === sid && window.__rgbComps[j].enabled !== false) { valid.push(sid); break; }
      }
    }
    window.__rgbSelectedIds = valid;
  };
  window.__rgbUpdateComp = function(id, rot, scale, flip) {
    for (var i = 0; i < window.__rgbComps.length; i++) {
      var c = window.__rgbComps[i];
      if (c.id === id) {
        c.rot = rot; c.scale = scale; c.flip = flip;
        computeLedPoints(c);
        break;
      }
    }
  };

  // Interactive device click-select, Ctrl toggle multi-select, marquee box-select & rigid group drag
  var dragItems = [], dragStartClientX = 0, dragStartClientY = 0, dragMoved = false;
  var dragMinX = 0, dragMaxX = 0, dragMinY = 0, dragMaxY = 0;
  var boxSelecting = false, boxStartX = 0, boxStartY = 0, boxCurX = 0, boxCurY = 0, boxBaseIds = [];

  ov.addEventListener('mousedown', function(e) {
    if (!window.__rgbShowOverlay || e.button !== 0) return;
    var r = ov.getBoundingClientRect();
    var mx = (e.clientX - r.left) * 320.0 / r.width;
    var my = (e.clientY - r.top) * 200.0 / r.height;
    var isCtrl = !!(e.ctrlKey || e.metaKey);

    var hit = null;
    for (var i = window.__rgbComps.length - 1; i >= 0; i--) {
      var c = window.__rgbComps[i];
      if (c.enabled === false) continue;
      var b = c._box;
      if (b && mx >= b[0] && mx <= b[2] && my >= b[1] && my <= b[3]) {
        hit = c; break;
      }
    }

    if (hit) {
      if (isCtrl) {
        // Ctrl + Click: toggle individual device in/out of selection without dragging
        var idx = window.__rgbSelectedIds.indexOf(hit.id);
        if (idx >= 0) window.__rgbSelectedIds.splice(idx, 1);
        else window.__rgbSelectedIds.push(hit.id);
        notifySelection();
        return;
      }

      // Normal click: if clicking an unselected device, replace selection; if clicking an already-selected device, keep whole group!
      if (!isSelectedId(hit.id)) {
        window.__rgbSelectedIds = [hit.id];
        notifySelection();
      }

      // Begin rigid group drag for all currently selected enabled devices (anchored to client coords + 3px deadzone)
      dragItems = [];
      dragMinX = 9999; dragMaxX = -9999; dragMinY = 9999; dragMaxY = -9999;
      for (var k = 0; k < window.__rgbComps.length; k++) {
        var sc = window.__rgbComps[k];
        if (sc.enabled !== false && isSelectedId(sc.id)) {
          dragItems.push({ comp: sc, origX: sc.x, origY: sc.y });
          if (sc.x < dragMinX) dragMinX = sc.x;
          if (sc.x > dragMaxX) dragMaxX = sc.x;
          if (sc.y < dragMinY) dragMinY = sc.y;
          if (sc.y > dragMaxY) dragMaxY = sc.y;
        }
      }
      dragStartClientX = e.clientX; dragStartClientY = e.clientY; dragMoved = false;
    } else {
      // Clicked empty canvas -> start marquee box selection
      boxSelecting = true;
      boxStartX = mx; boxStartY = my;
      boxCurX = mx; boxCurY = my;
      boxBaseIds = isCtrl ? window.__rgbSelectedIds.slice() : [];
      if (!isCtrl) {
        window.__rgbSelectedIds = [];
        notifySelection();
      }
    }
  });

  window.addEventListener('mousemove', function(e) {
    if (dragItems.length === 0 && !boxSelecting) return;
    var r = ov.getBoundingClientRect();
    var mx = (e.clientX - r.left) * 320.0 / r.width;
    var my = (e.clientY - r.top) * 200.0 / r.height;

    if (dragItems.length > 0) {
      var rawPxX = e.clientX - dragStartClientX;
      var rawPxY = e.clientY - dragStartClientY;
      if (!dragMoved && Math.abs(rawPxX) < 3 && Math.abs(rawPxY) < 3) return;
      dragMoved = true;
      var dx = rawPxX * 320.0 / r.width;
      var dy = rawPxY * 200.0 / r.height;
      // Uniformly clamp dx/dy across the entire group so relative layout NEVER distorts near canvas edges!
      dx = Math.max(-20 - dragMinX, Math.min(310 - dragMaxX, dx));
      dy = Math.max(-20 - dragMinY, Math.min(190 - dragMaxY, dy));
      for (var i = 0; i < dragItems.length; i++) {
        var it = dragItems[i];
        it.comp.x = it.origX + dx;
        it.comp.y = it.origY + dy;
        computeLedPoints(it.comp);
      }
    } else if (boxSelecting) {
      boxCurX = Math.max(0, Math.min(320, mx));
      boxCurY = Math.max(0, Math.min(200, my));
      var x1 = Math.min(boxStartX, boxCurX), x2 = Math.max(boxStartX, boxCurX);
      var y1 = Math.min(boxStartY, boxCurY), y2 = Math.max(boxStartY, boxCurY);
      if (x2 - x1 >= 2 || y2 - y1 >= 2) {
        var nextSel = boxBaseIds.slice();
        for (var j = 0; j < window.__rgbComps.length; j++) {
          var c = window.__rgbComps[j];
          if (c.enabled === false || !c._box) continue;
          var b = c._box;
          var intersects = !(b[2] < x1 || b[0] > x2 || b[3] < y1 || b[1] > y2);
          if (intersects && nextSel.indexOf(c.id) < 0) nextSel.push(c.id);
        }
        window.__rgbSelectedIds = nextSel;
      }
    }
  });

  window.addEventListener('mouseup', function() {
    if (dragItems.length > 0) {
      if (dragMoved && window.chrome && window.chrome.webview) {
        if (dragItems.length === 1) {
          var one = dragItems[0].comp;
          window.chrome.webview.postMessage('M:' + one.id + ':' + one.x.toFixed(1) + ':' + one.y.toFixed(1));
        } else {
          var batch = [];
          for (var i = 0; i < dragItems.length; i++) {
            var c = dragItems[i].comp;
            batch.push({ id: c.id, x: Number(c.x.toFixed(1)), y: Number(c.y.toFixed(1)) });
          }
          window.chrome.webview.postMessage('MM:' + JSON.stringify(batch));
        }
      }
      dragItems = [];
      dragMoved = false;
    }
    if (boxSelecting) {
      boxSelecting = false;
      notifySelection();
    }
  });

  window.__rgbNudgeSelected = function(dx, dy) {
    if (!window.__rgbSelectedIds || window.__rgbSelectedIds.length === 0) return;
    var targets = [];
    var minX = 9999, maxX = -9999, minY = 9999, maxY = -9999;
    for (var i = 0; i < window.__rgbComps.length; i++) {
      var c = window.__rgbComps[i];
      if (c.enabled !== false && isSelectedId(c.id)) {
        targets.push(c);
        if (c.x < minX) minX = c.x;
        if (c.x > maxX) maxX = c.x;
        if (c.y < minY) minY = c.y;
        if (c.y > maxY) maxY = c.y;
      }
    }
    if (targets.length === 0) return;
    dx = Math.max(-20 - minX, Math.min(310 - maxX, dx));
    dy = Math.max(-20 - minY, Math.min(190 - maxY, dy));
    if (Math.abs(dx) < 0.01 && Math.abs(dy) < 0.01) return;
    var batch = [];
    for (var j = 0; j < targets.length; j++) {
      var t = targets[j];
      t.x = Number((t.x + dx).toFixed(1));
      t.y = Number((t.y + dy).toFixed(1));
      computeLedPoints(t);
      batch.push({ id: t.id, x: t.x, y: t.y });
    }
    if (window.chrome && window.chrome.webview) {
      window.chrome.webview.postMessage('NUDGE:' + JSON.stringify(batch));
    }
  };

  // Ctrl+A selects all enabled devices, Ctrl+Z undoes, Arrow keys nudge selected device(s) by 1 (Shift = 5)
  window.addEventListener('keydown', function(e) {
    if ((e.ctrlKey || e.metaKey) && !e.shiftKey && (e.key === 'z' || e.key === 'Z')) {
      e.preventDefault();
      if (window.chrome && window.chrome.webview) window.chrome.webview.postMessage('UNDO');
      return;
    }
    if (!window.__rgbShowOverlay) return;
    if (window.__rgbSelectedIds.length > 0 &&
        (e.key === 'ArrowUp' || e.key === 'ArrowDown' || e.key === 'ArrowLeft' || e.key === 'ArrowRight')) {
      e.preventDefault();
      var step = e.shiftKey ? 5 : 1;
      var dx = e.key === 'ArrowLeft' ? -step : (e.key === 'ArrowRight' ? step : 0);
      var dy = e.key === 'ArrowUp' ? -step : (e.key === 'ArrowDown' ? step : 0);
      window.__rgbNudgeSelected(dx, dy);
      return;
    }
    if ((e.ctrlKey || e.metaKey) && (e.key === 'a' || e.key === 'A')) {
      e.preventDefault();
      var all = [];
      for (var i = 0; i < window.__rgbComps.length; i++) {
        if (window.__rgbComps[i].enabled !== false) all.push(window.__rgbComps[i].id);
      }
      window.__rgbSelectedIds = all;
      notifySelection();
    } else if (e.key === 'Escape' && window.__rgbSelectedIds.length > 0) {
      window.__rgbSelectedIds = [];
      notifySelection();
    }
  });

  var glBuf = null;
  function sampleAndSend() {
    var c = window.__rgbliteCanvas || document.getElementById('exCanvas') || document.querySelector('canvas');
    if (c && c.width > 0 && c.height > 0) {
      var cw = c.width, ch = c.height, pixels = null, isGl = false;
      try {
        if (window.__rgblite2d) {
          pixels = window.__rgblite2d.getImageData(0, 0, cw, ch).data;
        } else if (window.__rgbliteGl) {
          var gl = window.__rgbliteGl;
          if (!glBuf || glBuf.length !== cw * ch * 4) glBuf = new Uint8Array(cw * ch * 4);
          gl.readPixels(0, 0, cw, ch, gl.RGBA, gl.UNSIGNED_BYTE, glBuf);
          pixels = glBuf; isGl = true;
        }
      } catch(ex) {}

      if (pixels) {
        var totalLeds = 0;
        for (var i = 0; i < window.__rgbComps.length; i++) totalLeds += window.__rgbComps[i].leds;
        var out = new Uint8Array(totalLeds * 3);
        var br = (window.__rgbBrightness || 0) / 100.0;
        var o = 0;
        for (var ci = 0; ci < window.__rgbComps.length; ci++) {
          var comp = window.__rgbComps[ci];
          var pts = comp._pts;
          for (var li = 0; li < pts.length; li++) {
            var px = Math.min(cw - 1, Math.max(0, Math.round(pts[li][0] * cw / 320.0)));
            var py = Math.min(ch - 1, Math.max(0, Math.round(pts[li][1] * ch / 200.0)));
            if (isGl) py = (ch - 1) - py;
            var idx = (py * cw + px) * 4;
            out[o++] = Math.round(pixels[idx] * br);
            out[o++] = Math.round(pixels[idx + 1] * br);
            out[o++] = Math.round(pixels[idx + 2] * br);
          }
        }
        var bin = '';
        for (var k = 0; k < out.length; k++) bin += String.fromCharCode(out[k]);
        if (window.chrome && window.chrome.webview) {
          window.chrome.webview.postMessage('F:' + btoa(bin));
        }

        // Draw crisp overlay if visible
        if (ov.width !== ov.clientWidth || ov.height !== ov.clientHeight) {
          ov.width = Math.max(1, ov.clientWidth); ov.height = Math.max(1, ov.clientHeight);
        }
        var octx = ov.getContext('2d');
        octx.clearRect(0, 0, ov.width, ov.height);
        if (window.__rgbShowOverlay && !window.__rgbInTray) {
          var sx = ov.width / 320.0, sy = ov.height / 200.0;
          var ptr = 0;
          for (var ci = 0; ci < window.__rgbComps.length; ci++) {
            var comp = window.__rgbComps[ci];
            var pts = comp._pts;
            if (comp.enabled === false) {
              ptr += pts.length * 3;
              continue;
            }
            var isSel = isSelectedId(comp.id);
            var isSingleSel = isSel && window.__rgbSelectedIds.length === 1;
            var minX = 9999, minY = 9999, maxX = -9999, maxY = -9999;
            for (var li = 0; li < pts.length; li++) {
              var dx = pts[li][0] * sx, dy = pts[li][1] * sy;
              if (dx < minX) minX = dx; if (dx > maxX) maxX = dx;
              if (dy < minY) minY = dy; if (dy > maxY) maxY = dy;
              var rr = out[ptr++], gg = out[ptr++], bb = out[ptr++];
              octx.fillStyle = 'rgb(' + rr + ',' + gg + ',' + bb + ')';
              octx.beginPath(); octx.arc(dx, dy, (isSingleSel && li === 0) ? 4.0 : 2.6, 0, Math.PI * 2); octx.fill();
              octx.strokeStyle = (isSingleSel && li === 0) ? '#FFD000' : 'rgba(255,255,255,0.65)';
              octx.lineWidth = (isSingleSel && li === 0) ? 1.8 : 0.7; octx.stroke();
            }
            var accCol = window.__rgbAccent || '#60CDFF';
            octx.strokeStyle = isSel ? accCol : 'rgba(255,255,255,0.35)';
            octx.lineWidth = isSel ? 2.0 : 1.0;
            octx.strokeRect(minX - 5, minY - 5, (maxX - minX) + 10, (maxY - minY) + 10);
            if (isSingleSel) {
              octx.font = '11px Segoe UI, Microsoft YaHei UI, sans-serif';
              var lbl = comp.name + ' (' + Math.round(comp.rot) + '°)';
              var tw = octx.measureText(lbl).width + 8;
              var lx = Math.max(2, Math.min(ov.width - tw - 2, minX - 5));
              var ly = Math.max(16, minY - 9);
              octx.fillStyle = 'rgba(18, 22, 28, 0.88)';
              octx.fillRect(lx, ly - 13, tw, 16);
              octx.fillStyle = accCol;
              octx.fillText(lbl, lx + 4, ly - 1);
            }
          }
          // Draw translucent marquee box when box-selecting
          if (boxSelecting) {
            var bx1 = Math.min(boxStartX, boxCurX) * sx;
            var by1 = Math.min(boxStartY, boxCurY) * sy;
            var bw = Math.abs(boxCurX - boxStartX) * sx;
            var bh = Math.abs(boxCurY - boxStartY) * sy;
            if (bw >= 2 || bh >= 2) {
              var mCol = window.__rgbAccent || '#60CDFF';
              octx.save();
              octx.globalAlpha = 0.18;
              octx.fillStyle = mCol;
              octx.fillRect(bx1, by1, bw, bh);
              octx.globalAlpha = 0.9;
              octx.strokeStyle = mCol;
              octx.lineWidth = 1.5;
              octx.setLineDash([5, 3]);
              octx.strokeRect(bx1, by1, bw, bh);
              octx.restore();
            }
          }
        }
      }
    }
    setTimeout(sampleAndSend, Math.max(16, Math.round(1000 / (window.__rgbFps || 30))));
  }
  // Wait ~100ms after DOMContentLoaded + onChanged so preset colors render before first LED sample
  setTimeout(sampleAndSend, 100);
});
})();
");
            return sb.ToString();
        }

        string BuildLayoutJsJson()
        {
            var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var list = new List<object>();
            foreach (var c in _orderedComps) list.Add(MakeCompJsObj(c));
            return js.Serialize(list);
        }

        static object MakeCompJsObj(LedComponent c)
        {
            return new
            {
                id = c.Id,
                name = c.Name,
                kind = c.Kind,
                w = c.Width,
                h = c.Height,
                leds = c.LedCount,
                coords = c.LocalCoords,
                x = c.X,
                y = c.Y,
                scale = c.Scale,
                rot = c.Rotation,
                flip = c.Flipped,
                enabled = c.Enabled
            };
        }

        static string FormatJsParamValue(EffectParam p)
        {
            var js = new JavaScriptSerializer();
            if (p.Type == "boolean")
                return (p.CurrentValue == "1" || p.CurrentValue.Equals("true", StringComparison.OrdinalIgnoreCase)) ? "1" : "0";
            if (p.Type == "number")
            {
                double d;
                return double.TryParse(p.CurrentValue, out d) ? d.ToString(System.Globalization.CultureInfo.InvariantCulture) : "0";
            }
            return js.Serialize(p.CurrentValue ?? "");
        }

        void PushParamToWebView(EffectParam p)
        {
            CacheCurrentEffectParams();
            ScheduleSaveSettings();
            if (!_webViewReady || _webView == null || _webView.CoreWebView2 == null) return;
            var js = new JavaScriptSerializer();
            string propJson = js.Serialize(p.Property);
            string valExpr = FormatJsParamValue(p);
            string code = string.Format("if (typeof window.__rgbSetProp === 'function') window.__rgbSetProp({0}, {1}); else {{ window[{0}] = {1}; if (typeof window['on' + {0} + 'Changed'] === 'function') window['on' + {0} + 'Changed'](); }}", propJson, valExpr);
            _webView.CoreWebView2.ExecuteScriptAsync(code);
        }

        void SwitchLeftTab(bool showPresets)
        {
            bool changed = (showPresets && _presetsViewPanel.Visibility != Visibility.Visible) ||
                           (!showPresets && _effectsViewPanel.Visibility != Visibility.Visible);
            _effectsViewPanel.Visibility = showPresets ? Visibility.Collapsed : Visibility.Visible;
            _presetsViewPanel.Visibility = showPresets ? Visibility.Visible : Visibility.Collapsed;
            _tabEffectsBtn.Background = showPresets ? MediaBrushes.Transparent : BrushTabActiveBg;
            _tabEffectsBtn.Foreground = showPresets ? BrushTextSecondary : BrushTextPrimary;
            _tabPresetsBtn.Background = showPresets ? BrushTabActiveBg : MediaBrushes.Transparent;
            _tabPresetsBtn.Foreground = showPresets ? BrushAccentCyan : BrushTextSecondary;
            if (IsLoaded && changed)
                ThemeManager.AnimateHorizontalEntrance(showPresets ? (UIElement)_presetsViewPanel : _effectsViewPanel, showPresets ? 10 : -10, 170);
        }

        void RefreshPresetListUi()
        {
            _tabPresetsBtn.Content = _presets.Items.Count > 0 ? ("我的预设 (" + _presets.Items.Count + ")") : "我的预设";
            _suppressUiEvents = true;
            _presetList.ItemsSource = null;
            _presetList.ItemsSource = _presets.Items;
            if (_activePreset != null) _presetList.SelectedItem = _activePreset;
            _suppressUiEvents = false;
            _presetEmptyText.Visibility = _presets.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_trayIcon != null) RebuildTrayMenu();
        }

        void RebuildTrayMenu()
        {
            if (_trayIcon == null) return;
            var menu = new WF.ContextMenuStrip();
            if (_presets.Items.Count > 0)
            {
                var presetMenu = new WF.ToolStripMenuItem("我的预设");
                foreach (var p in _presets.Items)
                {
                    var pCopy = p;
                    presetMenu.DropDownItems.Add(new WF.ToolStripMenuItem(pCopy.Name, null, (s, e) => Dispatcher.Invoke(() => ApplyPreset(pCopy))));
                }
                menu.Items.Add(presetMenu);
                menu.Items.Add(new WF.ToolStripSeparator());
            }
            if (_layoutPresets != null && _layoutPresets.Items.Count > 0)
            {
                var layoutMenu = new WF.ToolStripMenuItem("切换布局");
                foreach (var lp in _layoutPresets.Items)
                {
                    var lpCopy = lp;
                    var item = new WF.ToolStripMenuItem(lpCopy.Name, null, (s, e) => Dispatcher.Invoke(() => ApplyLayoutPreset(lpCopy, true)));
                    if (_activeLayoutPreset != null && string.Equals(_activeLayoutPreset.Id, lpCopy.Id, StringComparison.OrdinalIgnoreCase))
                        item.Checked = true;
                    layoutMenu.DropDownItems.Add(item);
                }
                menu.Items.Add(layoutMenu);
                menu.Items.Add(new WF.ToolStripSeparator());
            }
            menu.Items.Add(new WF.ToolStripMenuItem("打开主界面", null, (s, e) => Dispatcher.Invoke(RestoreFromTray)));
            menu.Items.Add(new WF.ToolStripMenuItem("一键关灯", null, (s, e) => Dispatcher.Invoke(() => SelectBuiltInEffect(true))));
            menu.Items.Add(new WF.ToolStripSeparator());
            menu.Items.Add(new WF.ToolStripMenuItem("退出", null, (s, e) => Dispatcher.Invoke(ExitApp)));
            _trayIcon.ContextMenuStrip = menu;
        }

        // =====================================================================
        // Named Layout Presets (layouts.json) — 1-click live canvas switching
        // =====================================================================
        void EnsureDefaultLayoutPreset()
        {
            if (_layoutPresets.Items.Count == 0 && _layout != null)
            {
                var def = new LayoutPreset
                {
                    Name = string.IsNullOrWhiteSpace(_layout.LayoutName) ? "默认布局" : _layout.LayoutName,
                    Items = CloneCurrentLayoutItems()
                };
                _layoutPresets.Items.Add(def);
                if (!_previewMode) _layoutPresets.Save(_layoutPresetsPath);
            }
            _activeLayoutPreset = _layoutPresets.FindById(_settings.ActiveLayoutPresetId);
            if (_activeLayoutPreset == null && _layoutPresets.Items.Count > 0)
                _activeLayoutPreset = _layoutPresets.Items[0];
            if (_activeLayoutPreset != null)
                _settings.ActiveLayoutPresetId = _activeLayoutPreset.Id;
        }

        List<LayoutItemDto> CloneCurrentLayoutItems()
        {
            var list = new List<LayoutItemDto>();
            if (_layout == null) return list;
            foreach (var c in _layout.Components)
            {
                list.Add(new LayoutItemDto
                {
                    Id = c.Id,
                    X = Math.Round(c.X, 1),
                    Y = Math.Round(c.Y, 1),
                    Scale = Math.Round(c.Scale, 2),
                    Rotation = Math.Round(c.Rotation, 1),
                    Flipped = c.Flipped
                });
            }
            return list;
        }

        void RefreshLayoutPresetListUi()
        {
            if (_layoutPresetBox == null) return;
            _suppressUiEvents = true;
            _layoutPresetBox.ItemsSource = null;
            _layoutPresetBox.ItemsSource = _layoutPresets.Items;
            if (_activeLayoutPreset != null && _layoutPresets.Items.Contains(_activeLayoutPreset))
                _layoutPresetBox.SelectedItem = _activeLayoutPreset;
            else if (_layoutPresets.Items.Count > 0)
                _layoutPresetBox.SelectedIndex = 0;
            _suppressUiEvents = false;
            if (_trayIcon != null) RebuildTrayMenu();
        }

        void RefreshPresetLayoutBindOptions(string preferredLayoutId)
        {
            if (_presetLayoutBindBox == null) return;
            var opts = new List<LayoutBindOption>();
            opts.Add(new LayoutBindOption { Id = "", Name = "", Label = "不切换布局（保持当前）" });
            LayoutBindOption match = opts[0];
            foreach (var lp in _layoutPresets.Items)
            {
                var opt = new LayoutBindOption { Id = lp.Id, Name = lp.Name, Label = lp.Name };
                opts.Add(opt);
                if (!string.IsNullOrEmpty(preferredLayoutId) &&
                    string.Equals(lp.Id, preferredLayoutId, StringComparison.OrdinalIgnoreCase))
                    match = opt;
            }
            _presetLayoutBindBox.ItemsSource = opts;
            _presetLayoutBindBox.SelectedItem = match;
        }

        void OpenSaveLayoutBar()
        {
            _layoutNameBox.Text = _activeLayoutPreset != null ? (_activeLayoutPreset.Name + " 副本") : "新布局";
            ThemeManager.AnimateReveal(_saveLayoutBar, -6, 160);
            _layoutNameBox.Focus();
            _layoutNameBox.SelectAll();
        }

        void ConfirmSaveLayoutPreset()
        {
            string name = (_layoutNameBox.Text ?? "").Trim();
            if (name.Length == 0) return;

            var existing = _layoutPresets.FindByName(name);
            var target = existing ?? new LayoutPreset { Name = name };
            target.Name = name;
            target.Items = CloneCurrentLayoutItems();
            if (existing == null) _layoutPresets.Items.Add(target);

            _activeLayoutPreset = target;
            _layout.LayoutName = target.Name;
            _settings.ActiveLayoutPresetId = target.Id;
            if (!_previewMode)
            {
                _layoutPresets.Save(_layoutPresetsPath);
                _layout.SaveLayoutOnly(_baseDir);
                SaveSettingsNow();
            }

            ThemeManager.AnimateCollapse(_saveLayoutBar, -6, 110);
            RefreshLayoutPresetListUi();
            _effectDescText.Text = (existing != null ? "已覆盖更新布局预设：" : "已保存新布局预设：") + target.Name;
        }

        void UpdateActiveLayoutPreset()
        {
            var sel = (_layoutPresetBox.SelectedItem as LayoutPreset) ?? _activeLayoutPreset;
            if (sel == null) { OpenSaveLayoutBar(); return; }
            sel.Items = CloneCurrentLayoutItems();
            _activeLayoutPreset = sel;
            _layout.LayoutName = sel.Name;
            _settings.ActiveLayoutPresetId = sel.Id;
            if (!_previewMode)
            {
                _layoutPresets.Save(_layoutPresetsPath);
                _layout.SaveLayoutOnly(_baseDir);
                SaveSettingsNow();
            }
            RefreshLayoutPresetListUi();
            _effectDescText.Text = "已将当前画布位置更新至布局预设：" + sel.Name;
        }

        void DeleteActiveLayoutPreset()
        {
            var sel = (_layoutPresetBox.SelectedItem as LayoutPreset) ?? _activeLayoutPreset;
            if (sel == null) return;
            if (_layoutPresets.Items.Count <= 1)
            {
                _effectDescText.Text = "至少需保留 1 个布局预设，无法删除最后一个。";
                return;
            }
            string deletedId = sel.Id;
            string deletedName = sel.Name;
            _layoutPresets.Items.Remove(sel);

            // Clear dangling layout bindings on effect presets
            bool presetsChanged = false;
            foreach (var p in _presets.Items)
            {
                if (string.Equals(p.LayoutPresetId, deletedId, StringComparison.OrdinalIgnoreCase))
                {
                    p.LayoutPresetId = "";
                    p.LayoutPresetName = "";
                    presetsChanged = true;
                }
            }
            if (presetsChanged && !_previewMode)
            {
                _presets.Save(_presetsPath);
                RefreshPresetListUi();
            }

            _activeLayoutPreset = _layoutPresets.Items.Count > 0 ? _layoutPresets.Items[0] : null;
            _settings.ActiveLayoutPresetId = _activeLayoutPreset != null ? _activeLayoutPreset.Id : "";
            if (!_previewMode)
            {
                _layoutPresets.Save(_layoutPresetsPath);
                SaveSettingsNow();
            }
            RefreshLayoutPresetListUi();
            if (_activeLayoutPreset != null) ApplyLayoutPreset(_activeLayoutPreset, false);
            _effectDescText.Text = "已删除布局预设：" + deletedName;
        }

        void ApplyLayoutPreset(LayoutPreset lp, bool updateDesc)
        {
            if (lp == null || _layout == null) return;
            var byId = new Dictionary<string, LayoutItemDto>(StringComparer.OrdinalIgnoreCase);
            if (lp.Items != null)
            {
                foreach (var it in lp.Items)
                    if (it != null && !string.IsNullOrEmpty(it.Id)) byId[it.Id] = it;
            }

            foreach (var c in _layout.Components)
            {
                LayoutItemDto dto;
                if (byId.TryGetValue(c.Id, out dto))
                {
                    c.X = dto.X;
                    c.Y = dto.Y;
                    c.Scale = dto.Scale > 0 ? dto.Scale : 1.0;
                    c.Rotation = dto.Rotation;
                    c.Flipped = dto.Flipped;
                }
            }

            _activeLayoutPreset = lp;
            _layout.LayoutName = lp.Name;
            _settings.ActiveLayoutPresetId = lp.Id;
            if (!_previewMode)
            {
                _layout.SaveLayoutOnly(_baseDir);
                ScheduleSaveSettings();
            }

            ClearSelectedComponent();
            if (_webViewReady && _webView != null && _webView.CoreWebView2 != null)
            {
                string json = BuildLayoutJsJson();
                _webView.CoreWebView2.ExecuteScriptAsync("window.__rgbReloadComps && window.__rgbReloadComps(" + json + ");");
            }

            _suppressUiEvents = true;
            if (_layoutPresetBox != null && _layoutPresets.Items.Contains(lp))
                _layoutPresetBox.SelectedItem = lp;
            _suppressUiEvents = false;
            if (_trayIcon != null) RebuildTrayMenu();

            if (updateDesc && _effectDescText != null)
                _effectDescText.Text = "已切换画布布局：" + lp.Name;
        }

        void OpenSavePresetBar()
        {
            if (_currentEffect == null) return;
            _presetNameBox.Text = _activePreset != null ? _activePreset.Name : _currentEffect.Name;
            string prefLayoutId = (_activePreset != null)
                ? (_activePreset.LayoutPresetId ?? "")
                : (_activeLayoutPreset != null ? _activeLayoutPreset.Id : "");
            RefreshPresetLayoutBindOptions(prefLayoutId);
            ThemeManager.AnimateReveal(_savePresetBar, -6, 160);
            _presetNameBox.Focus();
            _presetNameBox.SelectAll();
        }

        void ConfirmSavePreset()
        {
            if (_currentEffect == null) return;
            string name = (_presetNameBox.Text ?? "").Trim();
            if (name.Length == 0) return;

            var existing = _presets.FindByName(name);
            var target = existing ?? new EffectPreset { Name = name };
            CaptureCurrentIntoPreset(target, name);

            var bindOpt = _presetLayoutBindBox.SelectedItem as LayoutBindOption;
            if (bindOpt != null && !string.IsNullOrEmpty(bindOpt.Id))
            {
                target.LayoutPresetId = bindOpt.Id;
                target.LayoutPresetName = bindOpt.Name;
                // Keep active layout preset positions synced if saving against the active layout
                if (_activeLayoutPreset != null && string.Equals(_activeLayoutPreset.Id, bindOpt.Id, StringComparison.OrdinalIgnoreCase))
                {
                    _activeLayoutPreset.Items = CloneCurrentLayoutItems();
                    if (!_previewMode) _layoutPresets.Save(_layoutPresetsPath);
                }
            }
            else
            {
                target.LayoutPresetId = "";
                target.LayoutPresetName = "";
            }

            if (existing == null) _presets.Items.Add(target);

            _activePreset = target;
            _settings.LastPresetId = target.Id;
            _presets.Save(_presetsPath);
            SaveSettingsNow();

            ThemeManager.AnimateCollapse(_savePresetBar, -6, 110);
            RefreshPresetListUi();
            _effectTitleText.Text = "预设 · " + target.Name + "  (" + _currentEffect.Name + ")";
            _effectDescText.Text = (existing != null ? "已更新预设：" : "已保存预设：") + target.Name +
                (!string.IsNullOrEmpty(target.LayoutPresetName) ? ("（已绑定布局：" + target.LayoutPresetName + "）") : "");
        }

        void UpdateSelectedPreset()
        {
            var sel = _presetList.SelectedItem as EffectPreset;
            if (sel == null || _currentEffect == null) return;
            CaptureCurrentIntoPreset(sel, sel.Name);
            if (_activeLayoutPreset != null)
            {
                _activeLayoutPreset.Items = CloneCurrentLayoutItems();
                if (!_previewMode) _layoutPresets.Save(_layoutPresetsPath);
                if (!string.IsNullOrEmpty(sel.LayoutPresetId))
                {
                    sel.LayoutPresetId = _activeLayoutPreset.Id;
                    sel.LayoutPresetName = _activeLayoutPreset.Name;
                }
            }
            _activePreset = sel;
            _settings.LastPresetId = sel.Id;
            _presets.Save(_presetsPath);
            SaveSettingsNow();
            RefreshPresetListUi();
            _effectDescText.Text = "已用当前参数覆盖预设：" + sel.Name +
                (!string.IsNullOrEmpty(sel.LayoutPresetName) ? ("（同步更新布局：" + sel.LayoutPresetName + "）") : "");
        }

        void DeleteSelectedPreset()
        {
            var sel = _presetList.SelectedItem as EffectPreset;
            if (sel == null) return;
            _presets.Items.Remove(sel);
            if (_activePreset == sel)
            {
                _activePreset = null;
                _settings.LastPresetId = null;
            }
            _presets.Save(_presetsPath);
            SaveSettingsNow();
            RefreshPresetListUi();
            _effectDescText.Text = "已删除预设：" + sel.Name;
        }

        void CaptureCurrentIntoPreset(EffectPreset target, string name)
        {
            target.Name = name;
            target.EffectKey = _currentEffect.RelativeKey;
            target.EffectName = _currentEffect.Name;
            target.BrightnessPct = _brightnessPct;
            target.TargetFps = _targetFps;
            target.SolidColorHex = string.Format("#{0:X2}{1:X2}{2:X2}", _solidR, _solidG, _solidB);
            target.Params = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in _currentEffect.Params)
                target.Params[p.Property] = p.CurrentValue ?? p.DefaultValue ?? "";
        }

        void ApplyPreset(EffectPreset preset)
        {
            if (preset == null) return;
            var eff = EffectCatalog.FindByKeyOrName(_allEffects, preset.EffectKey, preset.EffectName);
            if (eff == null)
            {
                _effectDescText.Text = "未在当前灯效目录中找到预设对应的灯效：" + preset.EffectName;
                return;
            }

            // Switch bound canvas layout FIRST so both WebView2 and injected effects pick it up seamlessly
            LayoutPreset boundLayout = null;
            if (!string.IsNullOrEmpty(preset.LayoutPresetId) || !string.IsNullOrEmpty(preset.LayoutPresetName))
            {
                boundLayout = _layoutPresets.FindById(preset.LayoutPresetId)
                    ?? _layoutPresets.FindByName(preset.LayoutPresetName);
                if (boundLayout != null)
                    ApplyLayoutPreset(boundLayout, false);
            }

            // Apply preset params + global controls
            foreach (var p in eff.Params)
            {
                string val;
                p.CurrentValue = (preset.Params != null && preset.Params.TryGetValue(p.Property, out val)) ? val : p.DefaultValue;
            }

            _suppressUiEvents = true;
            _brightnessPct = Math.Max(0, Math.Min(100, preset.BrightnessPct));
            _brightSlider.Value = _brightnessPct;
            _brightValText.Text = _brightnessPct + "%";
            _targetFps = (preset.TargetFps == 15 || preset.TargetFps == 60) ? preset.TargetFps : 30;
            ParseHexToSolid(preset.SolidColorHex);
            _effectList.SelectedItem = (eff.IsBuiltInSolid || eff.IsBuiltInOff) ? null : eff;
            _presetList.SelectedItem = preset;
            _suppressUiEvents = false;

            _activePreset = preset;
            _settings.LastPresetId = preset.Id;
            _settings.LastEffectKey = eff.RelativeKey;
            _settings.LastEffectName = eff.Name;
            _settings.BrightnessPct = _brightnessPct;
            _settings.TargetFps = _targetFps;
            _settings.SolidColorHex = preset.SolidColorHex;
            CacheCurrentEffectParams(eff);
            ScheduleSaveSettings();

            SelectEffect(eff);
            if (boundLayout != null)
                _effectDescText.Text = string.Format("已切换预设「{0}」+ 布局「{1}」", preset.Name, boundLayout.Name);
        }

        void RestoreLastPlayback()
        {
            // 1. Try restoring last active preset
            if (!string.IsNullOrEmpty(_settings.LastPresetId))
            {
                var p = _presets.FindById(_settings.LastPresetId);
                if (p != null)
                {
                    ApplyPreset(p);
                    return;
                }
            }

            // 2. Try restoring last played effect + its cached params
            EffectItem target = EffectCatalog.FindByKeyOrName(_allEffects, _settings.LastEffectKey, _settings.LastEffectName);
            if (target == null)
            {
                target = _allEffects.Count > 2 ? _allEffects[2] : (_allEffects.Count > 0 ? _allEffects[0] : null);
            }
            if (target != null)
            {
                ApplyCachedParamsToEffect(target);
                _suppressUiEvents = true;
                _effectList.SelectedItem = target;
                _suppressUiEvents = false;
                SelectEffect(target);
                ScheduleSaveSettings();
            }
        }

        void ApplyCachedParamsToEffect(EffectItem item)
        {
            if (item == null || item.Params.Count == 0 || string.IsNullOrEmpty(item.RelativeKey)) return;
            Dictionary<string, string> saved;
            if (_settings.EffectParamsCache.TryGetValue(item.RelativeKey, out saved) && saved != null)
            {
                foreach (var p in item.Params)
                {
                    string v;
                    p.CurrentValue = saved.TryGetValue(p.Property, out v) ? v : p.DefaultValue;
                }
            }
            else
            {
                foreach (var p in item.Params) p.CurrentValue = p.DefaultValue;
            }
        }

        void CacheCurrentEffectParams(EffectItem item = null)
        {
            var eff = item ?? _currentEffect;
            if (eff == null || eff.Params.Count == 0 || string.IsNullOrEmpty(eff.RelativeKey)) return;
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in eff.Params) dict[p.Property] = p.CurrentValue ?? p.DefaultValue ?? "";
            _settings.EffectParamsCache[eff.RelativeKey] = dict;
        }

        void ParseHexToSolid(string hex)
        {
            try
            {
                string t = (hex ?? "").Trim().TrimStart('#');
                if (t.Length == 6)
                {
                    _solidR = Convert.ToByte(t.Substring(0, 2), 16);
                    _solidG = Convert.ToByte(t.Substring(2, 2), 16);
                    _solidB = Convert.ToByte(t.Substring(4, 2), 16);
                }
            }
            catch { }
        }

        void ScheduleSaveSettings()
        {
            if (_previewMode) return;
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        void SaveSettingsNow()
        {
            if (_previewMode) return;
            _settings.Save(_settingsPath);
        }

        void PushConfigToWebView()
        {
            if (!_webViewReady || _webView == null || _webView.CoreWebView2 == null) return;
            string code = string.Format("window.__rgbBrightness = {0}; window.__rgbRenderFps = {1}; window.__rgbFps = {2}; window.__rgbShowOverlay = {3};",
                _brightnessPct, _renderFps, _targetFps, _showOverlay ? "true" : "false");
            _webView.CoreWebView2.ExecuteScriptAsync(code);
        }

        void ReimportLayout()
        {
            var conflicts = ChassisLayout.FindExistingRegistryModelConflicts(_baseDir);
            ModelConflictPolicy policy = ModelConflictPolicy.OverwriteExisting;

            if (conflicts.Count > 0)
            {
                var chosen = PromptModelConflictDialog(conflicts);
                if (!chosen.HasValue) return;
                policy = chosen.Value;
            }

            int exportedModels;
            var imported = ChassisLayout.ImportFromSignalRgbRegistry(_baseDir, policy, out exportedModels);
            if (imported.Components.Count > 0)
            {
                _layout = imported;
                if (_deviceMgr != null) _deviceMgr.SyncFixedGeometryComponents(_layout);
                _layout.SaveToDir(_baseDir);
                ClearSelectedComponent();
                RebuildChannelOrdering();
                RebuildDevicePills();
                UpdateStatusIndicators();
                if (_currentEffect != null) SelectEffect(_currentEffect);
                string policyText = policy == ModelConflictPolicy.SaveAsNewFile
                    ? "（同名模型已另存为新文件）"
                    : (policy == ModelConflictPolicy.KeepExistingFile ? "（已复用原有本地模型）" : "（同名模型已覆盖更新）");
                _effectDescText.Text = string.Format("已从 SignalRGB 导入 {0} 个设备 · {1} 份组件模型 {2}",
                    _layout.Components.Count, exportedModels, policyText);
            }
            else
            {
                ThemeManager.ShowFluentAlert(this, "从 SignalRGB 导入", "未在当前系统注册表中找到 SignalRGB 布局配置。");
            }
        }

        ModelConflictPolicy? PromptModelConflictDialog(List<string> conflictFiles)
        {
            var dlg = new Window
            {
                Owner = this,
                Icon = this.Icon,
                Title = "检测到同名组件模型文件",
                Width = 440,
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                FontFamily = this.FontFamily
            };
            ThemeManager.InstallResources(dlg);
            dlg.SetResourceReference(BackgroundProperty, "WindowFallbackBgBrush");
            dlg.SourceInitialized += (s, e) => ThemeManager.ApplyBackdropToWindow(dlg);

            ModelConflictPolicy? chosen = null;
            var sp = new StackPanel { Margin = new Thickness(18, 14, 18, 16) };

            var intro = new TextBlock
            {
                Text = "本地 Components 目录中已存在以下同名 .json 模型文件：",
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            };
            intro.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            sp.Children.Add(intro);

            var listCard = new Border
            {
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 10)
            };
            listCard.SetResourceReference(Border.BackgroundProperty, "SubTileBgBrush");
            listCard.SetResourceReference(Border.BorderBrushProperty, "SubTileBorderBrush");
            var sb = new StringBuilder();
            int showCount = Math.Min(8, conflictFiles.Count);
            for (int i = 0; i < showCount; i++)
                sb.Append("• ").AppendLine(conflictFiles[i]);
            if (conflictFiles.Count > showCount)
                sb.AppendFormat("… 以及其余 {0} 个文件", conflictFiles.Count - showCount);
            var listTb = new TextBlock { Text = sb.ToString().TrimEnd(), FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
            listTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            listCard.Child = listTb;
            sp.Children.Add(listCard);

            var hint = new TextBlock
            {
                Text = "请选择本次导入的处理方式：",
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 10)
            };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            sp.Children.Add(hint);

            var btnRow = new Grid();
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var overwriteBtn = new Button
            {
                Style = (Style)dlg.FindResource("FluentSubtleButtonStyle"),
                Content = "覆盖原文件",
                Height = 30,
                FontWeight = FontWeights.SemiBold,
                ToolTip = "用注册表中的模型数据覆盖同名 .json 文件"
            };
            overwriteBtn.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
            overwriteBtn.Click += (s, e) => { chosen = ModelConflictPolicy.OverwriteExisting; dlg.DialogResult = true; };
            Grid.SetColumn(overwriteBtn, 0);
            btnRow.Children.Add(overwriteBtn);

            var saveNewBtn = new Button
            {
                Style = (Style)dlg.FindResource("FluentSubtleButtonStyle"),
                Content = "保存到新文件",
                Height = 30,
                ToolTip = "保留原文件，将本次导入的模型另存为 *_2.json"
            };
            saveNewBtn.Click += (s, e) => { chosen = ModelConflictPolicy.SaveAsNewFile; dlg.DialogResult = true; };
            Grid.SetColumn(saveNewBtn, 2);
            btnRow.Children.Add(saveNewBtn);

            var keepBtn = new Button
            {
                Style = (Style)dlg.FindResource("FluentSubtleButtonStyle"),
                Content = "复用原文件",
                Height = 30,
                ToolTip = "不修改已有 .json 文件（保留你手改过的灯珠坐标）"
            };
            keepBtn.Click += (s, e) => { chosen = ModelConflictPolicy.KeepExistingFile; dlg.DialogResult = true; };
            Grid.SetColumn(keepBtn, 4);
            btnRow.Children.Add(keepBtn);

            var cancelBtn = new Button
            {
                Style = (Style)dlg.FindResource("FluentSubtleButtonStyle"),
                Content = "取消",
                Height = 30,
                Padding = new Thickness(12, 0, 12, 0)
            };
            cancelBtn.Click += (s, e) => { dlg.DialogResult = false; };
            Grid.SetColumn(cancelBtn, 6);
            btnRow.Children.Add(cancelBtn);

            sp.Children.Add(btnRow);
            dlg.Content = sp;
            dlg.KeyDown += (s, e) => { if (e.Key == Key.Escape) dlg.DialogResult = false; };

            return dlg.ShowDialog() == true ? chosen : null;
        }

        void ExportPortableConfig()
        {
            using (var dlg = new WF.SaveFileDialog())
            {
                dlg.Title = "导出 RgbLite 设备布局配置";
                dlg.Filter = "RgbLite 配置文件 (*.rgblite.json)|*.rgblite.json|JSON 文件 (*.json)|*.json";
                dlg.FileName = "RgbLite_Layout_" + DateTime.Now.ToString("yyyyMMdd") + ".rgblite.json";
                if (dlg.ShowDialog() == WF.DialogResult.OK)
                {
                    try
                    {
                        RgbPortableConfig.ExportToFile(dlg.FileName, _baseDir, _layout, _presets.Items, _layoutPresets.Items);
                        _effectDescText.Text = string.Format("已导出配置（{0} 个设备 + 组件模型，{1} 个预设，{2} 套布局）至：{3}",
                            _layout.Components.Count, _presets.Items.Count, _layoutPresets.Items.Count, IOPath.GetFileName(dlg.FileName));
                    }
                    catch (Exception ex)
                    {
                        ThemeManager.ShowFluentAlert(this, "导出配置失败", "导出失败：" + ex.Message);
                    }
                }
            }
        }

        void ImportPortableConfig()
        {
            using (var dlg = new WF.OpenFileDialog())
            {
                dlg.Title = "导入 RgbLite 设备布局配置";
                dlg.Filter = "RgbLite 配置文件 (*.rgblite.json;*.json)|*.rgblite.json;*.json|所有文件 (*.*)|*.*";
                if (dlg.ShowDialog() == WF.DialogResult.OK)
                {
                    ChassisLayout loaded;
                    List<EffectPreset> presets;
                    List<LayoutPreset> layoutPresets;
                    string err;
                    if (!RgbPortableConfig.ImportFromFile(dlg.FileName, _baseDir, out loaded, out presets, out layoutPresets, out err))
                    {
                        ThemeManager.ShowFluentAlert(this, "导入配置失败", err);
                        return;
                    }

                    _layout = loaded;
                    if (_deviceMgr != null) _deviceMgr.SyncFixedGeometryComponents(_layout);
                    _layout.SaveToDir(_baseDir);
                    int importedLayouts = 0;
                    if (layoutPresets != null && layoutPresets.Count > 0)
                    {
                        foreach (var lp in layoutPresets)
                        {
                            if (lp == null || string.IsNullOrWhiteSpace(lp.Name)) continue;
                            var exLp = _layoutPresets.FindByName(lp.Name);
                            if (exLp != null) _layoutPresets.Items.Remove(exLp);
                            _layoutPresets.Items.Add(lp);
                            importedLayouts++;
                        }
                        if (importedLayouts > 0)
                        {
                            _layoutPresets.Save(_layoutPresetsPath);
                            RefreshLayoutPresetListUi();
                        }
                    }
                    int importedPresets = 0;
                    if (presets != null && presets.Count > 0)
                    {
                        foreach (var p in presets)
                        {
                            if (p == null || string.IsNullOrWhiteSpace(p.Name)) continue;
                            var ex = _presets.FindByName(p.Name);
                            if (ex != null) _presets.Items.Remove(ex);
                            _presets.Items.Add(p);
                            importedPresets++;
                        }
                        if (importedPresets > 0)
                        {
                            _presets.Save(_presetsPath);
                            RefreshPresetListUi();
                        }
                    }
                    ClearSelectedComponent();
                    RebuildChannelOrdering();
                    RebuildDevicePills();
                    UpdateStatusIndicators();
                    if (_currentEffect != null) SelectEffect(_currentEffect);
                    _effectDescText.Text = string.Format("已导入配置：{0} 个设备（已同步恢复 Components\\ 模型与布局）{1}{2}",
                        _layout.Components.Count,
                        importedPresets > 0 ? (" + " + importedPresets + " 个预设") : "",
                        importedLayouts > 0 ? (" + " + importedLayouts + " 套布局") : "");
                }
            }
        }

        void RebuildDevicePills()
        {
            UpdateDeviceSummaryPill();
        }

        void UpdateDeviceSummaryPill()
        {
            if (_deviceSummaryText == null || _deviceSummaryDot == null) return;

            if (_previewMode)
            {
                _deviceSummaryDot.Background = BrushGreen;
                _deviceSummaryText.Text = "2 台设备在线 · 196 灯 ▸";
                _deviceSummaryPill.ToolTip = "预览模式\n● YICO 180灯\n● 内存 16灯\n\n点击打开设备管理";
                if (_sidebarDevBtn != null) _sidebarDevBtn.Content = "设备管理 (2)";
                return;
            }

            var devs = _deviceMgr != null ? _deviceMgr.Devices : new List<IRgbDevice>();
            if (devs.Count == 0)
            {
                _deviceSummaryDot.Background = BrushAmber;
                _deviceSummaryText.Text = "未加载硬件插件 ▸";
                _deviceSummaryPill.ToolTip = "Plugins 目录为空或未加载驱动插件，点击打开设备管理";
                if (_sidebarDevBtn != null) _sidebarDevBtn.Content = "设备管理";
                return;
            }

            devs.Sort((a, b) =>
            {
                int pa = a.Kind == "yico" ? 0 : (a.Kind == "ram" ? 1 : 2);
                int pb = b.Kind == "yico" ? 0 : (b.Kind == "ram" ? 1 : 2);
                int cmp = pa.CompareTo(pb);
                return cmp != 0 ? cmp : string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
            });

            int online = 0;
            int totalLeds = 0;
            if (_layout != null && _layout.Components != null)
            {
                foreach (var c in _layout.Components)
                {
                    if (c != null && c.Enabled) totalLeds += c.LedCount;
                }
            }

            var tip = new StringBuilder();
            foreach (var dev in devs)
            {
                if (dev.IsConnected) online++;
                string status = (dev.Kind == "yico" && dev.IsConnected)
                    ? ("YICO " + _yicoTotalLeds + "灯")
                    : (dev.StatusText ?? dev.DisplayName);
                tip.Append(dev.IsConnected ? "● " : "○ ");
                tip.AppendLine(status);
            }
            tip.AppendLine();
            tip.Append("点击打开设备管理");

            _deviceSummaryDot.Background = online == devs.Count ? BrushGreen : (online > 0 ? BrushAmber : BrushRed);
            _deviceSummaryText.Text = string.Format("{0}/{1} 设备在线 · {2} 灯 ▸", online, devs.Count, totalLeds);
            _deviceSummaryPill.ToolTip = tip.ToString();
            if (_sidebarDevBtn != null)
                _sidebarDevBtn.Content = string.Format("设备管理 ({0}/{1})", online, devs.Count);
        }

        void UpdateStatusIndicators()
        {
            long now = Stopwatch.GetTimestamp();
            double sec = (now - _fpsLastTicks) / (double)Stopwatch.Frequency;
            if (sec >= 0.5)
            {
                int cnt = Interlocked.Exchange(ref _frameCounter, 0);
                _measuredFps = (int)Math.Round(cnt / sec);
                _fpsLastTicks = now;
            }

            if (!_inTray && IsVisible)
            {
                UpdateDeviceSummaryPill();
                _fpsMemText.Text = string.Format("320×200 · {0} FPS", _measuredFps);
            }
            if (_trayIcon != null)
            {
                string effName = _currentEffect != null ? _currentEffect.Name : "RgbLite";
                string tip = (_currentEffect != null && (_currentEffect.IsBuiltInSolid || _currentEffect.IsBuiltInOff))
                    ? ("RgbLite · " + effName)
                    : string.Format("RgbLite · {0} ({1} FPS)", effName, _measuredFps);
                if (tip.Length > 63) tip = tip.Substring(0, 63);
                _trayIcon.Text = tip;
            }
        }

        void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category != UserPreferenceCategory.General &&
                e.Category != UserPreferenceCategory.Color &&
                e.Category != UserPreferenceCategory.VisualStyle)
                return;

            Dispatcher.BeginInvoke(new Action(() =>
            {
                ThemeManager.RefreshFromSystem();
                SyncThemeBrushes();
                ThemeManager.UpdateWindowTheme(this);
                if (_webViewReady && _webView != null && _webView.CoreWebView2 != null)
                {
                    string hex = string.Format("#{0:X2}{1:X2}{2:X2}",
                        ThemeManager.AccentColor.R, ThemeManager.AccentColor.G, ThemeManager.AccentColor.B);
                    _webView.CoreWebView2.ExecuteScriptAsync("window.__rgbAccent = '" + hex + "';");
                }
            }));
        }

        static bool TryParseHexColor(string hex, out byte r, out byte g, out byte b)
        {
            r = 0xFF; g = 0x18; b = 0x00;
            if (string.IsNullOrWhiteSpace(hex)) return false;
            string s = hex.Trim().TrimStart('#');
            if (s.Length != 6) return false;
            try
            {
                r = Convert.ToByte(s.Substring(0, 2), 16);
                g = Convert.ToByte(s.Substring(2, 2), 16);
                b = Convert.ToByte(s.Substring(4, 2), 16);
                return true;
            }
            catch { return false; }
        }

        void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (_deviceMgr == null) return;
            if (e.Mode == PowerModes.Suspend)
            {
                _suspended = true;
                byte rr, rg, rb;
                TryParseHexColor(_settings != null ? _settings.RamExitSolidHex : null, out rr, out rg, out rb);
                bool keepLit = _settings != null && _settings.RamKeepLitOnSleep;
                bool useSolid = _settings != null && _settings.RamExitSolidEnabled;
                _deviceMgr.OnSuspend(_layout, keepLit, useSolid, rr, rg, rb);
            }
            else if (e.Mode == PowerModes.Resume)
            {
                _deviceMgr.OnResume();
                _suspended = false;
            }
        }

        void ReloadEffectsCatalog(bool showFeedback)
        {
            string prevKey = _currentEffect != null ? _currentEffect.RelativeKey : null;
            _allEffects = EffectCatalog.Scan(_effectsRoot);
            if (_searchPlaceholder != null)
                _searchPlaceholder.Text = string.Format("搜索 {0} 个灯效...", Math.Max(0, _allEffects.Count - 2));

            _suppressUiEvents = true;
            FilterEffects();
            if (!string.IsNullOrEmpty(prevKey))
            {
                var same = EffectCatalog.FindByKeyOrName(_allEffects, prevKey, null);
                if (same != null)
                {
                    ApplyCachedParamsToEffect(same);
                    _currentEffect = same;
                    _effectList.SelectedItem = same;
                }
            }
            _suppressUiEvents = false;

            if (showFeedback)
            {
                _effectDescText.Text = string.Format("已刷新灯效库：{0} 个本地特效（{1}）",
                    Math.Max(0, _allEffects.Count - 2), _effectsRoot);
            }
        }

        void ChangeEffectsFolder(string newDir)
        {
            if (string.IsNullOrWhiteSpace(newDir)) return;
            _effectsRoot = RgbAppSettings.ResolveEffectsFolder(newDir);
            if (string.Equals(_effectsRoot, RgbAppSettings.DefaultEffectsFolder, StringComparison.OrdinalIgnoreCase))
            {
                try { if (!Directory.Exists(_effectsRoot)) Directory.CreateDirectory(_effectsRoot); } catch { }
            }
            _settings.EffectsFolder = RgbAppSettings.ToStoredEffectsFolder(_effectsRoot);
            SaveSettingsNow();
            ApplyVirtualHostMapping();
            ReloadEffectsCatalog(true);
        }

        void OpenDeviceManagerDialog()
        {
            var dlg = new DeviceManagerWindow(
                this,
                _layout,
                _deviceMgr,
                _settings,
                _baseDir,
                OnDeviceLayoutEdited,
                ch =>
                {
                    _seekChannel = ch;
                    _frameSignal.Set();
                    if (ch == 0 && _currentEffect != null && (_currentEffect.IsBuiltInSolid || _currentEffect.IsBuiltInOff))
                        SendSolidOrOffNow();
                },
                () =>
                {
                    if (_deviceMgr != null)
                    {
                        _deviceMgr.LoadPlugins(_pluginsDir, _baseDir);
                        if (_deviceMgr.SyncFixedGeometryComponents(_layout))
                            _layout.SaveToDir(_baseDir);
                        RebuildChannelOrdering();
                        RebuildDevicePills();
                        UpdateStatusIndicators();
                        if (_webViewReady && _webView != null && _webView.CoreWebView2 != null)
                            _webView.CoreWebView2.ExecuteScriptAsync("window.__rgbReloadComps && window.__rgbReloadComps(" + BuildLayoutJsJson() + ");");
                    }
                });
            dlg.ShowDialog();
            SaveSettingsNow();
        }

        void OnDeviceLayoutEdited()
        {
            _layout.SaveToDir(_baseDir);
            RebuildChannelOrdering();
            RebuildDevicePills();
            UpdateStatusIndicators();

            if (_selectedComp != null && (!_layout.Components.Contains(_selectedComp) || !_selectedComp.Enabled))
                ClearSelectedComponent();

            if (_webViewReady && _webView != null && _webView.CoreWebView2 != null)
            {
                string json = BuildLayoutJsJson();
                _webView.CoreWebView2.ExecuteScriptAsync("window.__rgbReloadComps && window.__rgbReloadComps(" + json + ");");
            }
            if (_currentEffect != null && (_currentEffect.IsBuiltInSolid || _currentEffect.IsBuiltInOff))
            {
                SendSolidOrOffNow();
            }
        }

        void OpenSettingsDialog()
        {
            double maxH = Math.Min(720.0, Math.Max(540.0, SystemParameters.WorkArea.Height * 0.88));
            var dlg = new Window
            {
                Owner = this,
                Title = "RgbLite 设置",
                Icon = this.Icon,
                Width = 560,
                SizeToContent = SizeToContent.Height,
                MaxHeight = maxH,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                FontFamily = this.FontFamily
            };
            ThemeManager.InstallResources(dlg);
            dlg.SetResourceReference(Window.BackgroundProperty, "WindowFallbackBgBrush");
            dlg.SourceInitialized += (s, e) => ThemeManager.ApplyBackdropToWindow(dlg);
            dlg.KeyDown += (s, e) => { if (e.Key == Key.Escape) dlg.Close(); };

            var root = new StackPanel { Margin = new Thickness(18, 12, 18, 18) };

            Func<string, bool, TextBlock> makeSecHdr = (title, first) => new TextBlock
            {
                Text = title,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushTextSecondary,
                Margin = new Thickness(2, first ? 0 : 14, 0, 6)
            };

            Func<Border> makeGroupCard = () => new Border
            {
                Background = BrushCardBg,
                BorderBrush = BrushCardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(0)
            };

            Func<Border> makeRowDivider = () => new Border
            {
                Height = 1,
                Background = BrushDivider,
                Margin = new Thickness(14, 0, 14, 0)
            };

            Func<string, TextBlock, UIElement, Grid> makeRow = (title, subTb, rightCtrl) =>
            {
                var g = new Grid { Margin = new Thickness(14, 10, 14, 10) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
                left.Children.Add(new TextBlock { Text = title, FontSize = 13, Foreground = BrushTextPrimary });
                if (subTb != null) left.Children.Add(subTb);
                g.Children.Add(left);
                Grid.SetColumn(rightCtrl, 1);
                g.Children.Add(rightCtrl);
                return g;
            };

            // =================================================================
            // Section 1: Startup & Tray (Win11 SettingsCard / macOS Grouped List)
            // =================================================================
            root.Children.Add(makeSecHdr("启动与后台运行", true));
            var startupCard = makeGroupCard();
            var stStack = new StackPanel();

            bool autoStartNow = RgbAutoStartManager.IsEnabled();
            var autoSub = new TextBlock
            {
                Text = autoStartNow
                    ? "已通过 Windows 计划任务启用免 UAC 开机自启"
                    : "登录 Windows 时以管理员权限无弹窗启动并自动亮灯",
                FontSize = 11.5,
                Foreground = BrushTextSecondary,
                Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            var autoToggle = new CheckBox
            {
                Style = (Style)dlg.FindResource("FluentToggleStyle"),
                IsChecked = autoStartNow,
                VerticalAlignment = VerticalAlignment.Center
            };
            stStack.Children.Add(makeRow("开机自启动", autoSub, autoToggle));
            stStack.Children.Add(makeRowDivider());

            var silentSub = new TextBlock
            {
                Text = "启动时不弹出主窗口，后台自动恢复上次预设与灯效",
                FontSize = 11.5,
                Foreground = BrushTextSecondary,
                Margin = new Thickness(0, 2, 0, 0)
            };
            var silentToggle = new CheckBox
            {
                Style = (Style)dlg.FindResource("FluentToggleStyle"),
                IsChecked = _settings.SilentStart,
                VerticalAlignment = VerticalAlignment.Center
            };
            stStack.Children.Add(makeRow("静默启动到托盘", silentSub, silentToggle));

            Action applyStartupSettings = () =>
            {
                bool enAuto = autoToggle.IsChecked == true;
                bool enSilent = silentToggle.IsChecked == true;
                _settings.SilentStart = enSilent;
                SaveSettingsNow();

                string err;
                string exePath = Process.GetCurrentProcess().MainModule.FileName;
                if (RgbAutoStartManager.SetEnabled(enAuto, exePath, enSilent, out err))
                {
                    autoSub.Foreground = BrushTextSecondary;
                    autoSub.Text = enAuto
                        ? (enSilent ? "已启用免 UAC 开机自启（静默后台亮灯）" : "已启用免 UAC 开机自启（登录后显示窗口）")
                        : "登录 Windows 时以管理员权限无弹窗启动并自动亮灯";
                }
                else
                {
                    autoSub.Foreground = BrushRed;
                    autoSub.Text = err ?? "更新开机自启动失败";
                }
            };
            autoToggle.Click += (s, e) => applyStartupSettings();
            silentToggle.Click += (s, e) =>
            {
                _settings.SilentStart = silentToggle.IsChecked == true;
                SaveSettingsNow();
                if (autoToggle.IsChecked == true) applyStartupSettings();
            };

            startupCard.Child = stStack;
            root.Children.Add(startupCard);

            // =================================================================
            // Section 2: Performance & Sync (1 control per row, cleanly divided)
            // =================================================================
            root.Children.Add(makeSecHdr("性能与同步", false));
            var perfCard = makeGroupCard();
            var perfStack = new StackPanel();

            var dlgRenderFps = new ComboBox
            {
                Style = (Style)dlg.FindResource("FluentComboBoxStyle"),
                Width = 92,
                Height = 28,
                ItemsSource = new object[] { "15 FPS", "30 FPS", "60 FPS" },
                SelectedIndex = _renderFps == 15 ? 0 : (_renderFps == 60 ? 2 : 1),
                VerticalAlignment = VerticalAlignment.Center
            };
            dlgRenderFps.SelectionChanged += (s, e) =>
            {
                int[] fpsArr = new int[] { 15, 30, 60 };
                if (dlgRenderFps.SelectedIndex >= 0)
                {
                    _renderFps = fpsArr[dlgRenderFps.SelectedIndex];
                    _settings.RenderFps = _renderFps;
                    PushConfigToWebView();
                    SaveSettingsNow();
                }
            };
            perfStack.Children.Add(makeRow(
                "灯效渲染帧率",
                new TextBlock { Text = "HTML 特效画面的渲染频率，默认 30 FPS 兼顾流畅与低占用", FontSize = 11.5, Foreground = BrushTextSecondary, Margin = new Thickness(0, 2, 0, 0) },
                dlgRenderFps));
            perfStack.Children.Add(makeRowDivider());

            var dlgSendFps = new ComboBox
            {
                Style = (Style)dlg.FindResource("FluentComboBoxStyle"),
                Width = 92,
                Height = 28,
                ItemsSource = new object[] { "15 FPS", "30 FPS", "60 FPS" },
                SelectedIndex = _targetFps == 15 ? 0 : (_targetFps == 60 ? 2 : 1),
                VerticalAlignment = VerticalAlignment.Center
            };
            dlgSendFps.SelectionChanged += (s, e) =>
            {
                int[] fpsArr = new int[] { 15, 30, 60 };
                if (dlgSendFps.SelectedIndex >= 0)
                {
                    _targetFps = fpsArr[dlgSendFps.SelectedIndex];
                    _settings.TargetFps = _targetFps;
                    PushConfigToWebView();
                    SaveSettingsNow();
                }
            };
            perfStack.Children.Add(makeRow(
                "硬件发包帧率",
                new TextBlock { Text = "发送给灯控、键盘与外设的硬件采样同步频率", FontSize = 11.5, Foreground = BrushTextSecondary, Margin = new Thickness(0, 2, 0, 0) },
                dlgSendFps));
            perfStack.Children.Add(makeRowDivider());

            var dlgRamToggle = new CheckBox
            {
                Style = (Style)dlg.FindResource("FluentToggleStyle"),
                IsChecked = _ramSyncEnabled,
                VerticalAlignment = VerticalAlignment.Center
            };
            dlgRamToggle.Checked += (s, e) => { _ramSyncEnabled = true; _settings.RamSyncEnabled = true; SaveSettingsNow(); };
            dlgRamToggle.Unchecked += (s, e) => { _ramSyncEnabled = false; _settings.RamSyncEnabled = false; SaveSettingsNow(); };
            perfStack.Children.Add(makeRow(
                "同步内存条灯光",
                new TextBlock { Text = "关闭后将暂停通过 SMBus 向 DDR5 内存条推送实时灯效", FontSize = 11.5, Foreground = BrushTextSecondary, Margin = new Thickness(0, 2, 0, 0) },
                dlgRamToggle));

            perfCard.Child = perfStack;
            root.Children.Add(perfCard);

            // =================================================================
            // Section 3: Files & Extensions (honest non-editable path rows, compact 1-screen fit)
            // =================================================================
            root.Children.Add(makeSecHdr("目录与扩展", false));
            var extCard = makeGroupCard();
            var extStack = new StackPanel();

            var pathSub = new TextBlock
            {
                Text = _effectsRoot,
                ToolTip = _effectsRoot + "\n放入新的 SignalRGB HTML 灯效后，点击主界面灯效库「刷新」即可加载",
                FontSize = 11.5,
                Foreground = BrushTextSecondary,
                Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            var fldBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var browseBtn = new Button
            {
                Style = (Style)dlg.FindResource("FluentSubtleButtonStyle"),
                Content = "更改…",
                Height = 26,
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(0, 0, 4, 0)
            };
            var openFldBtn = new Button
            {
                Style = (Style)dlg.FindResource("FluentGhostButtonStyle"),
                Content = "打开",
                Height = 26,
                Padding = new Thickness(8, 0, 8, 0),
                Margin = new Thickness(0, 0, 2, 0)
            };
            var resetFldBtn = new Button
            {
                Style = (Style)dlg.FindResource("FluentGhostButtonStyle"),
                Content = "恢复默认",
                Height = 26,
                Padding = new Thickness(8, 0, 8, 0),
                IsEnabled = !string.Equals(_effectsRoot, RgbAppSettings.DefaultEffectsFolder, StringComparison.OrdinalIgnoreCase)
            };
            browseBtn.Click += (s, e) =>
            {
                using (var fbd = new WF.FolderBrowserDialog())
                {
                    fbd.Description = "选择灯效 (.html) 加载文件夹";
                    if (Directory.Exists(_effectsRoot)) fbd.SelectedPath = _effectsRoot;
                    if (fbd.ShowDialog() == WF.DialogResult.OK && !string.IsNullOrWhiteSpace(fbd.SelectedPath))
                    {
                        ChangeEffectsFolder(fbd.SelectedPath);
                        pathSub.Text = _effectsRoot;
                        pathSub.ToolTip = _effectsRoot;
                        resetFldBtn.IsEnabled = !string.Equals(_effectsRoot, RgbAppSettings.DefaultEffectsFolder, StringComparison.OrdinalIgnoreCase);
                    }
                }
            };
            openFldBtn.Click += (s, e) =>
            {
                try
                {
                    if (!Directory.Exists(_effectsRoot)) Directory.CreateDirectory(_effectsRoot);
                    Process.Start("explorer.exe", _effectsRoot);
                }
                catch { }
            };
            resetFldBtn.Click += (s, e) =>
            {
                ChangeEffectsFolder(RgbAppSettings.DefaultEffectsFolder);
                pathSub.Text = _effectsRoot;
                pathSub.ToolTip = _effectsRoot;
                resetFldBtn.IsEnabled = false;
            };
            fldBtns.Children.Add(browseBtn);
            fldBtns.Children.Add(openFldBtn);
            fldBtns.Children.Add(resetFldBtn);
            extStack.Children.Add(makeRow("灯效加载目录", pathSub, fldBtns));
            extStack.Children.Add(makeRowDivider());

            var plugInfoText = new TextBlock
            {
                FontSize = 11.5,
                Foreground = BrushTextSecondary,
                Margin = new Thickness(0, 2, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            Action refreshPluginSummary = () =>
            {
                var errs = new List<string>();
                int loaded = _deviceMgr != null ? _deviceMgr.LoadedCount : 0;
                if (_deviceMgr != null)
                {
                    foreach (string note in _deviceMgr.PluginNotes)
                    {
                        if (note.StartsWith("[失败]") || note.StartsWith("[异常]"))
                            errs.Add(note);
                    }
                }
                plugInfoText.Text = errs.Count > 0
                    ? ("部分插件加载失败：" + string.Join("；", errs))
                    : string.Format("已加载 {0} 个硬件驱动插件 · 放入 Plugins\\*.cs 后扫描生效", loaded);
                plugInfoText.Foreground = errs.Count > 0 ? BrushRed : BrushTextSecondary;
            };
            refreshPluginSummary();

            var plugBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var rescanPlugBtn = new Button
            {
                Style = (Style)dlg.FindResource("FluentSubtleButtonStyle"),
                Content = "重新扫描",
                Height = 26,
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(0, 0, 4, 0)
            };
            rescanPlugBtn.Click += (s, e) =>
            {
                if (_deviceMgr != null) _deviceMgr.LoadPlugins(_pluginsDir, _baseDir);
                RebuildDevicePills();
                refreshPluginSummary();
            };
            var openPlugBtn = new Button
            {
                Style = (Style)dlg.FindResource("FluentGhostButtonStyle"),
                Content = "打开目录",
                Height = 26,
                Padding = new Thickness(8, 0, 8, 0)
            };
            openPlugBtn.Click += (s, e) =>
            {
                try
                {
                    Directory.CreateDirectory(_pluginsDir);
                    Process.Start("explorer.exe", _pluginsDir);
                }
                catch { }
            };
            plugBtns.Children.Add(rescanPlugBtn);
            plugBtns.Children.Add(openPlugBtn);
            extStack.Children.Add(makeRow("硬件驱动插件", plugInfoText, plugBtns));

            extCard.Child = extStack;
            root.Children.Add(extCard);

            dlg.Content = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = root
            };
            dlg.ShowDialog();
        }

        void CenterWindowOnPrimaryScreen()
        {
            double sw = SystemParameters.WorkArea.Width;
            double sh = SystemParameters.WorkArea.Height;
            Left = Math.Max(0, SystemParameters.WorkArea.Left + (sw - Width) / 2.0);
            Top = Math.Max(0, SystemParameters.WorkArea.Top + (sh - Height) / 2.0);
        }

        System.Drawing.Icon LoadTrayIcon()
        {
            try
            {
                string icoPath = IOPath.Combine(_baseDir, "rgblite.ico");
                if (File.Exists(icoPath)) return new System.Drawing.Icon(icoPath);
                string exePath = Process.GetCurrentProcess().MainModule.FileName;
                var ext = System.Drawing.Icon.ExtractAssociatedIcon(exePath);
                if (ext != null) return ext;
            }
            catch { }
            return SystemIcons.Application;
        }

        ImageSource LoadWindowIcon()
        {
            string icoPath = IOPath.Combine(_baseDir, "rgblite.ico");
            if (File.Exists(icoPath))
            {
                var uri = new Uri(icoPath, UriKind.Absolute);
                return BitmapFrame.Create(uri);
            }
            using (var ico = LoadTrayIcon())
            {
                return Imaging.CreateBitmapSourceFromHIcon(ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            }
        }

        void HideToTray()
        {
            if (!_inTray && Left > -5000 && Top > -5000 && WindowState == WindowState.Normal)
            {
                _savedLeft = Left;
                _savedTop = Top;
            }
            _inTray = true;
            PushTrayStateToWebView(true);

            bool needsWebViewAlive = _currentEffect != null && !_currentEffect.IsBuiltInSolid && !_currentEffect.IsBuiltInOff;
            if (needsWebViewAlive)
            {
                // Keep WebView2 controller visible offscreen (hidden from Taskbar & Alt+Tab via WS_EX_TOOLWINDOW)
                // so Chromium never suspends Canvas/WebGL rendering when in system tray.
                ShowInTaskbar = false;
                Opacity = 0;
                Left = -32000;
                Top = -32000;
                SetToolWindowStyle(true);
            }
            else
            {
                Hide();
            }

            GC.Collect();
            try { EmptyWorkingSet(Process.GetCurrentProcess().Handle); } catch { }
        }

        void RestoreFromTray()
        {
            _inTray = false;
            SetToolWindowStyle(false);
            ShowInTaskbar = true;
            Opacity = 1;
            if (!double.IsNaN(_savedLeft) && !double.IsNaN(_savedTop) && _savedLeft > -5000 && _savedTop > -5000)
            {
                Left = _savedLeft;
                Top = _savedTop;
            }
            else if (Left < -5000 || Top < -5000)
            {
                CenterWindowOnPrimaryScreen();
            }
            Show();
            WindowState = WindowState.Normal;
            Topmost = true;
            Topmost = false;
            Activate();
            PushTrayStateToWebView(false);
        }

        void PushTrayStateToWebView(bool inTray)
        {
            if (_webViewReady && _webView != null && _webView.CoreWebView2 != null)
            {
                _webView.CoreWebView2.ExecuteScriptAsync("window.__rgbInTray = " + (inTray ? "true" : "false") + ";");
            }
        }

        void SetToolWindowStyle(bool toolWindow)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;
                int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
                if (toolWindow) ex = (ex | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
                else ex = (ex & ~WS_EX_TOOLWINDOW) | WS_EX_APPWINDOW;
                SetWindowLong(hwnd, GWL_EXSTYLE, ex);
                SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_FRAMECHANGED);
            }
            catch { }
        }

        void ExitApp()
        {
            _saveTimer.Stop();
            SaveSettingsNow();
            _reallyExit = true;
            _running = false;
            _frameSignal.Set();
            if (_hwThread != null && _hwThread.IsAlive) { try { _hwThread.Join(350); } catch { } }
            if (_wakeEvent != null) { try { _wakeEvent.Set(); } catch { } }
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            if (_uiTimer != null) _uiTimer.Stop();
            _kbMonitor.Dispose();
            if (_trayIcon != null) { _trayIcon.Visible = false; _trayIcon.Dispose(); }
            if (_deviceMgr != null)
            {
                if (_settings != null && _settings.RamExitSolidEnabled)
                {
                    byte rr, rg, rb;
                    if (TryParseHexColor(_settings.RamExitSolidHex, out rr, out rg, out rb))
                        _deviceMgr.SetKindSolidColor(_layout, "ram", rr, rg, rb);
                }
                if (_settings != null && _settings.GpuExitSolidEnabled)
                {
                    byte gr, gg, gb;
                    if (TryParseHexColor(_settings.GpuExitSolidHex, out gr, out gg, out gb))
                        _deviceMgr.SetKindSolidColor(_layout, "gigabyte_gpu", gr, gg, gb);
                }
                _deviceMgr.Dispose();
            }
            Close();
            Application.Current.Shutdown();
        }

        static ChassisLayout BuildSampleLayout()
        {
            var l = new ChassisLayout { LayoutName = "机箱" };
            l.Components.Add(new LedComponent { Id = "c1", Name = "CH1", Kind = "yico", Channel = 1, LedCount = 180 });
            l.Components.Add(new LedComponent { Id = "r1", Name = "RAM1", Kind = "ram", SmbusAddr = 0x71, LedCount = 8 });
            l.Components.Add(new LedComponent { Id = "r2", Name = "RAM2", Kind = "ram", SmbusAddr = 0x73, LedCount = 8 });
            return l;
        }

        static Border MakeCard(Thickness? pad = null)
        {
            return new Border
            {
                Background = BrushCardBg,
                BorderBrush = BrushCardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = pad ?? new Thickness(14)
            };
        }

        static Border MakeStatusPill(out Border dot, out TextBlock text, string initial)
        {
            dot = new Border
            {
                Width = 7, Height = 7, CornerRadius = new CornerRadius(3.5),
                Background = BrushAmber, Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            text = new TextBlock { Text = initial, FontSize = 11.5, Foreground = BrushTextPrimary, VerticalAlignment = VerticalAlignment.Center };
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(dot);
            sp.Children.Add(text);
            return new Border
            {
                Background = BrushSubTileBg,
                BorderBrush = BrushSubTileBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(9, 4, 10, 4),
                Child = sp
            };
        }

        static MediaBrush TryParseHexBrush(string hex)
        {
            try
            {
                string t = (hex ?? "").Trim().TrimStart('#');
                if (t.Length == 6)
                {
                    return new SolidColorBrush(MediaColor.FromRgb(
                        Convert.ToByte(t.Substring(0, 2), 16),
                        Convert.ToByte(t.Substring(2, 2), 16),
                        Convert.ToByte(t.Substring(4, 2), 16)));
                }
            }
            catch { }
            return MediaBrushes.Black;
        }

        void ApplyWin11FluentBackdrop()
        {
            ApplyFluentBackdropToWindow(this);
        }

        static void ApplyFluentBackdropToWindow(Window win)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(win).Handle;
                int dark = 1;
                DwmSetWindowAttribute(hwnd, 20, ref dark, 4);
                var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                int mica = 2;
                if (DwmSetWindowAttribute(hwnd, 38, ref mica, 4) == 0 &&
                    DwmExtendFrameIntoClientArea(hwnd, ref margins) == 0)
                {
                    var src = HwndSource.FromHwnd(hwnd);
                    if (src != null && src.CompositionTarget != null)
                    {
                        src.CompositionTarget.BackgroundColor = Colors.Transparent;
                        win.Background = MediaBrushes.Transparent;
                    }
                }
            }
            catch { }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MARGINS { public int Left, Right, Top, Bottom; }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("dwmapi.dll")]
        static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS pMarInset);

        [DllImport("psapi.dll")]
        static extern bool EmptyWorkingSet(IntPtr hProcess);

        const int GWL_EXSTYLE = -20;
        const int WS_EX_TOOLWINDOW = 0x00000080;
        const int WS_EX_APPWINDOW = 0x00040000;
        const uint SWP_NOSIZE = 0x0001;
        const uint SWP_NOMOVE = 0x0002;
        const uint SWP_NOZORDER = 0x0004;
        const uint SWP_FRAMECHANGED = 0x0020;

        [DllImport("user32.dll")]
        static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    }

    public static class EntryPoint
    {
        [STAThread]
        public static int Main(string[] args)
        {
            bool silentArg = false;
            foreach (string a in args)
            {
                if (a.Equals("--silent", StringComparison.OrdinalIgnoreCase))
                    silentArg = true;

                if (a.Equals("--preview-only", StringComparison.OrdinalIgnoreCase))
                {
                    string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                    var previewApp = new Application();
                    var win = new MainWindow(true);
                    win.ShowInTaskbar = false;
                    win.WindowStartupLocation = WindowStartupLocation.Manual;
                    win.Left = -3000;
                    win.Top = -3000;
                    win.Loaded += (s, e) =>
                    {
                        win.Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
                        {
                            try
                            {
                                var root = (FrameworkElement)win.Content;
                                int w = (int)Math.Ceiling(win.ActualWidth);
                                int h = (int)Math.Ceiling(win.ActualHeight);
                                var dv = new DrawingVisual();
                                using (var dc = dv.RenderOpen())
                                {
                                    dc.DrawRectangle(new SolidColorBrush(MediaColor.FromRgb(32, 32, 34)), null, new Rect(0, 0, w, h));
                                    dc.DrawRectangle(new VisualBrush(root), null, new Rect(root.Margin.Left, root.Margin.Top, root.ActualWidth, root.ActualHeight));
                                }
                                var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                                rtb.Render(dv);
                                var enc = new PngBitmapEncoder();
                                enc.Frames.Add(BitmapFrame.Create(rtb));
                                string outPath = IOPath.Combine(baseDir, "preview_rgblite.png");
                                using (var fs = File.Create(outPath)) enc.Save(fs);
                                Console.WriteLine("Saved UI preview: " + outPath);
                            }
                            catch (Exception ex) { Console.WriteLine("Preview err: " + ex); }
                            finally { win.Close(); previewApp.Shutdown(); }
                        }));
                    };
                    previewApp.Run(win);
                    return 0;
                }
            }

            bool createdNew;
            using (var mutex = new Mutex(true, @"Local\RgbLite_SingleInstance", out createdNew))
            using (var wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\RgbLite_WakeEvent"))
            {
                if (!createdNew)
                {
                    if (!silentArg) { try { wakeEvent.Set(); } catch { } }
                    return 0;
                }

                var app = new Application();
                app.Run(new MainWindow(false, silentArg, wakeEvent));
                return 0;
            }
        }
    }
}
