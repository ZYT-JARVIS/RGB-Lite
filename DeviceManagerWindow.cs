using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using WF = System.Windows.Forms;

namespace RgbLite
{
    /// <summary>
    /// SignalRGB-style Hardware & Sub-Device Manager (YICO 8 channels + Seek + RAM + Custom/JSON Component Picker).
    /// </summary>
    public sealed class DeviceManagerWindow : Window
    {
        const int YicoChannelMaxLeds = 132;
        const int YicoTotalMaxLeds = 1024;

        readonly ChassisLayout _layout;
        readonly DeviceManager _deviceMgr;
        readonly RgbAppSettings _settings;
        readonly string _baseDir;
        readonly Action _onLayoutChanged;
        readonly Action<int> _onSeekChannelChanged;
        readonly Action _onRescanPlugins;

        int _activeSeekChannel;
        string _selectedDeviceKind = "yico";
        string _modelReloadNotice = "";

        string _onboardTargetId = "all";
        int _onboardModeId = 1;
        string _onboardHex = "#FF1800";
        byte _onboardSpeed = 2;
        byte _onboardDirection = 0;
        string _onboardStatusText = "";
        bool _onboardStatusIsError;

        readonly StackPanel _deviceListPanel;
        readonly TextBlock _detailTitleText;
        readonly TextBlock _detailSubText;
        readonly Button _stopSeekBtn;
        readonly StackPanel _detailBodyPanel;

        static readonly SolidColorBrush BrushGreen = Freeze(new SolidColorBrush(Color.FromRgb(46, 178, 114)));
        static readonly SolidColorBrush BrushAmber = Freeze(new SolidColorBrush(Color.FromRgb(225, 165, 42)));
        static readonly SolidColorBrush BrushRed   = Freeze(new SolidColorBrush(Color.FromRgb(232, 86, 84)));
        static readonly SolidColorBrush BrushGold  = Freeze(new SolidColorBrush(Color.FromRgb(255, 208, 0)));

        static T Freeze<T>(T f) where T : Freezable { if (f.CanFreeze) f.Freeze(); return f; }

        public DeviceManagerWindow(
            Window owner,
            ChassisLayout layout,
            DeviceManager deviceMgr,
            RgbAppSettings settings,
            string baseDir,
            Action onLayoutChanged,
            Action<int> onSeekChannelChanged,
            Action onRescanPlugins)
        {
            _layout = layout;
            _deviceMgr = deviceMgr;
            _settings = settings;
            _baseDir = baseDir;
            _onLayoutChanged = onLayoutChanged;
            _onSeekChannelChanged = onSeekChannelChanged;
            _onRescanPlugins = onRescanPlugins;

            Owner = owner;
            if (owner != null && owner.Icon != null) Icon = owner.Icon;
            Title = "设备管理 — 控制器通道与组件配置";
            Width = 880;
            Height = 600;
            MinWidth = 760;
            MinHeight = 500;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            FontFamily = owner != null ? owner.FontFamily : new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI");

            ThemeManager.InstallResources(this);
            SetResourceReference(BackgroundProperty, "WindowFallbackBgBrush");
            SourceInitialized += (s, e) => ThemeManager.ApplyBackdropToWindow(this);
            KeyDown += (s, e) => { if (e.Key == Key.Escape) Close(); };
            Closed += (s, e) =>
            {
                bool needResync = false;
                if (_activeSeekChannel != 0)
                {
                    _activeSeekChannel = 0;
                    needResync = true;
                }
                if (RestoreAllOnboardPreviews())
                    needResync = true;
                if (needResync && _onSeekChannelChanged != null)
                    _onSeekChannelChanged(0);
            };

            var root = new Grid { Margin = new Thickness(16, 12, 16, 16) };
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // =========================================================
            // LEFT: Physical Hardware Devices
            // =========================================================
            var leftCard = MakeCard(new Thickness(12));
            var leftGrid = new Grid();
            leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var leftTitle = new TextBlock { Text = "硬件设备", FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 0, 0, 10) };
            leftTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            Grid.SetRow(leftTitle, 0);
            leftGrid.Children.Add(leftTitle);

            var devScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            _deviceListPanel = new StackPanel();
            devScroll.Content = _deviceListPanel;
            Grid.SetRow(devScroll, 1);
            leftGrid.Children.Add(devScroll);

            var rescanBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "↻ 重新扫描硬件插件",
                Height = 30,
                Margin = new Thickness(0, 10, 0, 0)
            };
            rescanBtn.Click += (s, e) =>
            {
                RestoreAllOnboardPreviews();
                if (_onRescanPlugins != null) _onRescanPlugins();
                RebuildAll();
            };
            Grid.SetRow(rescanBtn, 2);
            leftGrid.Children.Add(rescanBtn);

            leftCard.Child = leftGrid;
            Grid.SetColumn(leftCard, 0);
            root.Children.Add(leftCard);

