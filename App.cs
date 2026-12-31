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

        // Selected device transform editor bar
        readonly Border _transformBar;
        readonly TextBlock _selCompNameText;
        readonly Slider _rotSlider;
        readonly TextBlock _rotValText;
        readonly Slider _scaleSlider;
        readonly TextBlock _scaleValText;
        readonly CheckBox _flipToggle;

        // WebView2 host
        WebView2 _webView;
        bool _webViewReady;
        bool _webViewInitializing;
        string _lastInjectedScriptId;
        readonly Border _solidPreviewBox;

        // UI controls
        readonly TextBlock _countBadge;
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
        readonly WrapPanel _devicePillsPanel;
        sealed class DevicePillRef { public IRgbDevice Device; public Border Dot; public TextBlock Label; }
        readonly List<DevicePillRef> _devicePills = new List<DevicePillRef>();
        readonly TextBlock _fpsMemText;
        readonly Slider _brightSlider;
        readonly TextBlock _brightValText;
        readonly ComboBox _renderFpsBox;
        readonly ComboBox _fpsBox;
        readonly CheckBox _overlayToggle;
        readonly CheckBox _ramToggle;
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
            // LEFT PANEL: Effect Catalog + Saved Presets Switcher
            // =================================================================
            var leftCard = MakeCard();
            var leftGrid = new Grid();
            leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var leftHdr = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            leftHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            leftHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            leftHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            leftHdr.Children.Add(new TextBlock
            {
                Text = "灯效库",
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushTextPrimary,
                VerticalAlignment = VerticalAlignment.Center
            });

            _countBadge = new TextBlock
            {
                Text = Math.Max(0, _allEffects.Count - 2) + " 个特效",
                FontSize = 11.5,
                Foreground = BrushTextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            Grid.SetColumn(_countBadge, 1);
            leftHdr.Children.Add(_countBadge);

            var refreshEffBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "↻",
                Width = 24,
                Height = 24,
                FontSize = 12,
                Padding = new Thickness(0),
                ToolTip = "手动重新扫描当前灯效文件夹"
            };
            refreshEffBtn.Click += (s, e) => ReloadEffectsCatalog(true);
            Grid.SetColumn(refreshEffBtn, 2);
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

            // View 1: All Effects (Search + List)
            _effectsViewPanel = new Grid();
            _effectsViewPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _effectsViewPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            _searchBox = new TextBox
            {
                Style = (Style)FindResource("FluentTextBoxStyle"),
                ToolTip = "输入关键词筛选 SignalRGB 灯效"
            };
            _searchBox.TextChanged += (s, e) => FilterEffects();
            var searchWrap = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            var placeholder = new TextBlock
            {
                Text = "搜索灯效...",
                FontSize = 12.5,
                Foreground = BrushMuted,
                Margin = new Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            _searchBox.TextChanged += (s, e) => placeholder.Visibility = string.IsNullOrEmpty(_searchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            searchWrap.Children.Add(_searchBox);
            searchWrap.Children.Add(placeholder);
            Grid.SetRow(searchWrap, 0);
            _effectsViewPanel.Children.Add(searchWrap);

            _effectList = new ListBox
            {
                Background = MediaBrushes.Transparent,
                BorderThickness = new Thickness(0),
                ItemContainerStyle = (Style)FindResource("FluentListBoxItemStyle"),
                ItemsSource = _allEffects
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(_effectList, ScrollBarVisibility.Disabled);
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
            Grid.SetRow(_effectList, 1);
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
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "删除预设",
                Height = 26,
                FontSize = 11.5
            };
            delPresetBtn.Click += (s, e) => DeleteSelectedPreset();
            Grid.SetColumn(delPresetBtn, 2);
            presetActions.Children.Add(delPresetBtn);

            Grid.SetRow(presetActions, 1);
            _presetsViewPanel.Children.Add(presetActions);

            Grid.SetRow(_presetsViewPanel, 2);
            leftGrid.Children.Add(_presetsViewPanel);

            SwitchLeftTab(false);
            RefreshPresetListUi();

            leftCard.Child = leftGrid;
            Grid.SetColumn(leftCard, 0);
            root.Children.Add(leftCard);

            // =================================================================
            // CENTER PANEL: Live 320x200 Canvas Preview + Hardware Controls
            // =================================================================
            var centerGrid = new Grid();
            centerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            centerGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            centerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Top hardware status bar (Row 0: Title + fixed action buttons; Row 1: auto-wrapping device pills so nothing clips!)
            var statusCard = MakeCard(new Thickness(14, 10, 14, 8));
            statusCard.Margin = new Thickness(0, 0, 0, 12);
            var statusDock = new Grid();
            statusDock.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            statusDock.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            statusDock.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            statusDock.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleCol = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
            _effectTitleText = new TextBlock
            {
                Text = "准备就绪",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushTextPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            _effectDescText = new TextBlock
            {
                Text = "已自动导入 SignalRGB 机箱布局",
                FontSize = 11.5,
                Foreground = BrushTextSecondary,
                Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            titleCol.Children.Add(_effectTitleText);
            titleCol.Children.Add(_effectDescText);
            Grid.SetRow(titleCol, 0);
            Grid.SetColumn(titleCol, 0);
            statusDock.Children.Add(titleCol);

            var actionBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var devMgrBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "设备管理",
                Height = 26,
                Padding = new Thickness(10, 0, 10, 0),
                ToolTip = "管理 YICO 8 通道子设备、添加风扇/灯带、定位通道、管理内存与外设"
            };
            devMgrBtn.Click += (s, e) => OpenDeviceManagerDialog();
            actionBtns.Children.Add(devMgrBtn);

            var settingsBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "⚙ 设置",
                Height = 26,
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(6, 0, 0, 0),
                ToolTip = "开机自启动、静默启动、灯效目录与插件设置"
            };
            settingsBtn.Click += (s, e) => OpenSettingsDialog();
            actionBtns.Children.Add(settingsBtn);

            Grid.SetRow(actionBtns, 0);
            Grid.SetColumn(actionBtns, 1);
            statusDock.Children.Add(actionBtns);

            _devicePillsPanel = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 8, 0, 0),
                Cursor = Cursors.Hand,
                ToolTip = "点击打开设备管理（配置通道、添加风扇/灯带）"
            };
            _devicePillsPanel.MouseLeftButtonDown += (s, e) => OpenDeviceManagerDialog();
            RebuildDevicePills();
            Grid.SetRow(_devicePillsPanel, 1);
            Grid.SetColumnSpan(_devicePillsPanel, 2);
            statusDock.Children.Add(_devicePillsPanel);

            statusCard.Child = statusDock;
            Grid.SetRow(statusCard, 0);
            centerGrid.Children.Add(statusCard);

            // Live 16:10 Canvas Viewport (WebView2 + Solid fallback) + Selected Device Transform Bar
            var stageCard = MakeCard(new Thickness(14));
            var stageInner = new Grid();
            stageInner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 0: FPS + Config I/O
            stageInner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 1: Layout Presets Bar
            stageInner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 2: Inline Save Layout Input
            stageInner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 3: 320x200 Canvas
            stageInner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 4: Selected Transform Bar

            var stageTop = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            stageTop.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            stageTop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _fpsMemText = new TextBlock
            {
                Text = "320×200 · 实时预览",
                FontSize = 11.5,
                Foreground = BrushTextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            stageTop.Children.Add(_fpsMemText);

            var layoutBtns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0) };
            var importBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "导入配置",
                Height = 26,
                Padding = new Thickness(8, 0, 8, 0),
                Margin = new Thickness(0, 0, 6, 0),
                ToolTip = "导入 RgbLite 便携设备布局配置文件 (.json)"
            };
            importBtn.Click += (s, e) => ImportPortableConfig();
            layoutBtns.Children.Add(importBtn);

            var exportBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "导出配置",
                Height = 26,
                Padding = new Thickness(8, 0, 8, 0),
                Margin = new Thickness(0, 0, 6, 0),
                ToolTip = "导出当前设备位置、旋转和通道配置供新电脑直接导入"
            };
            exportBtn.Click += (s, e) => ExportPortableConfig();
            layoutBtns.Children.Add(exportBtn);

            var reimportBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "从 SignalRGB 导入",
                Height = 26,
                Padding = new Thickness(8, 0, 8, 0),
                ToolTip = "从本机 SignalRGB 注册表同步设备与布局"
            };
            reimportBtn.Click += (s, e) => ReimportLayout();
            layoutBtns.Children.Add(reimportBtn);

            Grid.SetColumn(layoutBtns, 1);
            stageTop.Children.Add(layoutBtns);
            Grid.SetRow(stageTop, 0);
            stageInner.Children.Add(stageTop);

            // Row 1: Quick Layout Preset Bar (1-click switch / update / save as / delete)
            var layoutPresetRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            layoutPresetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            layoutPresetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            layoutPresetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var lpLbl = new TextBlock
            {
                Text = "布局预设",
                FontSize = 11.5,
                Foreground = BrushTextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            layoutPresetRow.Children.Add(lpLbl);

            _layoutPresetBox = new ComboBox
            {
                Style = (Style)FindResource("FluentComboBoxStyle"),
                Height = 26,
                MinWidth = 120,
                MaxWidth = 240,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "一键切换已保存的画布设备摆位方案"
            };
            _layoutPresetBox.SelectionChanged += (s, e) =>
            {
                if (_suppressUiEvents) return;
                var lp = _layoutPresetBox.SelectedItem as LayoutPreset;
                if (lp != null) ApplyLayoutPreset(lp, true);
            };
            Grid.SetColumn(_layoutPresetBox, 1);
            layoutPresetRow.Children.Add(_layoutPresetBox);

            var lpActBtns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0) };
            var updateLpBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "更新布局",
                Height = 26,
                Padding = new Thickness(8, 0, 8, 0),
                Margin = new Thickness(0, 0, 6, 0),
                ToolTip = "将当前画布上的设备位置覆盖保存到选中的布局预设"
            };
            updateLpBtn.Click += (s, e) => UpdateActiveLayoutPreset();
            lpActBtns.Children.Add(updateLpBtn);

            var saveAsLpBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "＋ 另存布局",
                Height = 26,
                Foreground = BrushAccentCyan,
                Padding = new Thickness(8, 0, 8, 0),
                Margin = new Thickness(0, 0, 6, 0),
                ToolTip = "把当前画布摆位另存为新的命名布局预设"
            };
            saveAsLpBtn.Click += (s, e) => OpenSaveLayoutBar();
            lpActBtns.Children.Add(saveAsLpBtn);

            var delLpBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "删除",
                Height = 26,
                Padding = new Thickness(8, 0, 8, 0),
                ToolTip = "删除当前选中的布局预设"
            };
            delLpBtn.Click += (s, e) => DeleteActiveLayoutPreset();
            lpActBtns.Children.Add(delLpBtn);

            Grid.SetColumn(lpActBtns, 2);
            layoutPresetRow.Children.Add(lpActBtns);
            Grid.SetRow(layoutPresetRow, 1);
            stageInner.Children.Add(layoutPresetRow);

            // Row 2: Inline Save Layout Preset Strip (sits above WebView2, zero airspace overlap)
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
            _layoutNameBox.KeyDown += (s, e) => { if (e.Key == Key.Enter) ConfirmSaveLayoutPreset(); else if (e.Key == Key.Escape) _saveLayoutBar.Visibility = Visibility.Collapsed; };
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
            cancelLpBtn.Click += (s, e) => _saveLayoutBar.Visibility = Visibility.Collapsed;
            Grid.SetColumn(cancelLpBtn, 3);
            slGrid.Children.Add(cancelLpBtn);

            _saveLayoutBar.Child = slGrid;
            Grid.SetRow(_saveLayoutBar, 2);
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

            Grid.SetRow(viewportSlot, 3);
            stageInner.Children.Add(viewportSlot);

            // Compact Selected-Device Transform Bar (always occupies fixed height so canvas NEVER jumps!)
            _transformBar = new Border
            {
                Background = BrushSubTileBg,
                BorderBrush = BrushSubTileBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 10, 0, 0),
                IsEnabled = false,
                Opacity = 0.5
            };
            var tfStack = new StackPanel();

            var tfRow1 = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            tfRow1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tfRow1.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _selCompNameText = new TextBlock
            {
                Text = "未选中设备 · 点击单选 / 空白处拖动框选 / Ctrl+点击多选",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushTextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            tfRow1.Children.Add(_selCompNameText);

            var rotQuick = new StackPanel { Orientation = Orientation.Horizontal };
            var rotLeftBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "⟲ -90°",
                Height = 22,
                FontSize = 11,
                Padding = new Thickness(7, 0, 7, 0),
                Margin = new Thickness(0, 0, 5, 0)
            };
            rotLeftBtn.Click += (s, e) => RotateSelectedBy(-90);
            rotQuick.Children.Add(rotLeftBtn);

            var rotRightBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "⟳ +90°",
                Height = 22,
                FontSize = 11,
                Padding = new Thickness(7, 0, 7, 0),
                Margin = new Thickness(0, 0, 5, 0)
            };
            rotRightBtn.Click += (s, e) => RotateSelectedBy(90);
            rotQuick.Children.Add(rotRightBtn);

            var closeSelBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "完成",
                Height = 22,
                FontSize = 11,
                Padding = new Thickness(7, 0, 7, 0)
            };
            closeSelBtn.Click += (s, e) => ClearSelectedComponent();
            rotQuick.Children.Add(closeSelBtn);

            Grid.SetColumn(rotQuick, 1);
            tfRow1.Children.Add(rotQuick);
            tfStack.Children.Add(tfRow1);

            var tfRow2 = new Grid();
            tfRow2.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            tfRow2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tfRow2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
            tfRow2.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            tfRow2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(95) });
            tfRow2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            tfRow2.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            tfRow2.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            tfRow2.Children.Add(new TextBlock { Text = "旋转", FontSize = 11.5, Foreground = BrushTextSecondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            _rotSlider = new Slider { Style = (Style)FindResource("FluentSliderStyle"), Minimum = 0, Maximum = 359, Value = 0 };
            _rotSlider.ValueChanged += (s, e) => OnTransformControlChanged();
            Grid.SetColumn(_rotSlider, 1);
            tfRow2.Children.Add(_rotSlider);

            _rotValText = new TextBlock { Text = "0°", FontSize = 11.5, Foreground = BrushTextPrimary, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 12, 0) };
            Grid.SetColumn(_rotValText, 2);
            tfRow2.Children.Add(_rotValText);

            var scaleLbl = new TextBlock { Text = "缩放", FontSize = 11.5, Foreground = BrushTextSecondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            Grid.SetColumn(scaleLbl, 3);
            tfRow2.Children.Add(scaleLbl);

            _scaleSlider = new Slider { Style = (Style)FindResource("FluentSliderStyle"), Minimum = 0.5, Maximum = 12.0, Value = 3.0 };
            _scaleSlider.ValueChanged += (s, e) => OnTransformControlChanged();
            Grid.SetColumn(_scaleSlider, 4);
            tfRow2.Children.Add(_scaleSlider);

            _scaleValText = new TextBlock { Text = "3.0", FontSize = 11.5, Foreground = BrushTextPrimary, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 12, 0) };
            Grid.SetColumn(_scaleValText, 5);
            tfRow2.Children.Add(_scaleValText);

            var flipLbl = new TextBlock { Text = "翻转", FontSize = 11.5, Foreground = BrushTextSecondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            Grid.SetColumn(flipLbl, 6);
            tfRow2.Children.Add(flipLbl);

            _flipToggle = new CheckBox { Style = (Style)FindResource("FluentToggleStyle"), VerticalAlignment = VerticalAlignment.Center };
            _flipToggle.Checked += (s, e) => OnTransformControlChanged();
            _flipToggle.Unchecked += (s, e) => OnTransformControlChanged();
            Grid.SetColumn(_flipToggle, 7);
            tfRow2.Children.Add(_flipToggle);

            tfStack.Children.Add(tfRow2);
            _transformBar.Child = tfStack;
            Grid.SetRow(_transformBar, 4);
            stageInner.Children.Add(_transformBar);

            RefreshLayoutPresetListUi();

            stageCard.Child = stageInner;
            Grid.SetRow(stageCard, 1);
            centerGrid.Children.Add(stageCard);

            // Bottom Global Control Bar (Brightness, FPS, Overlay, RAM Sync)
            var ctrlCard = MakeCard(new Thickness(14, 11, 14, 11));
            ctrlCard.Margin = new Thickness(0, 12, 0, 0);
            var ctrlGrid = new Grid();
            ctrlGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            ctrlGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Brightness row
            var brRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            brRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(68) });
            brRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            brRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });

            brRow.Children.Add(new TextBlock { Text = "全局亮度", FontSize = 12.5, Foreground = BrushTextPrimary, VerticalAlignment = VerticalAlignment.Center });
            _brightSlider = new Slider { Style = (Style)FindResource("FluentSliderStyle"), Minimum = 0, Maximum = 100, Value = _brightnessPct };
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
            _brightValText = new TextBlock { Text = _brightnessPct + "%", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = BrushAccentCyan, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(_brightValText, 2);
            brRow.Children.Add(_brightValText);
            Grid.SetRow(brRow, 0);
            ctrlGrid.Children.Add(brRow);

            // Toggles + Render/Send FPS row
            var optRow = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            optRow.Children.Add(new TextBlock { Text = "渲染", FontSize = 12, Foreground = BrushTextSecondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            int rFpsIdx = _renderFps == 15 ? 0 : (_renderFps == 60 ? 2 : 1);
            _renderFpsBox = new ComboBox
            {
                Style = (Style)FindResource("FluentComboBoxStyle"),
                Width = 84,
                ItemsSource = new object[] { "15 FPS", "30 FPS", "60 FPS" },
                SelectedIndex = rFpsIdx,
                Margin = new Thickness(0, 0, 12, 0),
                ToolTip = "灯效动画的渲染帧率（默认 30 FPS 更省资源）"
            };
            _renderFpsBox.SelectionChanged += (s, e) =>
            {
                if (_suppressUiEvents) return;
                int[] fpsArr = new int[] { 15, 30, 60 };
                if (_renderFpsBox.SelectedIndex >= 0)
                {
                    _renderFps = fpsArr[_renderFpsBox.SelectedIndex];
                    _settings.RenderFps = _renderFps;
                    PushConfigToWebView();
                    ScheduleSaveSettings();
                }
            };
            optRow.Children.Add(_renderFpsBox);

            optRow.Children.Add(new TextBlock { Text = "发包", FontSize = 12, Foreground = BrushTextSecondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            int fpsIdx = _targetFps == 15 ? 0 : (_targetFps == 60 ? 2 : 1);
            _fpsBox = new ComboBox
            {
                Style = (Style)FindResource("FluentComboBoxStyle"),
                Width = 84,
                ItemsSource = new object[] { "15 FPS", "30 FPS", "60 FPS" },
                SelectedIndex = fpsIdx,
                Margin = new Thickness(0, 0, 14, 0),
                ToolTip = "发送给 YICO 控制器与内存的硬件采样帧率"
            };
            _fpsBox.SelectionChanged += (s, e) =>
            {
                if (_suppressUiEvents) return;
                int[] fpsArr = new int[] { 15, 30, 60 };
                if (_fpsBox.SelectedIndex >= 0)
                {
                    _targetFps = fpsArr[_fpsBox.SelectedIndex];
                    _settings.TargetFps = _targetFps;
                    PushConfigToWebView();
                    ScheduleSaveSettings();
                }
            };
            optRow.Children.Add(_fpsBox);

            optRow.Children.Add(new TextBlock { Text = "设备网格", FontSize = 12, Foreground = BrushTextSecondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            _overlayToggle = new CheckBox { Style = (Style)FindResource("FluentToggleStyle"), IsChecked = _showOverlay, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
            _overlayToggle.Checked += (s, e) => { _showOverlay = true; _settings.ShowOverlay = true; PushConfigToWebView(); ScheduleSaveSettings(); };
            _overlayToggle.Unchecked += (s, e) => { _showOverlay = false; _settings.ShowOverlay = false; PushConfigToWebView(); ScheduleSaveSettings(); };
            optRow.Children.Add(_overlayToggle);

            optRow.Children.Add(new TextBlock { Text = "同步内存", FontSize = 12, Foreground = BrushTextSecondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            _ramToggle = new CheckBox { Style = (Style)FindResource("FluentToggleStyle"), IsChecked = _ramSyncEnabled, VerticalAlignment = VerticalAlignment.Center };
            _ramToggle.Checked += (s, e) => { _ramSyncEnabled = true; _settings.RamSyncEnabled = true; ScheduleSaveSettings(); };
            _ramToggle.Unchecked += (s, e) => { _ramSyncEnabled = false; _settings.RamSyncEnabled = false; ScheduleSaveSettings(); };
            optRow.Children.Add(_ramToggle);

            Grid.SetRow(optRow, 1);
            ctrlGrid.Children.Add(optRow);
            ctrlCard.Child = ctrlGrid;
            Grid.SetRow(ctrlCard, 2);
            centerGrid.Children.Add(ctrlCard);

            Grid.SetColumn(centerGrid, 2);
            root.Children.Add(centerGrid);

            // =================================================================
            // RIGHT PANEL: Dynamic Effect Parameters + Inline Save Preset Bar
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
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "＋ 保存预设",
                Height = 26,
                FontSize = 11.5,
                Foreground = BrushAccentCyan,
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
            _presetNameBox.KeyDown += (s, e) => { if (e.Key == Key.Enter) ConfirmSavePreset(); else if (e.Key == Key.Escape) _savePresetBar.Visibility = Visibility.Collapsed; };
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
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "保存",
                Height = 25,
                Foreground = BrushAccentCyan
            };
            okSaveBtn.Click += (s, e) => ConfirmSavePreset();
            Grid.SetColumn(okSaveBtn, 0);
            saveBtnRow.Children.Add(okSaveBtn);
            var cancelSaveBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "取消",
                Height = 25
            };
            cancelSaveBtn.Click += (s, e) => _savePresetBar.Visibility = Visibility.Collapsed;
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
                    _effectList.SelectedIndex = 2;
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
                else if (msg.StartsWith("MM:"))
                {
                    // Batch group drag on preview canvas: MM:[{"id":"...","x":123.4,"y":56.7},...]
                    var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                    var items = js.Deserialize<List<Dictionary<string, object>>>(msg.Substring(3));
                    if (items != null && items.Count > 0)
                    {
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

        void ShowMultiSelectionState(int count)
        {
            _selectedComp = null;
            _selCompNameText.Text = string.Format("已多选 {0} 个设备 · 拖动任意选中设备即可整体移动（Ctrl+点击可增减）", count);
            _selCompNameText.Foreground = BrushAccentCyan;
            _rotSlider.IsEnabled = false;
            _scaleSlider.IsEnabled = false;
            _flipToggle.IsEnabled = false;
            _transformBar.IsEnabled = true;
            _transformBar.Opacity = 1.0;
        }

        void SelectComponentById(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                _selectedComp = null;
                _selCompNameText.Text = "未选中设备 · 点击单选 / 空白处拖动框选 / Ctrl+点击多选";
                _selCompNameText.Foreground = BrushTextSecondary;
                _rotSlider.IsEnabled = true;
                _scaleSlider.IsEnabled = true;
                _flipToggle.IsEnabled = true;
                _transformBar.IsEnabled = false;
                _transformBar.Opacity = 0.5;
                return;
            }
            foreach (var c in _layout.Components)
            {
                if (c.Id == id)
                {
                    _selectedComp = c;
                    _suppressTransformEvents = true;
                    _selCompNameText.Text = string.Format("选中设备：{0}  (黄圈 = 第1颗灯珠)", c.Name);
                    _selCompNameText.Foreground = BrushAccentCyan;
                    double rot = ChassisLayout.NormalizeDeg(c.Rotation);
                    _rotSlider.Value = Math.Min(359, Math.Max(0, rot));
                    _rotValText.Text = Math.Round(rot).ToString("0") + "°";
                    _scaleSlider.Value = Math.Min(12.0, Math.Max(0.5, c.Scale));
                    _scaleValText.Text = c.Scale.ToString("0.0");
                    _flipToggle.IsChecked = c.Flipped;
                    _suppressTransformEvents = false;
                    _rotSlider.IsEnabled = true;
                    _scaleSlider.IsEnabled = true;
                    _flipToggle.IsEnabled = true;
                    _transformBar.IsEnabled = true;
                    _transformBar.Opacity = 1.0;
                    return;
                }
            }
        }

        void ClearSelectedComponent()
        {
            _selectedComp = null;
            _selCompNameText.Text = "未选中设备 · 点击单选 / 空白处拖动框选 / Ctrl+点击多选";
            _selCompNameText.Foreground = BrushTextSecondary;
            _rotSlider.IsEnabled = true;
            _scaleSlider.IsEnabled = true;
            _flipToggle.IsEnabled = true;
            _transformBar.IsEnabled = false;
            _transformBar.Opacity = 0.5;
            if (_webViewReady && _webView != null && _webView.CoreWebView2 != null)
                _webView.CoreWebView2.ExecuteScriptAsync("window.__rgbSelectComp && window.__rgbSelectComp('');");
        }

        void RotateSelectedBy(double deltaDeg)
        {
            if (_selectedComp == null) return;
            double next = ChassisLayout.NormalizeDeg(_selectedComp.Rotation + deltaDeg);
            _rotSlider.Value = Math.Min(359, Math.Max(0, next));
        }

        void OnTransformControlChanged()
        {
            if (_suppressTransformEvents || _selectedComp == null) return;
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
                _pendingCompRgb = map;
            }
            _frameSignal.Set();
        }

        void HardwareWorkerLoop()
        {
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
                    continue;
                }

                Dictionary<string, byte[]> frameMap;
                lock (_frameLock)
                {
                    frameMap = _pendingCompRgb;
                    _pendingCompRgb = null;
                }

                if (frameMap != null && _deviceMgr != null)
                {
                    _deviceMgr.DispatchFrame(_layout, frameMap, _ramSyncEnabled);
                }
            }
        }

        void SendSeekPulseFrame(int seekCh)
        {
            // Smooth ~1.4 Hz cyan breathing wave on the target YICO channel (minimum 60 LEDs so even empty ports light up!)
            double t = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
            double wave = 0.20 + 0.80 * (0.5 + 0.5 * Math.Sin(t * 2.0 * Math.PI * 1.4));
            byte g = (byte)Math.Round(215 * wave);
            byte b = (byte)Math.Round(255 * wave);

            int[] counts = _layout.GetYicoChannelCounts();
            int targetLeds = (seekCh >= 1 && seekCh <= 8) ? Math.Max(60, counts[seekCh - 1]) : 60;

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

        void FilterEffects()
        {
            string q = (_searchBox.Text ?? "").Trim();
            if (q.Length == 0)
            {
                _effectList.ItemsSource = _allEffects;
                return;
            }
            var filtered = new List<EffectItem>();
            foreach (var e in _allEffects)
            {
                if (e.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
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
                return;
            }

            if (item.IsBuiltInSolid)
            {
                AddSolidColorSwatches();
                return;
            }

            if (item.Params.Count == 0)
            {
                _paramsPanel.Children.Add(new TextBlock { Text = "该灯效没有额外可调参数。", FontSize = 12, Foreground = BrushTextSecondary });
                return;
            }

            foreach (var p in item.Params)
            {
                var param = p;
                var box = new Border
                {
                    Background = BrushSubTileBg,
                    BorderBrush = BrushSubTileBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(0, 0, 0, 8)
                };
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
                    var hdr = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                    hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    hdr.Children.Add(new TextBlock { Text = param.Label, FontSize = 12, Foreground = BrushTextSecondary, VerticalAlignment = VerticalAlignment.Center });

                    var swatch = new Border
                    {
                        Width = 22, Height = 22, CornerRadius = new CornerRadius(5),
                        BorderBrush = BrushSwatchBorder,
                        BorderThickness = new Thickness(1),
                        Background = TryParseHexBrush(param.CurrentValue),
                        Cursor = Cursors.Hand,
                        ToolTip = "点击打开取色盘选择任意颜色"
                    };
                    Grid.SetColumn(swatch, 1);
                    hdr.Children.Add(swatch);
                    sp.Children.Add(hdr);

                    var hexBox = new TextBox
                    {
                        Style = (Style)FindResource("FluentTextBoxStyle"),
                        Text = param.CurrentValue,
                        Height = 28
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
                    sp.Children.Add(hexBox);

                    // Quick color presets row
                    var palette = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
                    string[] presets = new string[] { "#00B8FF", "#FF1800", "#00FF88", "#A855F7", "#FFD000", "#FFFFFF", "#000000" };
                    foreach (string hex in presets)
                    {
                        string hCopy = hex;
                        var b = new Border
                        {
                            Width = 18, Height = 18, CornerRadius = new CornerRadius(4),
                            Margin = new Thickness(0, 0, 5, 0),
                            Background = TryParseHexBrush(hCopy),
                            BorderBrush = BrushCardBorder, BorderThickness = new Thickness(1),
                            Cursor = Cursors.Hand
                        };
                        b.MouseDown += (s, e) => { hexBox.Text = hCopy; };
                        palette.Children.Add(b);
                    }
                    sp.Children.Add(palette);
                }
                else // number slider
                {
                    double cur;
                    if (!double.TryParse(param.CurrentValue, out cur)) cur = param.Min;
                    double min = param.Min;
                    double max = param.Max > param.Min ? param.Max : (min + 100);

                    var hdr = new Grid { Margin = new Thickness(0, 0, 0, 4) };
                    hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    hdr.Children.Add(new TextBlock { Text = param.Label, FontSize = 12, Foreground = BrushTextSecondary });
                    var valTxt = new TextBlock { Text = cur.ToString("0"), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = BrushAccentCyan };
                    Grid.SetColumn(valTxt, 1);
                    hdr.Children.Add(valTxt);
                    sp.Children.Add(hdr);

                    var sl = new Slider
                    {
                        Style = (Style)FindResource("FluentSliderStyle"),
                        Minimum = min, Maximum = max, Value = Math.Max(min, Math.Min(max, cur))
                    };
                    sl.ValueChanged += (s, e) =>
                    {
                        double v = Math.Round(sl.Value);
                        valTxt.Text = v.ToString("0");
                        param.CurrentValue = v.ToString("0");
                        PushParamToWebView(param);
                    };
                    sp.Children.Add(sl);
                }

                box.Child = sp;
                _paramsPanel.Children.Add(box);
            }

            var resetBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "恢复此灯效默认参数",
                Height = 28,
                Margin = new Thickness(0, 2, 0, 8)
            };
            resetBtn.Click += (s, e) => ResetCurrentEffectParams();
            _paramsPanel.Children.Add(resetBtn);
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
  var dragItems = [], dragStartX = 0, dragStartY = 0, dragMoved = false;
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

      // Begin rigid group drag for all currently selected enabled devices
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
      dragStartX = mx; dragStartY = my; dragMoved = false;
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
      var dx = mx - dragStartX;
      var dy = my - dragStartY;
      // Uniformly clamp dx/dy across the entire group so relative layout NEVER distorts near canvas edges!
      dx = Math.max(-20 - dragMinX, Math.min(310 - dragMaxX, dx));
      dy = Math.max(-20 - dragMinY, Math.min(190 - dragMaxY, dy));
      if (Math.abs(dx) > 0.2 || Math.abs(dy) > 0.2) dragMoved = true;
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

  // Ctrl+A inside canvas selects all enabled devices
  window.addEventListener('keydown', function(e) {
    if (!window.__rgbShowOverlay) return;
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
            _effectsViewPanel.Visibility = showPresets ? Visibility.Collapsed : Visibility.Visible;
            _presetsViewPanel.Visibility = showPresets ? Visibility.Visible : Visibility.Collapsed;
            _tabEffectsBtn.Background = showPresets ? MediaBrushes.Transparent : BrushTabActiveBg;
            _tabEffectsBtn.Foreground = showPresets ? BrushTextSecondary : BrushTextPrimary;
            _tabPresetsBtn.Background = showPresets ? BrushTabActiveBg : MediaBrushes.Transparent;
            _tabPresetsBtn.Foreground = showPresets ? BrushAccentCyan : BrushTextSecondary;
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
            menu.Items.Add(new WF.ToolStripMenuItem("一键关灯", null, (s, e) => Dispatcher.Invoke(() => { if (_allEffects.Count > 1) { _activePreset = null; _effectList.SelectedIndex = 1; } })));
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
            _saveLayoutBar.Visibility = Visibility.Visible;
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

            _saveLayoutBar.Visibility = Visibility.Collapsed;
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
            _savePresetBar.Visibility = Visibility.Visible;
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

            _savePresetBar.Visibility = Visibility.Collapsed;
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
            _fpsBox.SelectedIndex = _targetFps == 15 ? 0 : (_targetFps == 60 ? 2 : 1);
            ParseHexToSolid(preset.SolidColorHex);
            _effectList.SelectedItem = eff;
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
                MessageBox.Show("未在当前系统注册表中找到 SignalRGB 布局配置。", "从 SignalRGB 导入", MessageBoxButton.OK, MessageBoxImage.Information);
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
                        MessageBox.Show("导出失败: " + ex.Message, "导出配置", MessageBoxButton.OK, MessageBoxImage.Error);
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
                        MessageBox.Show(err, "导入配置", MessageBoxButton.OK, MessageBoxImage.Warning);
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
            _devicePillsPanel.Children.Clear();
            _devicePills.Clear();

            if (_previewMode)
            {
                Border d1, d2; TextBlock t1, t2;
                var p1 = MakeStatusPill(out d1, out t1, "YICO 180灯"); d1.Background = BrushGreen;
                var p2 = MakeStatusPill(out d2, out t2, "内存 16灯"); d2.Background = BrushGreen; p2.Margin = new Thickness(8, 0, 0, 0);
                _devicePillsPanel.Children.Add(p1);
                _devicePillsPanel.Children.Add(p2);
                return;
            }

            var devs = _deviceMgr != null ? _deviceMgr.Devices : new List<IRgbDevice>();
            if (devs.Count == 0)
            {
                Border d0; TextBlock t0;
                var p0 = MakeStatusPill(out d0, out t0, "未加载插件");
                d0.Background = BrushAmber;
                _devicePillsPanel.Children.Add(p0);
                return;
            }

            // Show YICO first if present for tidy visual order
            devs.Sort((a, b) =>
            {
                int pa = a.Kind == "yico" ? 0 : (a.Kind == "ram" ? 1 : 2);
                int pb = b.Kind == "yico" ? 0 : (b.Kind == "ram" ? 1 : 2);
                int cmp = pa.CompareTo(pb);
                return cmp != 0 ? cmp : string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
            });

            for (int i = 0; i < devs.Count; i++)
            {
                var dev = devs[i];
                Border dot; TextBlock lbl;
                var pill = MakeStatusPill(out dot, out lbl, dev.StatusText ?? dev.DisplayName);
                pill.Margin = new Thickness(0, 0, 8, 4);
                dot.Background = dev.IsConnected ? BrushGreen : (dev.Kind == "ram" ? BrushAmber : BrushRed);
                _devicePillsPanel.Children.Add(pill);
                _devicePills.Add(new DevicePillRef { Device = dev, Dot = dot, Label = lbl });
            }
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

            foreach (var p in _devicePills)
            {
                p.Dot.Background = p.Device.IsConnected ? BrushGreen : (p.Device.Kind == "ram" ? BrushAmber : BrushRed);
                if (p.Device.Kind == "yico" && p.Device.IsConnected)
                    p.Label.Text = "YICO " + _yicoTotalLeds + "灯";
                else
                    p.Label.Text = p.Device.StatusText ?? p.Device.DisplayName;
            }

            if (!_inTray && IsVisible)
            {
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
            _countBadge.Text = Math.Max(0, _allEffects.Count - 2) + " 个特效";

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
            var dlg = new Window
            {
                Owner = this,
                Title = "RgbLite 设置",
                Icon = this.Icon,
                Width = 540,
                SizeToContent = SizeToContent.Height,
                MaxHeight = 560,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                FontFamily = this.FontFamily
            };
            ThemeManager.InstallResources(dlg);
            dlg.SetResourceReference(Window.BackgroundProperty, "WindowFallbackBgBrush");
            dlg.SourceInitialized += (s, e) => ThemeManager.ApplyBackdropToWindow(dlg);
            dlg.KeyDown += (s, e) => { if (e.Key == Key.Escape) dlg.Close(); };

            var root = new StackPanel { Margin = new Thickness(18, 14, 18, 16) };

            // --- Section 1: Startup & Tray ---
            root.Children.Add(new TextBlock
            {
                Text = "启动与后台运行",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushTextPrimary,
                Margin = new Thickness(0, 0, 0, 8)
            });

            var startupCard = MakeCard(new Thickness(14, 10, 14, 10));
            startupCard.Margin = new Thickness(0, 0, 0, 14);
            var stStack = new StackPanel();

            bool autoStartNow = RgbAutoStartManager.IsEnabled();
            var statusHint = new TextBlock
            {
                Text = autoStartNow ? "已通过 Windows 计划任务启用免 UAC 开机自启" : "当前未启用开机自启动",
                FontSize = 11.5,
                Foreground = autoStartNow ? BrushGreen : BrushTextSecondary,
                Margin = new Thickness(0, 8, 0, 0)
            };

            // Row 1: Auto-start
            var autoRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            autoRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            autoRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var autoTxt = new StackPanel();
            autoTxt.Children.Add(new TextBlock { Text = "开机自启动", FontSize = 13, Foreground = BrushTextPrimary });
            autoTxt.Children.Add(new TextBlock { Text = "登录 Windows 时以管理员权限无弹窗启动，自动亮灯", FontSize = 11, Foreground = BrushTextSecondary, Margin = new Thickness(0, 2, 0, 0) });
            autoRow.Children.Add(autoTxt);
            var autoToggle = new CheckBox
            {
                Style = (Style)dlg.FindResource("FluentToggleStyle"),
                IsChecked = autoStartNow,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(autoToggle, 1);
            autoRow.Children.Add(autoToggle);
            stStack.Children.Add(autoRow);

            // Row 2: Silent start
            var silentRow = new Grid();
            silentRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            silentRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var silentTxt = new StackPanel();
            silentTxt.Children.Add(new TextBlock { Text = "静默启动到托盘", FontSize = 13, Foreground = BrushTextPrimary });
            silentTxt.Children.Add(new TextBlock { Text = "启动时不弹出主窗口，直接后台自动播放上次预设/灯效", FontSize = 11, Foreground = BrushTextSecondary, Margin = new Thickness(0, 2, 0, 0) });
            silentRow.Children.Add(silentTxt);
            var silentToggle = new CheckBox
            {
                Style = (Style)dlg.FindResource("FluentToggleStyle"),
                IsChecked = _settings.SilentStart,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(silentToggle, 1);
            silentRow.Children.Add(silentToggle);
            stStack.Children.Add(silentRow);
            stStack.Children.Add(statusHint);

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
                    statusHint.Foreground = enAuto ? BrushGreen : BrushTextSecondary;
                    statusHint.Text = enAuto
                        ? (enSilent ? "已启用开机自启动（静默后台亮灯）" : "已启用开机自启动（登录后显示窗口）")
                        : "已关闭开机自启动";
                }
                else
                {
                    statusHint.Foreground = BrushRed;
                    statusHint.Text = err ?? "更新开机自启动失败";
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

            // --- Section 2: Effects Folder ---
            root.Children.Add(new TextBlock
            {
                Text = "灯效加载文件夹",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushTextPrimary,
                Margin = new Thickness(0, 0, 0, 8)
            });

            var folderCard = MakeCard(new Thickness(14, 10, 14, 10));
            folderCard.Margin = new Thickness(0, 0, 0, 14);
            var fldStack = new StackPanel();
            fldStack.Children.Add(new TextBlock
            {
                Text = "放入新的 SignalRGB HTML 灯效后，点击主界面灯效库右上角「↻」即可加载",
                FontSize = 11,
                Foreground = BrushTextSecondary,
                Margin = new Thickness(0, 0, 0, 8)
            });
            var folderBox = new TextBox
            {
                Style = (Style)dlg.FindResource("FluentTextBoxStyle"),
                Text = _effectsRoot,
                IsReadOnly = true,
                Height = 30,
                Margin = new Thickness(0, 0, 0, 8)
            };
            fldStack.Children.Add(folderBox);

            var fldBtns = new StackPanel { Orientation = Orientation.Horizontal };
            var browseBtn = new Button
            {
                Style = (Style)dlg.FindResource("FluentSubtleButtonStyle"),
                Content = "浏览选择…",
                Margin = new Thickness(0, 0, 8, 0)
            };
            browseBtn.Click += (s, e) =>
            {
                using (var fbd = new WF.FolderBrowserDialog())
                {
                    fbd.Description = "选择灯效 (.html) 加载文件夹";
                    if (Directory.Exists(_effectsRoot)) fbd.SelectedPath = _effectsRoot;
                    if (fbd.ShowDialog() == WF.DialogResult.OK && !string.IsNullOrWhiteSpace(fbd.SelectedPath))
                    {
                        folderBox.Text = fbd.SelectedPath;
                        ChangeEffectsFolder(fbd.SelectedPath);
                    }
                }
            };
            fldBtns.Children.Add(browseBtn);

            var openFldBtn = new Button
            {
                Style = (Style)dlg.FindResource("FluentSubtleButtonStyle"),
                Content = "打开文件夹",
                Margin = new Thickness(0, 0, 8, 0)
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
            fldBtns.Children.Add(openFldBtn);

            var resetFldBtn = new Button
            {
                Style = (Style)dlg.FindResource("FluentSubtleButtonStyle"),
                Content = "恢复默认目录"
            };
            resetFldBtn.Click += (s, e) =>
            {
                string def = RgbAppSettings.DefaultEffectsFolder;
                folderBox.Text = def;
                ChangeEffectsFolder(def);
            };
            fldBtns.Children.Add(resetFldBtn);

            fldStack.Children.Add(fldBtns);
            folderCard.Child = fldStack;
            root.Children.Add(folderCard);

            // --- Section 3: Device Plugins (Route A) ---
            root.Children.Add(new TextBlock
            {
                Text = "设备扩展插件",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushTextPrimary,
                Margin = new Thickness(0, 0, 0, 8)
            });

            var plugCard = MakeCard(new Thickness(14, 10, 14, 10));
            var plugStack = new StackPanel();
            var plugInfoText = new TextBlock
            {
                FontSize = 11.5,
                Foreground = BrushTextSecondary,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            };
            Action refreshPluginSummary = () =>
            {
                var errs = new List<string>();
                if (_deviceMgr != null)
                {
                    foreach (string note in _deviceMgr.PluginNotes)
                    {
                        if (note.StartsWith("[失败]") || note.StartsWith("[异常]"))
                            errs.Add(note);
                    }
                }
                plugInfoText.Text = errs.Count > 0
                    ? ("部分插件加载失败：\n" + string.Join("\n", errs))
                    : "将设备驱动脚本 (.cs) 放入 Plugins 目录后，点击「重新扫描插件」即可生效。";
                plugInfoText.Foreground = errs.Count > 0 ? BrushRed : BrushTextSecondary;
            };
            refreshPluginSummary();
            plugStack.Children.Add(plugInfoText);

            var plugBtns = new StackPanel { Orientation = Orientation.Horizontal };
            var openPlugBtn = new Button
            {
                Style = (Style)dlg.FindResource("FluentSubtleButtonStyle"),
                Content = "打开 Plugins 目录",
                Margin = new Thickness(0, 0, 8, 0)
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
            plugBtns.Children.Add(openPlugBtn);

            var rescanPlugBtn = new Button
            {
                Style = (Style)dlg.FindResource("FluentSubtleButtonStyle"),
                Content = "重新扫描插件"
            };
            rescanPlugBtn.Click += (s, e) =>
            {
                if (_deviceMgr != null) _deviceMgr.LoadPlugins(_pluginsDir, _baseDir);
                RebuildDevicePills();
                refreshPluginSummary();
            };
            plugBtns.Children.Add(rescanPlugBtn);

            plugStack.Children.Add(plugBtns);
            plugCard.Child = plugStack;
            root.Children.Add(plugCard);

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