            // =========================================================
            // RIGHT: Channel & Sub-Device Editor
            // =========================================================
            var rightCard = MakeCard(new Thickness(14));
            var rightGrid = new Grid();
            rightGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var detailHdr = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            detailHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            detailHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var hdrCol = new StackPanel();
            _detailTitleText = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold };
            _detailTitleText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            _detailSubText = new TextBlock { FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0) };
            _detailSubText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            hdrCol.Children.Add(_detailTitleText);
            hdrCol.Children.Add(_detailSubText);
            detailHdr.Children.Add(hdrCol);

            _stopSeekBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "停止定位闪烁",
                Height = 28,
                Visibility = Visibility.Collapsed,
                VerticalAlignment = VerticalAlignment.Center
            };
            _stopSeekBtn.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
            _stopSeekBtn.Click += (s, e) => ToggleSeekChannel(0);
            Grid.SetColumn(_stopSeekBtn, 1);
            detailHdr.Children.Add(_stopSeekBtn);

            Grid.SetRow(detailHdr, 0);
            rightGrid.Children.Add(detailHdr);

            var bodyScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            _detailBodyPanel = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
            bodyScroll.Content = _detailBodyPanel;
            Grid.SetRow(bodyScroll, 1);
            rightGrid.Children.Add(bodyScroll);

            rightCard.Child = rightGrid;
            Grid.SetColumn(rightCard, 2);
            root.Children.Add(rightCard);

            Content = root;
            RebuildAll();
        }

        void RebuildAll()
        {
            RebuildDeviceList();
            RebuildDetailPanel();
        }

        void RebuildDeviceList()
        {
            _deviceListPanel.Children.Clear();
            var devs = _deviceMgr != null ? _deviceMgr.Devices : new List<IRgbDevice>();

            // Always ensure YICO and RAM entries appear so user can edit layouts even if hardware is temporarily unplugged
            bool hasYico = false, hasRam = false;
            foreach (var d in devs)
            {
                if (d.Kind == "yico") hasYico = true;
                if (d.Kind == "ram") hasRam = true;
            }

            // Sort YICO first, then RAM, then external plugins
            var entries = new List<Tuple<string, string, string, bool>>();
            if (hasYico)
            {
                foreach (var d in devs) if (d.Kind == "yico") entries.Add(Tuple.Create("yico", d.DisplayName, _layout.TotalYicoLeds() + " / " + YicoTotalMaxLeds + " LED", d.IsConnected));
            }
            else
            {
                entries.Add(Tuple.Create("yico", "YICO 08 ELITE", _layout.TotalYicoLeds() + " LED (离线编辑)", false));
            }

            if (hasRam)
            {
                foreach (var d in devs) if (d.Kind == "ram") entries.Add(Tuple.Create("ram", d.DisplayName, _layout.TotalRamLeds() + " LED", d.IsConnected));
            }
            else
            {
                entries.Add(Tuple.Create("ram", "ENE DDR5 内存", _layout.TotalRamLeds() + " LED (离线编辑)", false));
            }

            foreach (var d in devs)
            {
                if (d.Kind == "yico" || d.Kind == "ram") continue;
                int cnt = CountLedsByKind(d.Kind);
                entries.Add(Tuple.Create(d.Kind, d.DisplayName, cnt + " LED", d.IsConnected));
            }

            foreach (var item in entries)
            {
                string kind = item.Item1;
                bool isSel = string.Equals(_selectedDeviceKind, kind, StringComparison.OrdinalIgnoreCase);

                var card = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 9, 10, 9),
                    Margin = new Thickness(0, 0, 0, 6),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand
                };
                if (isSel)
                {
                    card.SetResourceReference(Border.BackgroundProperty, "ListSelectedBrush");
                    card.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
                }
                else
                {
                    card.SetResourceReference(Border.BackgroundProperty, "SubTileBgBrush");
                    card.SetResourceReference(Border.BorderBrushProperty, "SubTileBorderBrush");
                }

                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var dot = new Border
                {
                    Width = 8, Height = 8, CornerRadius = new CornerRadius(4),
                    Background = item.Item4 ? BrushGreen : (kind == "ram" ? BrushAmber : BrushRed),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 9, 0)
                };
                g.Children.Add(dot);

                var txt = new StackPanel();
                var nameTb = new TextBlock { Text = item.Item2, FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
                nameTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
                var subTb = new TextBlock { Text = item.Item3, FontSize = 11, Margin = new Thickness(0, 2, 0, 0) };
                subTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                txt.Children.Add(nameTb);
                txt.Children.Add(subTb);
                Grid.SetColumn(txt, 1);
                g.Children.Add(txt);

                card.Child = g;
                card.MouseLeftButtonDown += (s, e) =>
                {
                    _selectedDeviceKind = kind;
                    RebuildAll();
                };
                _deviceListPanel.Children.Add(card);
            }
        }

        void RebuildDetailPanel()
        {
            _detailBodyPanel.Children.Clear();
            _stopSeekBtn.Visibility = _activeSeekChannel > 0 ? Visibility.Visible : Visibility.Collapsed;

            if (_selectedDeviceKind == "yico")
                BuildYicoChannelsView();
            else if (_selectedDeviceKind == "ram")
                BuildRamView();
            else
                BuildGenericPluginView(_selectedDeviceKind);
        }

        void BuildYicoChannelsView()
        {
            int total = _layout.TotalYicoLeds();
            _detailTitleText.Text = "YICO 08 ELITE · 8 通道子设备管理";
            _detailSubText.Text = string.Format("总计 {0} / {1} LED · 单通道上限 {2} LED · 每个设备均绑定独立 Components\\*.json 模型",
                total, YicoTotalMaxLeds, YicoChannelMaxLeds);

            // Standalone Components library toolbar
            var toolsBar = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };

            var openCompBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "打开 Components 模型目录",
                Height = 27,
                FontSize = 11.5,
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(0, 0, 8, 4),
                ToolTip = "打开本地 Components 文件夹，直接放入或编辑 SignalRGB 兼容的 .json 布局文件"
            };
            openCompBtn.Click += (s, e) =>
            {
                try
                {
                    string compDir = ChassisLayout.GetComponentsDir(_baseDir);
                    if (!Directory.Exists(compDir)) Directory.CreateDirectory(compDir);
                    Process.Start("explorer.exe", compDir);
                }
                catch { }
            };
            toolsBar.Children.Add(openCompBtn);

            var reloadBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "↻ 重载模型 JSON",
                Height = 27,
                FontSize = 11.5,
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(0, 0, 10, 4),
                ToolTip = "手动编辑了 Components\\*.json 后，点此立即刷新全部引用设备的灯珠坐标（保留画布摆位）"
            };
            reloadBtn.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
            reloadBtn.Click += (s, e) =>
            {
                int cnt = _layout.ReloadModelsFromDisk(_baseDir);
                _modelReloadNotice = string.Format("已重载 {0} 个设备的本地模型 JSON（画布摆位已保留）", cnt);
                NotifyLayoutChanged(true);
            };
            toolsBar.Children.Add(reloadBtn);

            if (!string.IsNullOrEmpty(_modelReloadNotice))
            {
                toolsBar.Children.Add(new TextBlock
                {
                    Text = _modelReloadNotice,
                    FontSize = 11.5,
                    Foreground = BrushGreen,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 4)
                });
            }
            _detailBodyPanel.Children.Add(toolsBar);

            for (int ch = 1; ch <= 8; ch++)
            {
                int chNum = ch;
                var comps = GetYicoChannelComponents(chNum);
                int chLeds = 0;
                foreach (var c in comps) chLeds += c.LedCount;
                bool isSeeking = (_activeSeekChannel == chNum);

                var chCard = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(12, 9, 12, 9),
                    Margin = new Thickness(0, 0, 0, 8)
                };
                chCard.SetResourceReference(Border.BackgroundProperty, "SubTileBgBrush");
                chCard.SetResourceReference(Border.BorderBrushProperty, isSeeking ? "AccentBrush" : "SubTileBorderBrush");

                var chStack = new StackPanel();

                // Channel Header Row
                var hdr = new Grid();
                hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var leftInfo = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var chLbl = new TextBlock
                {
                    Text = "Channel " + chNum,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                };
                chLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
                leftInfo.Children.Add(chLbl);

                var badgeText = comps.Count == 0
                    ? "空闲"
                    : string.Format("{0} 个设备 · {1} / {2} LED", comps.Count, chLeds, YicoChannelMaxLeds);
                var badge = new TextBlock
                {
                    Text = badgeText,
                    FontSize = 11.5,
                    Margin = new Thickness(10, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                if (chLeds > YicoChannelMaxLeds) badge.Foreground = BrushRed;
                else badge.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                leftInfo.Children.Add(badge);

                hdr.Children.Add(leftInfo);

                var chBtns = new StackPanel { Orientation = Orientation.Horizontal };
                var seekBtn = new Button
                {
                    Style = (Style)FindResource("FluentSubtleButtonStyle"),
                    Content = isSeeking ? "● 定位中" : "定位",
                    Height = 25,
                    FontSize = 11.5,
                    Padding = new Thickness(9, 0, 9, 0),
                    Margin = new Thickness(0, 0, 6, 0),
                    ToolTip = "点亮此通道为闪烁青色，便于核对机箱物理接线"
                };
                if (isSeeking) seekBtn.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
                seekBtn.Click += (s, e) => ToggleSeekChannel(isSeeking ? 0 : chNum);
                chBtns.Children.Add(seekBtn);

                var addBtn = new Button
                {
                    Style = (Style)FindResource("FluentSubtleButtonStyle"),
                    Content = "＋ 添加设备",
                    Height = 25,
                    FontSize = 11.5,
                    Padding = new Thickness(9, 0, 9, 0)
                };
                addBtn.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
                addBtn.Click += (s, e) => OpenAddComponentDialog("yico", chNum);
                chBtns.Children.Add(addBtn);

                Grid.SetColumn(chBtns, 1);
                hdr.Children.Add(chBtns);
                chStack.Children.Add(hdr);

                // Attached Components List
                if (comps.Count > 0)
                {
                    var listSp = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
                    for (int i = 0; i < comps.Count; i++)
                    {
                        listSp.Children.Add(BuildComponentRow(comps[i], i, comps.Count, true));
                    }
                    chStack.Children.Add(listSp);
                }

                chCard.Child = chStack;
                _detailBodyPanel.Children.Add(chCard);
            }

            AppendOnboardCardIfSupported("yico");
        }

        void BuildRamView()
        {
            var rams = new List<LedComponent>();
            foreach (var c in _layout.Components) if (c.Kind == "ram") rams.Add(c);

            _detailTitleText.Text = "ENE DDR5 内存条管理";
            _detailSubText.Text = string.Format("当前已配置 {0} 条内存（共 {1} LED）· 支持独立亮度、开关与开机默认灯效", rams.Count, _layout.TotalRamLeds());

            var topBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            var addRamBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "＋ 添加内存条槽位 (SMBus)",
                Height = 28
            };
            addRamBtn.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
            addRamBtn.Click += (s, e) => AddRamStickDialog();
            topBar.Children.Add(addRamBtn);
            _detailBodyPanel.Children.Add(topBar);

            if (rams.Count == 0)
            {
                var empty = new TextBlock { Text = "当前未配置内存条，点击上方按钮添加或使用主界面「从 SignalRGB 导入」。", FontSize = 12, Margin = new Thickness(0, 0, 0, 6) };
                empty.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                _detailBodyPanel.Children.Add(empty);
            }
            else
            {
                for (int i = 0; i < rams.Count; i++)
                    _detailBodyPanel.Children.Add(BuildComponentRow(rams[i], i, rams.Count, false));
            }

            AppendRamPowerBehaviorCard();
            AppendOnboardCardIfSupported("ram");
        }

        void AppendRamPowerBehaviorCard()
        {
            if (_settings == null) return;

            var card = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 12, 14, 12),
                Margin = new Thickness(0, 12, 0, 0)
            };
            card.SetResourceReference(Border.BackgroundProperty, "SubTileBgBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "SubTileBorderBrush");

            var sp = new StackPanel();

            var hdr = new TextBlock
            {
                Text = "退出与睡眠行为",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 8)
            };
            hdr.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            sp.Children.Add(hdr);

            // --- Row 1: Exit solid color toggle ---
            var exitRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            exitRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            exitRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var exitTitle = new TextBlock
            {
                Text = "退出软件时保留纯色",
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            };
            exitTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            exitRow.Children.Add(exitTitle);

            var exitToggle = new CheckBox
            {
                Style = (Style)FindResource("FluentToggleStyle"),
                IsChecked = _settings.RamExitSolidEnabled,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(exitToggle, 1);
            exitRow.Children.Add(exitToggle);
            sp.Children.Add(exitRow);

            // --- Row 2: Exit solid color picker ---
            var colorRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 12),
                IsEnabled = _settings.RamExitSolidEnabled,
                Opacity = _settings.RamExitSolidEnabled ? 1.0 : 0.45
            };

            byte cr, cg, cb;
            string initHex = string.IsNullOrWhiteSpace(_settings.RamExitSolidHex) ? "#FF1800" : _settings.RamExitSolidHex;
            if (!ParseHexRgb(initHex, out cr, out cg, out cb)) { cr = 0xFF; cg = 0x18; cb = 0x00; initHex = "#FF1800"; }

            var swatch = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(5),
                Background = new SolidColorBrush(Color.FromRgb(cr, cg, cb)),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 8, 0),
                Cursor = Cursors.Hand
            };
            swatch.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");

            var hexBox = new TextBox
            {
                Style = (Style)FindResource("FluentTextBoxStyle"),
                Text = initHex,
                Width = 96,
                Height = 28,
                Margin = new Thickness(0, 0, 10, 0)
            };

            bool updatingHex = false;
            Action<string> setExitHex = hex =>
            {
                byte nr, ng, nb;
                if (!ParseHexRgb(hex, out nr, out ng, out nb)) return;
                string norm = string.Format("#{0:X2}{1:X2}{2:X2}", nr, ng, nb);
                _settings.RamExitSolidHex = norm;
                swatch.Background = new SolidColorBrush(Color.FromRgb(nr, ng, nb));
                if (!updatingHex)
                {
                    updatingHex = true;
                    hexBox.Text = norm;
                    updatingHex = false;
                }
            };

            hexBox.TextChanged += (s, e) =>
            {
                if (updatingHex) return;
                byte nr, ng, nb;
                if (ParseHexRgb(hexBox.Text, out nr, out ng, out nb))
                {
                    string norm = string.Format("#{0:X2}{1:X2}{2:X2}", nr, ng, nb);
                    _settings.RamExitSolidHex = norm;
                    swatch.Background = new SolidColorBrush(Color.FromRgb(nr, ng, nb));
                }
            };

            swatch.MouseLeftButtonDown += (s, e) =>
            {
                var picker = new FluentColorPickerWindow(this, "内存退出保留纯色", _settings.RamExitSolidHex, this.Resources, liveHex => setExitHex(liveHex));
                picker.ShowDialog();
                if (!string.IsNullOrEmpty(picker.SelectedHex)) setExitHex(picker.SelectedHex);
            };

            colorRow.Children.Add(swatch);
            colorRow.Children.Add(hexBox);

            string[] quickColors = new string[] { "#FF1800", "#00BFFF", "#00E676", "#A855F7", "#FFD000", "#FFFFFF", "#000000" };
            foreach (string qc in quickColors)
            {
                string captured = qc;
                byte qr, qg, qb;
                ParseHexRgb(captured, out qr, out qg, out qb);
                var dot = new Border
                {
                    Width = 18,
                    Height = 18,
                    CornerRadius = new CornerRadius(4),
                    Background = new SolidColorBrush(Color.FromRgb(qr, qg, qb)),
                    BorderThickness = new Thickness(1),
                    Margin = new Thickness(0, 0, 5, 0),
                    Cursor = Cursors.Hand
                };
                dot.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
                dot.MouseLeftButtonDown += (s, e) => setExitHex(captured);
                colorRow.Children.Add(dot);
            }

            exitToggle.Checked += (s, e) =>
            {
                _settings.RamExitSolidEnabled = true;
                colorRow.IsEnabled = true;
                colorRow.Opacity = 1.0;
            };
            exitToggle.Unchecked += (s, e) =>
            {
                _settings.RamExitSolidEnabled = false;
                colorRow.IsEnabled = false;
                colorRow.Opacity = 0.45;
            };

            sp.Children.Add(colorRow);

            // Subtle divider
            var div = new Border { Height = 1, Margin = new Thickness(0, 0, 0, 10) };
            div.SetResourceReference(Border.BackgroundProperty, "SubTileBorderBrush");
            sp.Children.Add(div);

            // --- Row 3: Keep RAM lit during Sleep toggle ---
            var sleepRow = new Grid();
            sleepRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            sleepRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var sleepTitle = new TextBlock
            {
                Text = "系统睡眠时保持常亮",
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            };
            sleepTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            sleepRow.Children.Add(sleepTitle);

            var sleepToggle = new CheckBox
            {
                Style = (Style)FindResource("FluentToggleStyle"),
                IsChecked = _settings.RamKeepLitOnSleep,
                VerticalAlignment = VerticalAlignment.Center
            };
            sleepToggle.Checked += (s, e) => _settings.RamKeepLitOnSleep = true;
            sleepToggle.Unchecked += (s, e) => _settings.RamKeepLitOnSleep = false;
            Grid.SetColumn(sleepToggle, 1);
            sleepRow.Children.Add(sleepToggle);
            sp.Children.Add(sleepRow);

            card.Child = sp;
            _detailBodyPanel.Children.Add(card);
        }

        void BuildGenericPluginView(string kind)
        {
            var comps = new List<LedComponent>();
            foreach (var c in _layout.Components) if (c.Kind == kind) comps.Add(c);

            IRgbDevice pluginDev = null;
            if (_deviceMgr != null)
            {
                foreach (var d in _deviceMgr.Devices)
                    if (string.Equals(d.Kind, kind, StringComparison.OrdinalIgnoreCase)) { pluginDev = d; break; }
            }
            var fixedDev = pluginDev as IFixedGeometryDevice;

            _detailTitleText.Text = pluginDev != null ? (pluginDev.DisplayName + " · 外置设备插件") : ("外置设备插件 · " + kind);
            _detailSubText.Text = string.Format("已配置 {0} 个组件（共 {1} LED）{2}",
                comps.Count, CountLedsByKind(kind),
                pluginDev != null ? (" · 状态：" + pluginDev.StatusText) : "");

            var topBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            if (fixedDev != null)
            {
                if (comps.Count == 0)
                {
                    var addDefBtn = new Button
                    {
                        Style = (Style)FindResource("FluentSubtleButtonStyle"),
                        Content = "＋ 添加内置默认灯珠布局",
                        Height = 28
                    };
                    addDefBtn.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
                    addDefBtn.Click += (s, e) =>
                    {
                        var def = fixedDev.CreateDefaultComponent();
                        if (def != null)
                        {
                            _layout.Components.Add(def);
                            NotifyLayoutChanged(true);
                        }
                    };
                    topBar.Children.Add(addDefBtn);
                }
            }
            else
            {
                var addBtn = new Button
                {
                    Style = (Style)FindResource("FluentSubtleButtonStyle"),
                    Content = "＋ 添加设备组件",
                    Height = 28
                };
                addBtn.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
                addBtn.Click += (s, e) => OpenAddComponentDialog(kind, 0);
                topBar.Children.Add(addBtn);
            }
            if (topBar.Children.Count > 0)
                _detailBodyPanel.Children.Add(topBar);

            for (int i = 0; i < comps.Count; i++)
                _detailBodyPanel.Children.Add(BuildComponentRow(comps[i], i, comps.Count, false));

            AppendOnboardCardIfSupported(kind);
        }

        bool RestoreAllOnboardPreviews()
        {
            bool any = false;
            if (_deviceMgr == null) return false;
            foreach (var d in _deviceMgr.Devices)
            {
                var ob = d as IOnboardLightingDevice;
                if (ob != null && ob.IsOnboardPreviewActive)
                {
                    string ignored;
                    ob.RestoreDirectMode(out ignored);
                    any = true;
                }
            }
            return any;
        }

        void AppendOnboardCardIfSupported(string kind)
        {
            if (_deviceMgr == null) return;
            IRgbDevice targetDev = null;
            IOnboardLightingDevice onboard = null;
            foreach (var d in _deviceMgr.Devices)
            {
                if (string.Equals(d.Kind, kind, StringComparison.OrdinalIgnoreCase))
                {
                    var ob = d as IOnboardLightingDevice;
                    if (ob != null) { targetDev = d; onboard = ob; break; }
                }
            }
            if (targetDev == null || onboard == null) return;

            var modes = onboard.SupportedOnboardModes;
            if (modes == null || modes.Length == 0) return;

            var targets = onboard.OnboardTargets;
            OnboardTargetOption selectedTarget = null;
            if (targets != null && targets.Length > 0)
            {
                selectedTarget = targets[0];
                foreach (var t in targets)
                {
                    if (string.Equals(t.TargetId, _onboardTargetId, StringComparison.OrdinalIgnoreCase))
                    {
                        selectedTarget = t;
                        break;
                    }
                }
                _onboardTargetId = selectedTarget.TargetId;
            }

            OnboardModeOption selectedMode = modes[0];
            foreach (var m in modes)
            {
                if (m.ModeId == _onboardModeId) { selectedMode = m; break; }
            }
            _onboardModeId = selectedMode.ModeId;

            bool isPreviewing = onboard.IsOnboardPreviewActive;
            bool connected = targetDev.IsConnected;

            var card = new Border
            {
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 11, 14, 12),
                Margin = new Thickness(0, 12, 0, 4)
            };
            card.SetResourceReference(Border.BackgroundProperty, "SubTileBgBrush");
            card.SetResourceReference(Border.BorderBrushProperty, isPreviewing ? "AccentBrush" : "SubTileBorderBrush");

            var sp = new StackPanel();

            // Header row
            var hdr = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleWrap = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var titleTb = new TextBlock
            {
                Text = string.IsNullOrEmpty(onboard.OnboardTitle) ? "板载与开机默认灯效" : onboard.OnboardTitle,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            titleTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            titleWrap.Children.Add(titleTb);

            if (!connected)
            {
                titleWrap.Children.Add(new TextBlock
                {
                    Text = "· 设备未就绪（" + targetDev.StatusText + "）",
                    FontSize = 11.5,
                    Foreground = BrushAmber,
                    Margin = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            else if (isPreviewing)
            {
                var pvBadge = new TextBlock
                {
                    Text = "· 正在临时预览硬件模式",
                    FontSize = 11.5,
                    Margin = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                pvBadge.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
                titleWrap.Children.Add(pvBadge);
            }
            hdr.Children.Add(titleWrap);

            if (isPreviewing)
            {
                var restoreBtn = new Button
                {
                    Style = (Style)FindResource("FluentSubtleButtonStyle"),
                    Content = "恢复软件同步",
                    Height = 25,
                    FontSize = 11.5,
                    Padding = new Thickness(10, 0, 10, 0)
                };
                restoreBtn.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
                restoreBtn.Click += (s, e) =>
                {
                    string msg;
                    bool ok = onboard.RestoreDirectMode(out msg);
                    _onboardStatusText = msg;
                    _onboardStatusIsError = !ok;
                    if (_onSeekChannelChanged != null) _onSeekChannelChanged(0);
                    RebuildDetailPanel();
                };
                Grid.SetColumn(restoreBtn, 1);
                hdr.Children.Add(restoreBtn);
            }
            sp.Children.Add(hdr);

            // Row 1: Target selector (when multiple sticks/zones exist) + Mode + Speed + Direction
            var modeRow = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };

            if (targets != null && targets.Length > 1)
            {
                var tgtGroup = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 4) };
                var tgtLbl = new TextBlock { Text = "生效对象", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                tgtLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                var tgtCombo = new ComboBox
                {
                    Style = (Style)FindResource("FluentComboBoxStyle"),
                    Width = 200,
                    Height = 28,
                    IsEnabled = connected
                };
                int selTgtIdx = 0;
                for (int i = 0; i < targets.Length; i++)
                {
                    tgtCombo.Items.Add(targets[i].Name);
                    if (selectedTarget != null && string.Equals(targets[i].TargetId, selectedTarget.TargetId, StringComparison.OrdinalIgnoreCase))
                        selTgtIdx = i;
                }
                tgtCombo.SelectedIndex = selTgtIdx;
                tgtCombo.SelectionChanged += (s, e) =>
                {
                    if (tgtCombo.SelectedIndex >= 0 && tgtCombo.SelectedIndex < targets.Length)
                    {
                        _onboardTargetId = targets[tgtCombo.SelectedIndex].TargetId;
                    }
                };
                tgtGroup.Children.Add(tgtLbl);
                tgtGroup.Children.Add(tgtCombo);
                modeRow.Children.Add(tgtGroup);
            }

            var modeGroup = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 4) };
            var modeLbl = new TextBlock { Text = "开机模式", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            modeLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            var modeCombo = new ComboBox
            {
                Style = (Style)FindResource("FluentComboBoxStyle"),
                Width = 158,
                Height = 28,
                IsEnabled = connected
            };
            int selIdx = 0;
            for (int i = 0; i < modes.Length; i++)
            {
                modeCombo.Items.Add(modes[i].Name);
                if (modes[i].ModeId == selectedMode.ModeId) selIdx = i;
            }
            modeCombo.SelectedIndex = selIdx;
            modeCombo.SelectionChanged += (s, e) =>
            {
                if (modeCombo.SelectedIndex >= 0 && modeCombo.SelectedIndex < modes.Length)
                {
                    _onboardModeId = modes[modeCombo.SelectedIndex].ModeId;
                    RebuildDetailPanel();
                }
            };
            modeGroup.Children.Add(modeLbl);
            modeGroup.Children.Add(modeCombo);
            modeRow.Children.Add(modeGroup);

            if (selectedMode.SupportsSpeed)
            {
                var spdGroup = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 4) };
                var spdLbl = new TextBlock { Text = "速度", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                spdLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                var spdCombo = new ComboBox
                {
                    Style = (Style)FindResource("FluentComboBoxStyle"),
                    Width = 88,
                    Height = 28,
                    IsEnabled = connected
                };
                string[] spdNames = new string[] { "极快", "较快", "标准", "较慢", "极慢" };
                for (int i = 0; i < spdNames.Length; i++) spdCombo.Items.Add(spdNames[i]);
                spdCombo.SelectedIndex = Math.Max(0, Math.Min(4, (int)_onboardSpeed));
                spdCombo.SelectionChanged += (s, e) =>
                {
                    if (spdCombo.SelectedIndex >= 0) _onboardSpeed = (byte)spdCombo.SelectedIndex;
                };
                spdGroup.Children.Add(spdLbl);
                spdGroup.Children.Add(spdCombo);
                modeRow.Children.Add(spdGroup);
            }

            if (selectedMode.SupportsDirection)
            {
                var dirGroup = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 4) };
                var dirLbl = new TextBlock { Text = "方向", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                dirLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                var dirCombo = new ComboBox
                {
                    Style = (Style)FindResource("FluentComboBoxStyle"),
                    Width = 84,
                    Height = 28,
                    IsEnabled = connected
                };
                dirCombo.Items.Add("正向");
                dirCombo.Items.Add("反向");
                dirCombo.SelectedIndex = _onboardDirection == 1 ? 1 : 0;
                dirCombo.SelectionChanged += (s, e) =>
                {
                    if (dirCombo.SelectedIndex >= 0) _onboardDirection = (byte)dirCombo.SelectedIndex;
                };
                dirGroup.Children.Add(dirLbl);
                dirGroup.Children.Add(dirCombo);
                modeRow.Children.Add(dirGroup);
            }

            sp.Children.Add(modeRow);

            // Row 2: Color picker (only when mode supports color)
            if (selectedMode.SupportsColor)
            {
                var colorRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 12) };
                var colLbl = new TextBlock { Text = "开机颜色", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                colLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                colorRow.Children.Add(colLbl);

                byte cr, cg, cb;
                ParseHexRgb(_onboardHex, out cr, out cg, out cb);

                var swatch = new Border
                {
                    Width = 28,
                    Height = 28,
                    CornerRadius = new CornerRadius(5),
                    Background = new SolidColorBrush(Color.FromRgb(cr, cg, cb)),
                    BorderThickness = new Thickness(1),
                    Margin = new Thickness(0, 0, 8, 0),
                    Cursor = connected ? Cursors.Hand : Cursors.Arrow,
                    ToolTip = "点击打开色盘自由选色"
                };
                swatch.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");

                var hexBox = new TextBox
                {
                    Style = (Style)FindResource("FluentTextBoxStyle"),
                    Text = _onboardHex,
                    Width = 96,
                    Height = 28,
                    Margin = new Thickness(0, 0, 10, 0),
                    IsEnabled = connected
                };

                bool updatingHex = false;
                Action<string> setHex = hex =>
                {
                    byte nr, ng, nb;
                    if (!ParseHexRgb(hex, out nr, out ng, out nb)) return;
                    _onboardHex = string.Format("#{0:X2}{1:X2}{2:X2}", nr, ng, nb);
                    swatch.Background = new SolidColorBrush(Color.FromRgb(nr, ng, nb));
                    if (!updatingHex)
                    {
                        updatingHex = true;
                        hexBox.Text = _onboardHex;
                        updatingHex = false;
                    }
                };

                hexBox.TextChanged += (s, e) =>
                {
                    if (updatingHex) return;
                    byte nr, ng, nb;
                    if (ParseHexRgb(hexBox.Text, out nr, out ng, out nb))
                    {
                        _onboardHex = string.Format("#{0:X2}{1:X2}{2:X2}", nr, ng, nb);
                        swatch.Background = new SolidColorBrush(Color.FromRgb(nr, ng, nb));
                    }
                };

                swatch.MouseLeftButtonDown += (s, e) =>
                {
                    if (!connected) return;
                    var picker = new FluentColorPickerWindow(this, "内存开机灯效", _onboardHex, this.Resources, liveHex => setHex(liveHex));
                    picker.ShowDialog();
                    if (!string.IsNullOrEmpty(picker.SelectedHex)) setHex(picker.SelectedHex);
                };

                colorRow.Children.Add(swatch);
                colorRow.Children.Add(hexBox);

                // Quick swatches
                string[] quickColors = new string[] { "#FF1800", "#00BFFF", "#FF2400", "#00E676", "#A855F7", "#FFD000", "#FFFFFF" };
                foreach (string qc in quickColors)
                {
                    string captured = qc;
                    byte qr, qg, qb;
                    ParseHexRgb(captured, out qr, out qg, out qb);
                    var dot = new Border
                    {
                        Width = 18,
                        Height = 18,
                        CornerRadius = new CornerRadius(4),
                        Background = new SolidColorBrush(Color.FromRgb(qr, qg, qb)),
                        BorderThickness = new Thickness(1),
                        Margin = new Thickness(0, 0, 5, 0),
                        Cursor = connected ? Cursors.Hand : Cursors.Arrow,
                        ToolTip = captured
                    };
                    dot.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
                    dot.MouseLeftButtonDown += (s, e) => { if (connected) setHex(captured); };
                    colorRow.Children.Add(dot);
                }

                sp.Children.Add(colorRow);
            }

            // Row 3: Action Buttons
            var actionRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };

            var previewBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "临时预览（不写 Flash）",
                Height = 29,
                Padding = new Thickness(12, 0, 12, 0),
                Margin = new Thickness(0, 0, 8, 0),
                IsEnabled = connected
            };
            previewBtn.Click += (s, e) =>
            {
                byte pr, pg, pb;
                ParseHexRgb(_onboardHex, out pr, out pg, out pb);
                string msg;
                bool ok = onboard.ApplyOnboardEffect(_onboardTargetId, selectedMode.ModeId, pr, pg, pb, _onboardSpeed, _onboardDirection, false, out msg);
                _onboardStatusText = msg;
                _onboardStatusIsError = !ok;
                RebuildDetailPanel();
            };
            actionRow.Children.Add(previewBtn);

            var flashBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "写入开机默认 (Flash)",
                Height = 29,
                FontWeight = FontWeights.SemiBold,
                Padding = new Thickness(14, 0, 14, 0),
                IsEnabled = connected
            };
            flashBtn.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
            flashBtn.Click += (s, e) =>
            {
                byte fr, fg, fb;
                ParseHexRgb(_onboardHex, out fr, out fg, out fb);
                string targetDisplay = "全部设备";
                if (targets != null)
                {
                    foreach (var t in targets)
                    {
                        if (string.Equals(t.TargetId, _onboardTargetId, StringComparison.OrdinalIgnoreCase))
                        {
                            targetDisplay = t.Name;
                            break;
                        }
                    }
                }
                string summary = selectedMode.SupportsColor
                    ? string.Format("对象：{0}\n模式：{1}\n颜色：#{2:X2}{3:X2}{4:X2}", targetDisplay, selectedMode.Name, fr, fg, fb)
                    : string.Format("对象：{0}\n模式：{1}", targetDisplay, selectedMode.Name);
                var confirm = MessageBox.Show(
                    this,
                    summary + "\n\n即将把此灯效写入所选内存条的板载 Flash（下次开机 / 进系统前默认生效）。\n写入完成后会自动切回 RgbLite 软件实时同步。\n\n确定写入吗？",
                    "确认写入板载 Flash",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (confirm != MessageBoxResult.Yes) return;

                string msg;
                bool ok = onboard.ApplyOnboardEffect(_onboardTargetId, selectedMode.ModeId, fr, fg, fb, _onboardSpeed, _onboardDirection, true, out msg);
                _onboardStatusText = msg;
                _onboardStatusIsError = !ok;
                if (ok && _onSeekChannelChanged != null) _onSeekChannelChanged(0);
                RebuildDetailPanel();
            };
            actionRow.Children.Add(flashBtn);

            sp.Children.Add(actionRow);

            // Row 4: Operation result message
            if (!string.IsNullOrEmpty(_onboardStatusText))
            {
                sp.Children.Add(new TextBlock
                {
                    Text = _onboardStatusText,
                    FontSize = 11.5,
                    Foreground = _onboardStatusIsError ? BrushRed : BrushGreen,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 6)
                });
            }

            // Row 5: Safety note
            if (!string.IsNullOrEmpty(onboard.OnboardNote))
            {
                var noteTb = new TextBlock
                {
                    Text = onboard.OnboardNote,
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap
                };
                noteTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                sp.Children.Add(noteTb);
            }

            card.Child = sp;
            _detailBodyPanel.Children.Add(card);
        }

        static bool ParseHexRgb(string hex, out byte r, out byte g, out byte b)
        {
            r = 0xFF; g = 0x18; b = 0x00;
            if (string.IsNullOrWhiteSpace(hex)) return false;
            string s = hex.Trim();
            if (s.StartsWith("#")) s = s.Substring(1);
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

        Border BuildComponentRow(LedComponent comp, int indexInGroup, int groupCount, bool allowReorder)
        {
            var rowCard = new Border
            {
                CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(9, 7, 9, 7),
                Margin = new Thickness(0, 4, 0, 0)
            };
            rowCard.SetResourceReference(Border.BackgroundProperty, "CardBgBrush");
            rowCard.SetResourceReference(Border.BorderBrushProperty, "SubTileBorderBrush");

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Mini LED preview
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Name & info
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Brightness
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Enable + Actions

            // Mini vector thumbnail
            var thumbBezel = new Border
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(Color.FromRgb(14, 16, 22)),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            thumbBezel.SetResourceReference(Border.BorderBrushProperty, "SubTileBorderBrush");
            var thumbCanvas = new Canvas { Width = 28, Height = 28 };
            DrawLedPreview(thumbCanvas, comp.Width, comp.Height, comp.LocalCoords, 28, 28, 1.8, false);
            thumbBezel.Child = thumbCanvas;
            g.Children.Add(thumbBezel);

            // Name & sub-info
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            var nameTb = new TextBlock { Text = comp.Name, FontSize = 12.5, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis };
            nameTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            info.Children.Add(nameTb);
            Grid.SetColumn(info, 1);
            g.Children.Add(info);

            // Per-device brightness slider
            var brPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            var brVal = new TextBlock { Text = comp.Brightness + "%", FontSize = 11, Width = 32, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            brVal.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            var brSlider = new Slider
            {
                Style = (Style)FindResource("FluentSliderStyle"),
                Width = 74, Minimum = 0, Maximum = 100, Value = Math.Max(0, Math.Min(100, comp.Brightness)),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "该设备独立亮度"
            };
            brSlider.ValueChanged += (s, e) =>
            {
                comp.Brightness = (int)Math.Round(brSlider.Value);
                brVal.Text = comp.Brightness + "%";
                NotifyLayoutChanged(false);
            };
            brPanel.Children.Add(brVal);
            brPanel.Children.Add(brSlider);
            Grid.SetColumn(brPanel, 2);
            g.Children.Add(brPanel);

            // Toggle + Reorder + Rename + Delete
            var act = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var enToggle = new CheckBox
            {
                Style = (Style)FindResource("FluentToggleStyle"),
                IsChecked = comp.Enabled,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                ToolTip = "启用 / 单独关闭该设备灯光"
            };
            enToggle.Checked += (s, e) => { comp.Enabled = true; NotifyLayoutChanged(false); };
            enToggle.Unchecked += (s, e) => { comp.Enabled = false; NotifyLayoutChanged(false); };
            act.Children.Add(enToggle);

            if (allowReorder && groupCount > 1)
            {
                var upBtn = new Button
                {
                    Style = (Style)FindResource("FluentSubtleButtonStyle"),
                    Content = "↑", Width = 24, Height = 24, Padding = new Thickness(0), Margin = new Thickness(0, 0, 4, 0),
                    IsEnabled = indexInGroup > 0,
                    ToolTip = "上移（调整串联灯珠先后顺序）"
                };
                upBtn.Click += (s, e) => { MoveComponentInChannel(comp, -1); };
                act.Children.Add(upBtn);

                var dnBtn = new Button
                {
                    Style = (Style)FindResource("FluentSubtleButtonStyle"),
                    Content = "↓", Width = 24, Height = 24, Padding = new Thickness(0), Margin = new Thickness(0, 0, 4, 0),
                    IsEnabled = indexInGroup < groupCount - 1,
                    ToolTip = "下移（调整串联灯珠先后顺序）"
                };
                dnBtn.Click += (s, e) => { MoveComponentInChannel(comp, +1); };
                act.Children.Add(dnBtn);
            }

            bool isFixedPlugin = false;
            if (_deviceMgr != null && string.IsNullOrWhiteSpace(comp.ModelFile))
            {
                foreach (var d in _deviceMgr.Devices)
                    if (string.Equals(d.Kind, comp.Kind, StringComparison.OrdinalIgnoreCase) && d is IFixedGeometryDevice)
                    { isFixedPlugin = true; break; }
            }

            if (comp.Kind != "ram" && !isFixedPlugin)
            {
                var swapBtn = new Button
                {
                    Style = (Style)FindResource("FluentSubtleButtonStyle"),
                    Content = "换模型", Height = 24, FontSize = 11, Padding = new Thickness(7, 0, 7, 0), Margin = new Thickness(0, 0, 4, 0),
                    ToolTip = "更换此设备绑定的 .json 灯珠布局模型（保留画布位置、旋转和亮度）"
                };
                swapBtn.Click += (s, e) => ReplaceComponentModelDialog(comp);
                act.Children.Add(swapBtn);
            }

            var renBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "改名", Height = 24, FontSize = 11, Padding = new Thickness(7, 0, 7, 0), Margin = new Thickness(0, 0, 4, 0)
            };
            renBtn.Click += (s, e) =>
            {
                string nextName = PromptSimpleText("重命名设备", "输入新的设备名称：", comp.Name);
                if (!string.IsNullOrWhiteSpace(nextName))
                {
                    comp.Name = nextName.Trim();
                    NotifyLayoutChanged(true);
                }
            };
            act.Children.Add(renBtn);

            var delBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "删除", Height = 24, FontSize = 11, Padding = new Thickness(7, 0, 7, 0),
                Foreground = BrushRed
            };
            delBtn.Click += (s, e) =>
            {
                _layout.Components.Remove(comp);
                NotifyLayoutChanged(true);
            };
            act.Children.Add(delBtn);

            Grid.SetColumn(act, 3);
            g.Children.Add(act);

            rowCard.Child = g;
            return rowCard;
        }

        void MoveComponentInChannel(LedComponent comp, int delta)
        {
            var same = GetYicoChannelComponents(comp.Channel);
            int pos = same.IndexOf(comp);
            int targetPos = pos + delta;
            if (pos < 0 || targetPos < 0 || targetPos >= same.Count) return;

            LedComponent other = same[targetPos];
            int idxA = _layout.Components.IndexOf(comp);
            int idxB = _layout.Components.IndexOf(other);
            if (idxA < 0 || idxB < 0) return;

            _layout.Components[idxA] = other;
            _layout.Components[idxB] = comp;
            NotifyLayoutChanged(true);
        }

        void ToggleSeekChannel(int channel)
        {
            _activeSeekChannel = channel;
            if (_onSeekChannelChanged != null) _onSeekChannelChanged(_activeSeekChannel);
            RebuildDetailPanel();
        }

        void OpenAddComponentDialog(string targetKind, int targetChannel)
        {
            var dlg = new AddComponentDialog(this, _settings, _baseDir, targetKind, targetChannel, null);
            if (dlg.ShowDialog() == true && dlg.ResultModel != null)
            {
                var m = dlg.ResultModel;
                if (targetKind == "yico")
                {
                    int chNow = 0;
                    foreach (var c in GetYicoChannelComponents(targetChannel)) chNow += c.LedCount;
                    if (chNow + m.LedCount > YicoChannelMaxLeds)
                    {
                        MessageBox.Show(
                            string.Format("Channel {0} 添加后将达到 {1} 颗灯珠，超过 YICO 单通道上限 {2} 颗。", targetChannel, chNow + m.LedCount, YicoChannelMaxLeds),
                            "灯珠超限提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                }

                string localCompDir = ChassisLayout.GetComponentsDir(_baseDir);
                string modelFile = ComponentLibrary.EnsureModelInLocalComponents(m, localCompDir);

                string compName = dlg.ResultName;
                if (targetKind == "yico" && !compName.StartsWith("CH" + targetChannel, StringComparison.OrdinalIgnoreCase))
                    compName = string.Format("CH{0} · {1}", targetChannel, compName);

                // Auto-pick a clean visible spot near canvas center (slight stagger so multiple additions don't overlap)
                int count = _layout.Components.Count;
                double defScale = Math.Max(1.5, Math.Min(6.0, Math.Round(45.0 / Math.Max(m.Width, m.Height), 1)));
                var newComp = new LedComponent
                {
                    Id = Guid.NewGuid().ToString(),
                    Name = compName,
                    Kind = targetKind,
                    Channel = targetChannel,
                    ModelFile = modelFile,
                    ModelMissing = false,
                    Width = m.Width,
                    Height = m.Height,
                    LedCount = m.LedCount,
                    LocalCoords = m.LedCoordinates,
                    X = 120 + (count % 5) * 14,
                    Y = 70 + (count % 4) * 14,
                    Scale = defScale,
                    Rotation = 0,
                    Flipped = false,
                    Brightness = 100,
                    Enabled = true
                };

                _layout.Components.Add(newComp);
                NotifyLayoutChanged(true);
            }
        }

        void ReplaceComponentModelDialog(LedComponent comp)
        {
            if (comp == null) return;
            var dlg = new AddComponentDialog(this, _settings, _baseDir, comp.Kind, comp.Channel, comp);
            if (dlg.ShowDialog() == true && dlg.ResultModel != null)
            {
                var m = dlg.ResultModel;
                if (comp.Kind == "yico")
                {
                    int chNow = 0;
                    foreach (var c in GetYicoChannelComponents(comp.Channel))
                        if (c != comp) chNow += c.LedCount;
                    if (chNow + m.LedCount > YicoChannelMaxLeds)
                    {
                        MessageBox.Show(
                            string.Format("Channel {0} 更换模型后将达到 {1} 颗灯珠，超过 YICO 单通道上限 {2} 颗。", comp.Channel, chNow + m.LedCount, YicoChannelMaxLeds),
                            "灯珠超限提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                }

                string localCompDir = ChassisLayout.GetComponentsDir(_baseDir);
                string modelFile = ComponentLibrary.EnsureModelInLocalComponents(m, localCompDir);

                comp.ModelFile = modelFile;
                comp.ModelMissing = false;
                comp.Width = m.Width;
                comp.Height = m.Height;
                comp.LedCount = m.LedCount;
                comp.LocalCoords = m.LedCoordinates;

                if (!string.IsNullOrWhiteSpace(dlg.ResultName))
                {
                    string nextName = dlg.ResultName.Trim();
                    if (comp.Kind == "yico" && !nextName.StartsWith("CH" + comp.Channel, StringComparison.OrdinalIgnoreCase))
                        nextName = string.Format("CH{0} · {1}", comp.Channel, nextName);
                    comp.Name = nextName;
                }

                _modelReloadNotice = "已更换模型为：" + modelFile + "（已保留画布位置与旋转）";
                NotifyLayoutChanged(true);
            }
        }

        void AddRamStickDialog()
        {
            string addrStr = PromptSimpleText("添加 ENE 内存条", "输入 SMBus 地址（如 0x70 / 0x71 / 0x72 / 0x73 / 0x74）：", "0x72");
            if (string.IsNullOrWhiteSpace(addrStr)) return;

            try
            {
                string clean = addrStr.Trim().ToLowerInvariant();
                byte addr = clean.StartsWith("0x") ? Convert.ToByte(clean.Substring(2), 16) : Convert.ToByte(clean, 10);
                string key = "I2CBUS:" + addr;
                foreach (var existing in _layout.Components)
                {
                    if (existing.Kind == "ram" && existing.SmbusAddr == addr)
                    {
                        MessageBox.Show("地址 0x" + addr.ToString("X2") + " 的内存条已存在。", "添加内存条", MessageBoxButton.OK, MessageBoxImage.Information);
                        return;
                    }
                }

                int ledCount = 8;
                var coords = new List<int[]>(ledCount);
                for (int i = 0; i < ledCount; i++) coords.Add(new int[] { (ledCount - 1) - i, 0 });

                int ramIdx = 1;
                foreach (var c in _layout.Components) if (c.Kind == "ram") ramIdx++;

                _layout.Components.Add(new LedComponent
                {
                    Id = key,
                    Name = string.Format("内存 #{0} (0x{1:X2})", ramIdx, addr),
                    Kind = "ram",
                    SmbusAddr = addr,
                    Width = ledCount,
                    Height = 1,
                    LedCount = ledCount,
                    LocalCoords = coords,
                    X = 124 + (ramIdx - 1) * 12,
                    Y = 97,
                    Scale = 5.6,
                    Rotation = 270,
                    Enabled = true,
                    Brightness = 100
                });
                NotifyLayoutChanged(true);
            }
            catch
            {
                MessageBox.Show("地址格式无效，请输入如 0x72 的十六进制地址。", "添加内存条", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        string PromptSimpleText(string title, string prompt, string defaultValue)
        {
            var dlg = new Window
            {
                Owner = this,
                Icon = this.Icon,
                Title = title,
                Width = 360,
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                FontFamily = this.FontFamily
            };
            ThemeManager.InstallResources(dlg);
            dlg.SetResourceReference(BackgroundProperty, "WindowFallbackBgBrush");
            dlg.SourceInitialized += (s, e) => ThemeManager.ApplyBackdropToWindow(dlg);

            string result = null;
            var sp = new StackPanel { Margin = new Thickness(16, 12, 16, 14) };
            var lbl = new TextBlock { Text = prompt, FontSize = 12, Margin = new Thickness(0, 0, 0, 8) };
            lbl.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            sp.Children.Add(lbl);

            var tb = new TextBox { Style = (Style)dlg.FindResource("FluentTextBoxStyle"), Text = defaultValue ?? "", Margin = new Thickness(0, 0, 0, 12) };
            sp.Children.Add(tb);

            var btns = new Grid();
            btns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            btns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            btns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var ok = new Button { Style = (Style)dlg.FindResource("FluentSubtleButtonStyle"), Content = "确定", Height = 28 };
            ok.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
            ok.Click += (s, e) => { result = tb.Text; dlg.DialogResult = true; };
            Grid.SetColumn(ok, 0);
            btns.Children.Add(ok);

            var cancel = new Button { Style = (Style)dlg.FindResource("FluentSubtleButtonStyle"), Content = "取消", Height = 28 };
            cancel.Click += (s, e) => { dlg.DialogResult = false; };
            Grid.SetColumn(cancel, 2);
            btns.Children.Add(cancel);

            sp.Children.Add(btns);
            dlg.Content = sp;

            tb.KeyDown += (s, e) => { if (e.Key == Key.Enter) { result = tb.Text; dlg.DialogResult = true; } else if (e.Key == Key.Escape) dlg.DialogResult = false; };
            dlg.Loaded += (s, e) => { tb.Focus(); tb.SelectAll(); };

            return dlg.ShowDialog() == true ? result : null;
        }

        void NotifyLayoutChanged(bool rebuildUi)
        {
            if (_onLayoutChanged != null) _onLayoutChanged();
            if (rebuildUi) RebuildAll();
            else RebuildDeviceList();
        }

        List<LedComponent> GetYicoChannelComponents(int ch)
        {
            var list = new List<LedComponent>();
            foreach (var c in _layout.Components)
                if (c.Kind == "yico" && c.Channel == ch) list.Add(c);
            return list;
        }

        int CountLedsByKind(string kind)
        {
            int sum = 0;
            foreach (var c in _layout.Components)
                if (c.Kind == kind) sum += c.LedCount;
            return sum;
        }

        Border MakeCard(Thickness pad)
        {
            var b = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = pad
            };
            b.SetResourceReference(Border.BackgroundProperty, "CardBgBrush");
            b.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
            return b;
        }

        public static void DrawLedPreview(Canvas canvas, int width, int height, List<int[]> coords, double canvasW, double canvasH, double dotRadius, bool highlightFirstAndOrder)
        {
            canvas.Children.Clear();
            if (coords == null || coords.Count == 0) return;

            double pad = dotRadius + 4;
            double availW = Math.Max(4, canvasW - pad * 2);
            double availH = Math.Max(4, canvasH - pad * 2);

            double minX = double.MaxValue, maxX = double.MinValue;
            double minY = double.MaxValue, maxY = double.MinValue;
            foreach (var pt in coords)
            {
                if (pt[0] < minX) minX = pt[0];
                if (pt[0] > maxX) maxX = pt[0];
                if (pt[1] < minY) minY = pt[1];
                if (pt[1] > maxY) maxY = pt[1];
            }
            double spanX = Math.Max(1, maxX - minX);
            double spanY = Math.Max(1, maxY - minY);
            double scale = Math.Min(availW / spanX, availH / spanY);
            double offX = (canvasW - (maxX - minX) * scale) / 2.0;
            double offY = (canvasH - (maxY - minY) * scale) / 2.0;

            var accent = new SolidColorBrush(ThemeManager.AccentColor);
            if (highlightFirstAndOrder && coords.Count > 1)
            {
                var line = new Polyline
                {
                    Stroke = new SolidColorBrush(Color.FromArgb(95, ThemeManager.AccentColor.R, ThemeManager.AccentColor.G, ThemeManager.AccentColor.B)),
                    StrokeThickness = 1.2
                };
                foreach (var pt in coords)
                    line.Points.Add(new Point(offX + (pt[0] - minX) * scale, offY + (pt[1] - minY) * scale));
                canvas.Children.Add(line);
            }

            for (int i = 0; i < coords.Count; i++)
            {
                double px = offX + (coords[i][0] - minX) * scale;
                double py = offY + (coords[i][1] - minY) * scale;
                bool isFirst = highlightFirstAndOrder && i == 0;
                double r = isFirst ? (dotRadius + 1.4) : dotRadius;

                var el = new Ellipse
                {
                    Width = r * 2,
                    Height = r * 2,
                    Fill = isFirst ? BrushGold : accent,
                    Stroke = isFirst ? Brushes.White : null,
                    StrokeThickness = isFirst ? 1.2 : 0
                };
                Canvas.SetLeft(el, px - r);
                Canvas.SetTop(el, py - r);
                canvas.Children.Add(el);
            }
        }
    }

    /// <summary>
    /// Dual-mode Add Component dialog: SignalRGB Components\*.json Library + Zero-Dependency Custom Geometry Generator.
    /// </summary>
    public sealed class AddComponentDialog : Window
    {
        readonly RgbAppSettings _settings;
        readonly string _baseDir;
        List<ComponentModel> _allModels = new List<ComponentModel>();
        ComponentModel _selectedLibModel;
        ComponentModel _customModel;

        readonly Button _tabLibBtn;
        readonly Button _tabCustomBtn;
        readonly Grid _libPanel;
        readonly Grid _customPanel;

        // Tab 1: Library
        readonly TextBox _searchBox;
        readonly TextBlock _libCountText;
        readonly ListBox _modelList;
        readonly Canvas _libPreviewCanvas;
        readonly TextBlock _libMetaText;
        readonly TextBox _libNameBox;
        readonly Button _libAddBtn;

        // Tab 2: Custom Generator
        readonly TextBox _customNameBox;
        readonly ComboBox _shapeBox;
        readonly Slider _ledSlider;
        readonly TextBlock _ledValText;
        readonly StackPanel _matrixPanel;
        readonly Slider _colsSlider;
        readonly Slider _rowsSlider;
        readonly TextBlock _matrixValText;
        readonly Canvas _customPreviewCanvas;
        readonly TextBlock _customMetaText;

        public ComponentModel ResultModel { get; private set; }
        public string ResultName { get; private set; }

        public AddComponentDialog(Window owner, RgbAppSettings settings, string baseDir, string targetKind, int targetChannel, LedComponent replacingComp)
        {
            _settings = settings;
            _baseDir = baseDir;
            bool isReplace = replacingComp != null;

            Owner = owner;
            if (owner != null && owner.Icon != null) Icon = owner.Icon;
            Title = isReplace
                ? ("更换设备模型 · " + replacingComp.Name)
                : (targetKind == "yico" ? ("添加设备到 Channel " + targetChannel) : ("添加设备组件 (" + targetKind + ")"));
            Width = 680;
            Height = 490;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            FontFamily = owner != null ? owner.FontFamily : new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI");

            ThemeManager.InstallResources(this);
            SetResourceReference(BackgroundProperty, "WindowFallbackBgBrush");
            SourceInitialized += (s, e) => ThemeManager.ApplyBackdropToWindow(this);
            KeyDown += (s, e) => { if (e.Key == Key.Escape) DialogResult = false; };

            var root = new Grid { Margin = new Thickness(16, 12, 16, 16) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // Top Segmented Tab Bar
            var tabBar = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(3),
                Margin = new Thickness(0, 0, 0, 12)
            };
            tabBar.SetResourceReference(Border.BackgroundProperty, "SubTileBgBrush");
            tabBar.SetResourceReference(Border.BorderBrushProperty, "SubTileBorderBrush");
            var tabGrid = new Grid();
            tabGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tabGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _tabLibBtn = new Button { Style = (Style)FindResource("FluentSubtleButtonStyle"), Content = "从组件库选择 (SignalRGB JSON)", Height = 28, BorderThickness = new Thickness(0) };
            _tabLibBtn.Click += (s, e) => SwitchTab(false);
            Grid.SetColumn(_tabLibBtn, 0);
            tabGrid.Children.Add(_tabLibBtn);

            _tabCustomBtn = new Button { Style = (Style)FindResource("FluentSubtleButtonStyle"), Content = "快速自定义生成 (灯带 / 风扇 / 矩阵)", Height = 28, BorderThickness = new Thickness(0) };
            _tabCustomBtn.Click += (s, e) => SwitchTab(true);
            Grid.SetColumn(_tabCustomBtn, 1);
            tabGrid.Children.Add(_tabCustomBtn);

            tabBar.Child = tabGrid;
            Grid.SetRow(tabBar, 0);
            root.Children.Add(tabBar);

            // =================================================================
            // TAB 1: SignalRGB Components JSON Library
            // =================================================================
            _libPanel = new Grid();
            _libPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
            _libPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            _libPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var libLeft = new Grid();
            libLeft.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            libLeft.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            libLeft.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var searchHdr = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            searchHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            searchHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _libCountText = new TextBlock { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
            _libCountText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            searchHdr.Children.Add(_libCountText);

            var hdrBtns = new StackPanel { Orientation = Orientation.Horizontal };
            var browseJsonBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "浏览 .json…",
                Height = 24,
                FontSize = 11,
                Padding = new Thickness(8, 0, 8, 0),
                Margin = new Thickness(0, 0, 6, 0),
                ToolTip = "直接选择外部任意标准 .json 灯光布局文件并导入本地 Components 目录"
            };
            browseJsonBtn.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
            browseJsonBtn.Click += (s, e) => ImportExternalJsonFile();
            hdrBtns.Children.Add(browseJsonBtn);

            var pickDirBtn = new Button { Style = (Style)FindResource("FluentSubtleButtonStyle"), Content = "扫描目录…", Height = 24, FontSize = 11, Padding = new Thickness(8, 0, 8, 0) };
            pickDirBtn.Click += (s, e) => PickComponentsFolder();
            hdrBtns.Children.Add(pickDirBtn);

            Grid.SetColumn(hdrBtns, 1);
            searchHdr.Children.Add(hdrBtns);
            Grid.SetRow(searchHdr, 0);
            libLeft.Children.Add(searchHdr);

            var searchWrap = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            _searchBox = new TextBox { Style = (Style)FindResource("FluentTextBoxStyle") };
            var ph = new TextBlock { Text = "搜索风扇 / 灯带 / 品牌 / 灯珠数...", FontSize = 12, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            ph.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            _searchBox.TextChanged += (s, e) => { ph.Visibility = string.IsNullOrEmpty(_searchBox.Text) ? Visibility.Visible : Visibility.Collapsed; FilterLibrary(); };
            searchWrap.Children.Add(_searchBox);
            searchWrap.Children.Add(ph);
            Grid.SetRow(searchWrap, 1);
            libLeft.Children.Add(searchWrap);

            _modelList = new ListBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                ItemContainerStyle = (Style)FindResource("FluentListBoxItemStyle")
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(_modelList, ScrollBarVisibility.Disabled);
            _modelList.SelectionChanged += (s, e) => OnSelectLibraryModel(_modelList.SelectedItem as ComponentModel);
            var listCard = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(4) };
            listCard.SetResourceReference(Border.BackgroundProperty, "SubTileBgBrush");
            listCard.SetResourceReference(Border.BorderBrushProperty, "SubTileBorderBrush");
            listCard.Child = _modelList;
            Grid.SetRow(listCard, 2);
            libLeft.Children.Add(listCard);

            Grid.SetColumn(libLeft, 0);
            _libPanel.Children.Add(libLeft);

            // Right preview + confirm
            var libRight = new StackPanel();
            var prevBezel = new Border
            {
                Height = 190,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromRgb(12, 14, 18)),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, 10)
            };
            prevBezel.SetResourceReference(Border.BorderBrushProperty, "SubTileBorderBrush");
            _libPreviewCanvas = new Canvas { Width = 240, Height = 180, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            prevBezel.Child = _libPreviewCanvas;
            libRight.Children.Add(prevBezel);

            _libMetaText = new TextBlock { Text = "请在左侧选择一个组件模型（黄点 = 第1颗灯珠）", FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
            _libMetaText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            libRight.Children.Add(_libMetaText);

            var libNameLbl = new TextBlock { Text = "设备显示名称", FontSize = 11.5, Margin = new Thickness(0, 0, 0, 5) };
            libNameLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            libRight.Children.Add(libNameLbl);

            _libNameBox = new TextBox { Style = (Style)FindResource("FluentTextBoxStyle"), Height = 30, Margin = new Thickness(0, 0, 0, 14) };
            libRight.Children.Add(_libNameBox);

            _libAddBtn = new Button { Style = (Style)FindResource("FluentSubtleButtonStyle"), Content = isReplace ? "确认更换模型（保留画布位置）" : "添加到目标通道", Height = 32, IsEnabled = false };
            _libAddBtn.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
            _libAddBtn.Click += (s, e) =>
            {
                if (_selectedLibModel == null) return;
                ResultModel = _selectedLibModel;
                ResultName = string.IsNullOrWhiteSpace(_libNameBox.Text) ? _selectedLibModel.DisplayName : _libNameBox.Text.Trim();
                DialogResult = true;
            };
            libRight.Children.Add(_libAddBtn);

            Grid.SetColumn(libRight, 2);
            _libPanel.Children.Add(libRight);
            Grid.SetRow(_libPanel, 1);
            root.Children.Add(_libPanel);

            // =================================================================
            // TAB 2: Zero-Dependency Custom Geometry Generator
            // =================================================================
            _customPanel = new Grid { Visibility = Visibility.Collapsed };
            _customPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
            _customPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            _customPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var cForm = new StackPanel();
            var cnLbl = new TextBlock { Text = "设备名称", FontSize = 12, Margin = new Thickness(0, 0, 0, 5) };
            cnLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            cForm.Children.Add(cnLbl);
            _customNameBox = new TextBox { Style = (Style)FindResource("FluentTextBoxStyle"), Text = "自定义风扇", Height = 30, Margin = new Thickness(0, 0, 0, 12) };
            cForm.Children.Add(_customNameBox);

            var shLbl = new TextBlock { Text = "灯珠排布形状", FontSize = 12, Margin = new Thickness(0, 0, 0, 5) };
            shLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            cForm.Children.Add(shLbl);
            _shapeBox = new ComboBox
            {
                Style = (Style)FindResource("FluentComboBoxStyle"),
                ItemsSource = new object[] { "圆形风扇 (环形)", "直线灯带 (单排)", "方形灯框 (水冷/方框扇)", "二维矩阵 (灯板)" },
                SelectedIndex = 0,
                Margin = new Thickness(0, 0, 0, 12)
            };
            _shapeBox.SelectionChanged += (s, e) => UpdateCustomPreview();
            cForm.Children.Add(_shapeBox);

            var ledHdr = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            ledHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ledHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var ledLbl = new TextBlock { Text = "灯珠数量", FontSize = 12 };
            ledLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            ledHdr.Children.Add(ledLbl);
            _ledValText = new TextBlock { Text = "16 颗", FontSize = 12, FontWeight = FontWeights.SemiBold };
            _ledValText.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            Grid.SetColumn(_ledValText, 1);
            ledHdr.Children.Add(_ledValText);
            cForm.Children.Add(ledHdr);

            _ledSlider = new Slider { Style = (Style)FindResource("FluentSliderStyle"), Minimum = 1, Maximum = 132, Value = 16, Margin = new Thickness(0, 0, 0, 12) };
            _ledSlider.ValueChanged += (s, e) => UpdateCustomPreview();
            cForm.Children.Add(_ledSlider);

            _matrixPanel = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 12) };
            _matrixValText = new TextBlock { Text = "矩阵尺寸：8 列 × 4 行 (32 颗)", FontSize = 12, Margin = new Thickness(0, 0, 0, 6) };
            _matrixValText.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            _matrixPanel.Children.Add(_matrixValText);
            _colsSlider = new Slider { Style = (Style)FindResource("FluentSliderStyle"), Minimum = 1, Maximum = 24, Value = 8, Margin = new Thickness(0, 0, 0, 6) };
            _colsSlider.ValueChanged += (s, e) => UpdateCustomPreview();
            _rowsSlider = new Slider { Style = (Style)FindResource("FluentSliderStyle"), Minimum = 1, Maximum = 24, Value = 4 };
            _rowsSlider.ValueChanged += (s, e) => UpdateCustomPreview();
            _matrixPanel.Children.Add(_colsSlider);
            _matrixPanel.Children.Add(_rowsSlider);
            cForm.Children.Add(_matrixPanel);

            var customAddBtn = new Button { Style = (Style)FindResource("FluentSubtleButtonStyle"), Content = isReplace ? "生成并更换模型（自动存为本地 JSON）" : "生成并添加到目标通道（自动存为本地 JSON）", Height = 32, Margin = new Thickness(0, 6, 0, 0) };
            customAddBtn.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
            customAddBtn.Click += (s, e) =>
            {
                if (_customModel == null) return;
                ResultModel = _customModel;
                ResultName = string.IsNullOrWhiteSpace(_customNameBox.Text) ? _customModel.DisplayName : _customNameBox.Text.Trim();
                DialogResult = true;
            };
            cForm.Children.Add(customAddBtn);

            Grid.SetColumn(cForm, 0);
            _customPanel.Children.Add(cForm);

            var cRight = new StackPanel();
            var cPrevBezel = new Border
            {
                Height = 230,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromRgb(12, 14, 18)),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, 10)
            };
            cPrevBezel.SetResourceReference(Border.BorderBrushProperty, "SubTileBorderBrush");
            _customPreviewCanvas = new Canvas { Width = 250, Height = 210, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            cPrevBezel.Child = _customPreviewCanvas;
            cRight.Children.Add(cPrevBezel);

            _customMetaText = new TextBlock { FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
            _customMetaText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            cRight.Children.Add(_customMetaText);

            Grid.SetColumn(cRight, 2);
            _customPanel.Children.Add(cRight);
            Grid.SetRow(_customPanel, 1);
            root.Children.Add(_customPanel);

            Content = root;

            ScanLibrary();
            UpdateCustomPreview();
            SwitchTab(_allModels.Count == 0);
        }

        void SwitchTab(bool showCustom)
        {
            _libPanel.Visibility = showCustom ? Visibility.Collapsed : Visibility.Visible;
            _customPanel.Visibility = showCustom ? Visibility.Visible : Visibility.Collapsed;

            if (showCustom)
            {
                _tabLibBtn.Background = Brushes.Transparent;
                _tabLibBtn.SetResourceReference(Control.ForegroundProperty, "TextSecondaryBrush");
                _tabCustomBtn.SetResourceReference(Control.BackgroundProperty, "TabActiveBgBrush");
                _tabCustomBtn.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
            }
            else
            {
                _tabLibBtn.SetResourceReference(Control.BackgroundProperty, "TabActiveBgBrush");
                _tabLibBtn.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
                _tabCustomBtn.Background = Brushes.Transparent;
                _tabCustomBtn.SetResourceReference(Control.ForegroundProperty, "TextSecondaryBrush");
            }
        }

        void ScanLibrary()
        {
            string localDir = ChassisLayout.GetComponentsDir(_baseDir);
            var dirs = ComponentLibrary.GetDefaultScanDirs(_settings != null ? _settings.ComponentsFolder : null, _baseDir);
            _allModels = ComponentLibrary.ScanMultiple(dirs, localDir);
            int localCount = 0;
            foreach (var m in _allModels) if (m.IsLocal) localCount++;
            _libCountText.Text = string.Format("本地 {0} 个 · 共 {1} 个模型", localCount, _allModels.Count);
            FilterLibrary();
        }

        void ImportExternalJsonFile()
        {
            var ofd = new OpenFileDialog
            {
                Title = "选择标准组件灯珠布局文件 (.json)",
                Filter = "组件布局 JSON (*.json)|*.json|所有文件 (*.*)|*.*"
            };
            if (ofd.ShowDialog(this) != true) return;

            var model = ComponentLibrary.LoadFromFile(ofd.FileName);
            if (model == null)
            {
                MessageBox.Show(this, "无法解析该 JSON 文件，请确认其包含有效的 LedCoordinates 灯珠坐标数组。", "导入模型失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string localDir = ChassisLayout.GetComponentsDir(_baseDir);
            string savedName = ComponentLibrary.EnsureModelInLocalComponents(model, localDir);
            _searchBox.Text = "";
            ScanLibrary();

            // Auto-select the newly imported model in the list
            string targetPath = System.IO.Path.Combine(localDir, savedName);
            foreach (var m in _allModels)
            {
                if (!string.IsNullOrEmpty(m.SourcePath) && string.Equals(m.SourcePath, targetPath, StringComparison.OrdinalIgnoreCase))
                {
                    _modelList.SelectedItem = m;
                    _modelList.ScrollIntoView(m);
                    break;
                }
            }
        }

        void FilterLibrary()
        {
            string q = (_searchBox.Text ?? "").Trim();
            if (q.Length == 0)
            {
                _modelList.ItemsSource = _allModels;
                return;
            }
            var filtered = new List<ComponentModel>();
            foreach (var m in _allModels)
            {
                if (m.DisplayName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    (!string.IsNullOrEmpty(m.Brand) && m.Brand.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    m.LedCount.ToString() == q)
                    filtered.Add(m);
            }
            _modelList.ItemsSource = filtered;
        }

        void PickComponentsFolder()
        {
            using (var fbd = new WF.FolderBrowserDialog())
            {
                fbd.Description = "选择 SignalRGB 组件模型 (.json) 文件夹";
                if (_settings != null && Directory.Exists(_settings.ComponentsFolder))
                    fbd.SelectedPath = _settings.ComponentsFolder;
                if (fbd.ShowDialog() == WF.DialogResult.OK && !string.IsNullOrWhiteSpace(fbd.SelectedPath))
                {
                    if (_settings != null) _settings.ComponentsFolder = fbd.SelectedPath;
                    ScanLibrary();
                }
            }
        }

        void OnSelectLibraryModel(ComponentModel m)
        {
            _selectedLibModel = m;
            _libAddBtn.IsEnabled = m != null;
            if (m == null)
            {
                _libPreviewCanvas.Children.Clear();
                return;
            }
            _libNameBox.Text = m.DisplayName;
            _libMetaText.Text = string.Format("尺寸：{0}×{1} · 灯珠：{2} 颗{3}（黄点 = 第 1 颗）",
                m.Width, m.Height, m.LedCount, string.IsNullOrEmpty(m.Brand) ? "" : (" · 品牌：" + m.Brand));
            DeviceManagerWindow.DrawLedPreview(_libPreviewCanvas, m.Width, m.Height, m.LedCoordinates, 240, 180, 4.0, true);
        }

        void UpdateCustomPreview()
        {
            int idx = _shapeBox.SelectedIndex;
            string shape = idx == 1 ? "strip" : (idx == 2 ? "square" : (idx == 3 ? "matrix" : "ring"));
            bool isMatrix = (shape == "matrix");
            _matrixPanel.Visibility = isMatrix ? Visibility.Visible : Visibility.Collapsed;
            _ledSlider.Visibility = isMatrix ? Visibility.Collapsed : Visibility.Visible;

            int leds = (int)Math.Round(_ledSlider.Value);
            int cols = (int)Math.Round(_colsSlider.Value);
            int rows = (int)Math.Round(_rowsSlider.Value);
            _ledValText.Text = isMatrix ? (Math.Min(132, cols * rows) + " 颗") : (leds + " 颗");
            _matrixValText.Text = string.Format("矩阵尺寸：{0} 列 × {1} 行（共 {2} 颗，上限 132）", cols, rows, Math.Min(132, cols * rows));

            _customModel = ComponentLibrary.CreateCustom(_customNameBox.Text, shape, leds, cols, rows);
            _customMetaText.Text = string.Format("预览尺寸：{0}×{1} · 实际生成 {2} 颗灯珠（黄点 = 第 1 颗灯珠起点）",
                _customModel.Width, _customModel.Height, _customModel.LedCount);
            DeviceManagerWindow.DrawLedPreview(_customPreviewCanvas, _customModel.Width, _customModel.Height, _customModel.LedCoordinates, 250, 210, 4.2, true);
        }
    }
}
