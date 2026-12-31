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
        readonly StackPanel _detailHeaderActions;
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

            var leftFooter = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            var leftDiv = new Border { Height = 1, Margin = new Thickness(0, 0, 0, 8) };
            leftDiv.SetResourceReference(Border.BackgroundProperty, "DividerBrush");
            leftFooter.Children.Add(leftDiv);

            var rescanBtn = new Button
            {
                Style = (Style)FindResource("FluentGhostButtonStyle"),
                Content = "重新扫描硬件插件",
                Height = 28,
                HorizontalContentAlignment = HorizontalAlignment.Center
            };
            rescanBtn.Click += (s, e) =>
            {
                RestoreAllOnboardPreviews();
                if (_onRescanPlugins != null) _onRescanPlugins();
                RebuildAll();
            };
            leftFooter.Children.Add(rescanBtn);
            Grid.SetRow(leftFooter, 2);
            leftGrid.Children.Add(leftFooter);

            leftCard.Child = leftGrid;
            Grid.SetColumn(leftCard, 0);
            root.Children.Add(leftCard);

            // =========================================================
            // RIGHT: Channel & Sub-Device Editor (Borderless header + Fluent grouped cards)
            // =========================================================
            var rightGrid = new Grid();
            rightGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var detailHdr = new Grid { Margin = new Thickness(2, 2, 2, 12) };
            detailHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            detailHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var hdrCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            _detailTitleText = new TextBlock { FontSize = 16.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            _detailTitleText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            _detailSubText = new TextBlock { FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            _detailSubText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            hdrCol.Children.Add(_detailTitleText);
            hdrCol.Children.Add(_detailSubText);
            detailHdr.Children.Add(hdrCol);

            _detailHeaderActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(_detailHeaderActions, 1);
            detailHdr.Children.Add(_detailHeaderActions);

            Grid.SetRow(detailHdr, 0);
            rightGrid.Children.Add(detailHdr);

            var bodyScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            _detailBodyPanel = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
            bodyScroll.Content = _detailBodyPanel;
            Grid.SetRow(bodyScroll, 1);
            rightGrid.Children.Add(bodyScroll);

            Grid.SetColumn(rightGrid, 2);
            root.Children.Add(rightGrid);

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

                // Fluent NavigationView / macOS Sidebar borderless item with 3px left Accent pill
                var rowHost = new Grid { Margin = new Thickness(0, 0, 0, 3), Cursor = Cursors.Hand };
                var bg = new Border { CornerRadius = new CornerRadius(5) };
                if (isSel)
                    bg.SetResourceReference(Border.BackgroundProperty, "ListSelectedBrush");
                else
                    bg.Background = Brushes.Transparent;
                rowHost.Children.Add(bg);

                var hoverBg = new Border { CornerRadius = new CornerRadius(5), Opacity = 0, IsHitTestVisible = false };
                hoverBg.SetResourceReference(Border.BackgroundProperty, "ListHoverBrush");
                rowHost.Children.Add(hoverBg);

                rowHost.MouseEnter += (s, e) => { if (!isSel) ThemeManager.AnimateOpacity(hoverBg, 1.0, 100); };
                rowHost.MouseLeave += (s, e) => { if (!isSel) ThemeManager.AnimateOpacity(hoverBg, 0.0, 140); };

                var g = new Grid { Margin = new Thickness(10, 8, 10, 8) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                if (isSel)
                {
                    var pill = new Border
                    {
                        Width = 3,
                        Height = 16,
                        CornerRadius = new CornerRadius(1.5),
                        HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(2, 0, 0, 0),
                        IsHitTestVisible = false
                    };
                    pill.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
                    rowHost.Children.Add(pill);
                }

                var dot = new Border
                {
                    Width = 7, Height = 7, CornerRadius = new CornerRadius(3.5),
                    Background = item.Item4 ? BrushGreen : (kind == "ram" ? BrushAmber : BrushRed),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(2, 0, 9, 0)
                };
                g.Children.Add(dot);

                var txt = new StackPanel();
                var nameTb = new TextBlock
                {
                    Text = item.Item2,
                    FontSize = 12.5,
                    FontWeight = isSel ? FontWeights.SemiBold : FontWeights.Normal,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                nameTb.SetResourceReference(TextBlock.ForegroundProperty, isSel ? "TextPrimaryBrush" : "TextListBrush");
                var subTb = new TextBlock { Text = item.Item3, FontSize = 11, Margin = new Thickness(0, 1, 0, 0) };
                subTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                txt.Children.Add(nameTb);
                txt.Children.Add(subTb);
                Grid.SetColumn(txt, 1);
                g.Children.Add(txt);

                rowHost.Children.Add(g);
                rowHost.MouseLeftButtonDown += (s, e) =>
                {
                    if (string.Equals(_selectedDeviceKind, kind, StringComparison.OrdinalIgnoreCase)) return;
                    _selectedDeviceKind = kind;
                    RebuildAll();
                    if (IsLoaded) ThemeManager.AnimateEntrance(_detailBodyPanel, 8, 170);
                };
                _deviceListPanel.Children.Add(rowHost);
            }
        }

        void RebuildDetailPanel()
        {
            _detailBodyPanel.Children.Clear();
            _detailHeaderActions.Children.Clear();

            if (_selectedDeviceKind == "yico")
                BuildYicoChannelsView();
            else if (_selectedDeviceKind == "ram")
                BuildRamView();
            else
                BuildGenericPluginView(_selectedDeviceKind);
        }

        Border MakeRowDivider(double insetH = 14)
        {
            var d = new Border { Height = 1, Margin = new Thickness(insetH, 0, insetH, 0) };
            d.SetResourceReference(Border.BackgroundProperty, "DividerBrush");
            return d;
        }

        TextBlock MakeSectionHeader(string title, double topMargin = 14)
        {
            var tb = new TextBlock
            {
                Text = title,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(2, topMargin, 0, 6)
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            return tb;
        }

        void BuildYicoChannelsView()
        {
            int total = _layout.TotalYicoLeds();
            _detailTitleText.Text = "YICO 08 ELITE";
            _detailSubText.Text = string.IsNullOrEmpty(_modelReloadNotice)
                ? string.Format("{0} / {1} LED · 8 通道（单通道上限 {2} LED）", total, YicoTotalMaxLeds, YicoChannelMaxLeds)
                : _modelReloadNotice;

            // Header top-right lightweight actions (no bulky second toolbar row!)
            if (_activeSeekChannel > 0)
            {
                var stopBtn = new Button
                {
                    Style = (Style)FindResource("FluentAccentButtonStyle"),
                    Content = "停止定位",
                    Height = 26,
                    FontSize = 11.5,
                    Margin = new Thickness(0, 0, 6, 0)
                };
                stopBtn.Click += (s, e) => ToggleSeekChannel(0);
                _detailHeaderActions.Children.Add(stopBtn);
            }

            var openCompBtn = new Button
            {
                Style = (Style)FindResource("FluentGhostButtonStyle"),
                Content = "模型目录",
                Height = 26,
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 2, 0),
                ToolTip = "打开本地 Components 文件夹，放入或编辑 SignalRGB 兼容的 .json 布局文件"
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
            _detailHeaderActions.Children.Add(openCompBtn);

            var reloadBtn = new Button
            {
                Style = (Style)FindResource("FluentGhostButtonStyle"),
                Content = "重载模型",
                Height = 26,
                FontSize = 11.5,
                ToolTip = "手动编辑 Components\\*.json 后刷新全部引用设备的灯珠坐标（保留画布摆位）"
            };
            reloadBtn.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
            reloadBtn.Click += (s, e) =>
            {
                int cnt = _layout.ReloadModelsFromDisk(_baseDir);
                _modelReloadNotice = string.Format("已重载 {0} 个设备的本地模型 JSON（画布摆位已保留）", cnt);
                NotifyLayoutChanged(true);
            };
            _detailHeaderActions.Children.Add(reloadBtn);

            for (int ch = 1; ch <= 8; ch++)
            {
                int chNum = ch;
                var comps = GetYicoChannelComponents(chNum);
                int chLeds = 0;
                foreach (var c in comps) chLeds += c.LedCount;
                bool isSeeking = (_activeSeekChannel == chNum);

                var chCard = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(0),
                    Margin = new Thickness(0, 0, 0, 8)
                };
                chCard.SetResourceReference(Border.BackgroundProperty, "CardBgBrush");
                chCard.SetResourceReference(Border.BorderBrushProperty, isSeeking ? "AccentBrush" : "CardBorderBrush");

                var chStack = new StackPanel();

                // Channel Header Row
                var hdr = new Grid { Margin = new Thickness(14, 9, 10, 9) };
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

                var chBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var seekBtn = new Button
                {
                    Style = (Style)FindResource("FluentGhostButtonStyle"),
                    Content = isSeeking ? "● 定位中" : "定位",
                    Height = 24,
                    FontSize = 11.5,
                    Padding = new Thickness(8, 0, 8, 0),
                    Margin = new Thickness(0, 0, 2, 0),
                    ToolTip = "点亮此通道为闪烁青色，便于核对机箱物理接线"
                };
                if (isSeeking) seekBtn.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
                seekBtn.Click += (s, e) => ToggleSeekChannel(isSeeking ? 0 : chNum);
                chBtns.Children.Add(seekBtn);

                var addBtn = new Button
                {
                    Style = (Style)FindResource("FluentGhostButtonStyle"),
                    Content = "＋ 添加",
                    Height = 24,
                    FontSize = 11.5,
                    Padding = new Thickness(8, 0, 8, 0)
                };
                addBtn.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
                addBtn.Click += (s, e) => OpenAddComponentDialog("yico", chNum);
                chBtns.Children.Add(addBtn);

                Grid.SetColumn(chBtns, 1);
                hdr.Children.Add(chBtns);
                chStack.Children.Add(hdr);

                // Attached Components List (flat rows with 1px hairline dividers — zero card-inside-card!)
                if (comps.Count > 0)
                {
                    for (int i = 0; i < comps.Count; i++)
                    {
                        chStack.Children.Add(MakeRowDivider(14));
                        chStack.Children.Add(BuildComponentRow(comps[i], i, comps.Count, true));
                    }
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

            _detailTitleText.Text = "ENE DDR5 内存条";
            _detailSubText.Text = string.Format("{0} 条内存 · 共 {1} LED", rams.Count, _layout.TotalRamLeds());

            var addRamBtn = new Button
            {
                Style = (Style)FindResource("FluentGhostButtonStyle"),
                Content = "＋ 添加槽位",
                Height = 26,
                FontSize = 11.5
            };
            addRamBtn.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
            addRamBtn.Click += (s, e) => AddRamStickDialog();
            _detailHeaderActions.Children.Add(addRamBtn);

            if (rams.Count == 0)
            {
                var empty = new TextBlock { Text = "当前未配置内存条，点击右上角按钮添加或使用主界面「从 SignalRGB 导入」。", FontSize = 12, Margin = new Thickness(2, 0, 0, 6) };
                empty.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                _detailBodyPanel.Children.Add(empty);
            }
            else
            {
                var ramCard = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(0)
                };
                ramCard.SetResourceReference(Border.BackgroundProperty, "CardBgBrush");
                ramCard.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
                var rSp = new StackPanel();
                for (int i = 0; i < rams.Count; i++)
                {
                    if (i > 0) rSp.Children.Add(MakeRowDivider(14));
                    rSp.Children.Add(BuildComponentRow(rams[i], i, rams.Count, false));
                }
                ramCard.Child = rSp;
                _detailBodyPanel.Children.Add(ramCard);
            }

            AppendRamPowerBehaviorCard();
            AppendOnboardCardIfSupported("ram");
        }

        void AppendRamPowerBehaviorCard()
        {
            if (_settings == null) return;

            _detailBodyPanel.Children.Add(MakeSectionHeader("退出与睡眠行为", 14));

            var card = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(0)
            };
            card.SetResourceReference(Border.BackgroundProperty, "CardBgBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");

            var sp = new StackPanel();

            // Row 1: Exit solid color toggle + inline compact color picker
            var exitRow = new Grid { Margin = new Thickness(14, 10, 14, 10) };
            exitRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            exitRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var exitLeft = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            var exitTitle = new TextBlock { Text = "退出软件时保留纯色", FontSize = 13 };
            exitTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            var exitSub = new TextBlock { Text = "仅写内存直控寄存器，不擦写板载 Flash", FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0) };
            exitSub.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            exitLeft.Children.Add(exitTitle);
            exitLeft.Children.Add(exitSub);
            exitRow.Children.Add(exitLeft);

            var exitRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            byte cr, cg, cb;
            string initHex = string.IsNullOrWhiteSpace(_settings.RamExitSolidHex) ? "#FF1800" : _settings.RamExitSolidHex;
            if (!ParseHexRgb(initHex, out cr, out cg, out cb)) { cr = 0xFF; cg = 0x18; cb = 0x00; initHex = "#FF1800"; }

            var colorWrap = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0),
                IsEnabled = _settings.RamExitSolidEnabled,
                Opacity = _settings.RamExitSolidEnabled ? 1.0 : 0.40
            };

            var swatch = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(5),
                Background = new SolidColorBrush(Color.FromRgb(cr, cg, cb)),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 6, 0),
                Cursor = Cursors.Hand,
                ToolTip = "点击打开调色盘与快捷色板"
            };
            swatch.SetResourceReference(Border.BorderBrushProperty, "SwatchBorderBrush");

            var hexBox = new TextBox
            {
                Style = (Style)FindResource("FluentTextBoxStyle"),
                Text = initHex,
                Width = 74,
                Height = 24,
                FontSize = 11.5,
                Padding = new Thickness(6, 0, 6, 0),
                HorizontalContentAlignment = HorizontalAlignment.Center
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

            colorWrap.Children.Add(swatch);
            colorWrap.Children.Add(hexBox);
            exitRight.Children.Add(colorWrap);

            var exitToggle = new CheckBox
            {
                Style = (Style)FindResource("FluentToggleStyle"),
                IsChecked = _settings.RamExitSolidEnabled,
                VerticalAlignment = VerticalAlignment.Center
            };
            exitToggle.Checked += (s, e) =>
            {
                _settings.RamExitSolidEnabled = true;
                colorWrap.IsEnabled = true;
                ThemeManager.AnimateOpacity(colorWrap, 1.0, 140);
            };
            exitToggle.Unchecked += (s, e) =>
            {
                _settings.RamExitSolidEnabled = false;
                colorWrap.IsEnabled = false;
                ThemeManager.AnimateOpacity(colorWrap, 0.40, 140);
            };
            exitRight.Children.Add(exitToggle);

            Grid.SetColumn(exitRight, 1);
            exitRow.Children.Add(exitRight);
            sp.Children.Add(exitRow);

            sp.Children.Add(MakeRowDivider(14));

            // Row 2: Keep RAM lit during Sleep toggle
            var sleepRow = new Grid { Margin = new Thickness(14, 10, 14, 10) };
            sleepRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            sleepRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var sleepLeft = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            var sleepTitle = new TextBlock { Text = "系统睡眠时保持常亮", FontSize = 13 };
            sleepTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            var sleepSub = new TextBlock { Text = "关闭后进入睡眠时自动熄灭内存条灯光", FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0) };
            sleepSub.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            sleepLeft.Children.Add(sleepTitle);
            sleepLeft.Children.Add(sleepSub);
            sleepRow.Children.Add(sleepLeft);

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

            _detailTitleText.Text = pluginDev != null ? pluginDev.DisplayName : kind;
            _detailSubText.Text = string.Format("{0} 个组件 · {1} LED · {2}",
                comps.Count, CountLedsByKind(kind),
                pluginDev != null ? (pluginDev.IsConnected ? "已连接" : "未连接") : "离线");
            _detailSubText.ToolTip = pluginDev != null ? pluginDev.StatusText : null;

            if (fixedDev != null)
            {
                if (comps.Count == 0)
                {
                    var addDefBtn = new Button
                    {
                        Style = (Style)FindResource("FluentGhostButtonStyle"),
                        Content = "＋ 添加默认布局",
                        Height = 26,
                        FontSize = 11.5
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
                    _detailHeaderActions.Children.Add(addDefBtn);
                }
            }
            else
            {
                var addBtn = new Button
                {
                    Style = (Style)FindResource("FluentGhostButtonStyle"),
                    Content = "＋ 添加组件",
                    Height = 26,
                    FontSize = 11.5
                };
                addBtn.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
                addBtn.Click += (s, e) => OpenAddComponentDialog(kind, 0);
                _detailHeaderActions.Children.Add(addBtn);
            }

            if (comps.Count > 0)
            {
                var listCard = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(0)
                };
                listCard.SetResourceReference(Border.BackgroundProperty, "CardBgBrush");
                listCard.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
                var sp = new StackPanel();
                for (int i = 0; i < comps.Count; i++)
                {
                    if (i > 0) sp.Children.Add(MakeRowDivider(14));
                    sp.Children.Add(BuildComponentRow(comps[i], i, comps.Count, false));
                }
                listCard.Child = sp;
                _detailBodyPanel.Children.Add(listCard);
            }

            if (string.Equals(kind, "gigabyte_gpu", StringComparison.OrdinalIgnoreCase))
                AppendGpuExitBehaviorCard();

            AppendOnboardCardIfSupported(kind);
        }

        void AppendGpuExitBehaviorCard()
        {
            if (_settings == null) return;

            _detailBodyPanel.Children.Add(MakeSectionHeader("退出行为", 14));

            var card = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(0)
            };
            card.SetResourceReference(Border.BackgroundProperty, "CardBgBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");

            var exitRow = new Grid { Margin = new Thickness(14, 10, 14, 10) };
            exitRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            exitRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var exitLeft = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            var exitTitle = new TextBlock { Text = "退出软件时保留纯色", FontSize = 13 };
            exitTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            var exitSub = new TextBlock { Text = "仅写显卡 MCU 内存，不擦写板载 Flash", FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0) };
            exitSub.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            exitLeft.Children.Add(exitTitle);
            exitLeft.Children.Add(exitSub);
            exitRow.Children.Add(exitLeft);

            var exitRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            byte cr, cg, cb;
            string initHex = string.IsNullOrWhiteSpace(_settings.GpuExitSolidHex) ? "#FF1800" : _settings.GpuExitSolidHex;
            if (!ParseHexRgb(initHex, out cr, out cg, out cb)) { cr = 0xFF; cg = 0x18; cb = 0x00; initHex = "#FF1800"; }

            var colorWrap = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0),
                IsEnabled = _settings.GpuExitSolidEnabled,
                Opacity = _settings.GpuExitSolidEnabled ? 1.0 : 0.40
            };

            var swatch = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(5),
                Background = new SolidColorBrush(Color.FromRgb(cr, cg, cb)),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 6, 0),
                Cursor = Cursors.Hand,
                ToolTip = "点击打开调色盘与快捷色板"
            };
            swatch.SetResourceReference(Border.BorderBrushProperty, "SwatchBorderBrush");

            var hexBox = new TextBox
            {
                Style = (Style)FindResource("FluentTextBoxStyle"),
                Text = initHex,
                Width = 74,
                Height = 24,
                FontSize = 11.5,
                Padding = new Thickness(6, 0, 6, 0),
                HorizontalContentAlignment = HorizontalAlignment.Center
            };

            bool updatingHex = false;
            Action<string> setExitHex = hex =>
            {
                byte nr, ng, nb;
                if (!ParseHexRgb(hex, out nr, out ng, out nb)) return;
                string norm = string.Format("#{0:X2}{1:X2}{2:X2}", nr, ng, nb);
                _settings.GpuExitSolidHex = norm;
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
                    _settings.GpuExitSolidHex = norm;
                    swatch.Background = new SolidColorBrush(Color.FromRgb(nr, ng, nb));
                }
            };

            swatch.MouseLeftButtonDown += (s, e) =>
            {
                var picker = new FluentColorPickerWindow(this, "显卡退出保留纯色", _settings.GpuExitSolidHex, this.Resources, liveHex => setExitHex(liveHex));
                picker.ShowDialog();
                if (!string.IsNullOrEmpty(picker.SelectedHex)) setExitHex(picker.SelectedHex);
            };

            colorWrap.Children.Add(swatch);
            colorWrap.Children.Add(hexBox);
            exitRight.Children.Add(colorWrap);

            var exitToggle = new CheckBox
            {
                Style = (Style)FindResource("FluentToggleStyle"),
                IsChecked = _settings.GpuExitSolidEnabled,
                VerticalAlignment = VerticalAlignment.Center
            };
            exitToggle.Checked += (s, e) =>
            {
                _settings.GpuExitSolidEnabled = true;
                colorWrap.IsEnabled = true;
                ThemeManager.AnimateOpacity(colorWrap, 1.0, 140);
            };
            exitToggle.Unchecked += (s, e) =>
            {
                _settings.GpuExitSolidEnabled = false;
                colorWrap.IsEnabled = false;
                ThemeManager.AnimateOpacity(colorWrap, 0.40, 140);
            };
            exitRight.Children.Add(exitToggle);

            Grid.SetColumn(exitRight, 1);
            exitRow.Children.Add(exitRight);

            card.Child = exitRow;
            _detailBodyPanel.Children.Add(card);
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

            _detailBodyPanel.Children.Add(MakeSectionHeader(string.IsNullOrEmpty(onboard.OnboardTitle) ? "板载与开机默认灯效" : onboard.OnboardTitle, 14));

            var card = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(0),
                Margin = new Thickness(0, 0, 0, 6)
            };
            card.SetResourceReference(Border.BackgroundProperty, "CardBgBrush");
            card.SetResourceReference(Border.BorderBrushProperty, isPreviewing ? "AccentBrush" : "CardBorderBrush");

            var sp = new StackPanel();
            bool hasPrevRow = false;

            Func<string, string, UIElement, Grid> makeOnboardRow = (title, sub, rightCtrl) =>
            {
                var g = new Grid { Margin = new Thickness(14, 10, 14, 10) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
                var t = new TextBlock { Text = title, FontSize = 13 };
                t.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
                left.Children.Add(t);
                if (!string.IsNullOrEmpty(sub))
                {
                    var sTb = new TextBlock { Text = sub, FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
                    sTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                    left.Children.Add(sTb);
                }
                g.Children.Add(left);
                Grid.SetColumn(rightCtrl, 1);
                g.Children.Add(rightCtrl);
                return g;
            };

            // Row: Target selector (when multiple sticks/zones exist)
            if (targets != null && targets.Length > 1)
            {
                var tgtCombo = new ComboBox
                {
                    Style = (Style)FindResource("FluentComboBoxStyle"),
                    Width = 186,
                    Height = 28,
                    VerticalAlignment = VerticalAlignment.Center,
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
                        _onboardTargetId = targets[tgtCombo.SelectedIndex].TargetId;
                };
                sp.Children.Add(makeOnboardRow("生效对象", "支持单条独立配置或全部同步", tgtCombo));
                hasPrevRow = true;
            }

            // Row: Boot Mode
            if (hasPrevRow) sp.Children.Add(MakeRowDivider(14));
            var modeCombo = new ComboBox
            {
                Style = (Style)FindResource("FluentComboBoxStyle"),
                Width = 186,
                Height = 28,
                VerticalAlignment = VerticalAlignment.Center,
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
            sp.Children.Add(makeOnboardRow("开机模式", "开机及进入系统前硬件默认运行的板载模式", modeCombo));

            // Row: Speed (if supported)
            if (selectedMode.SupportsSpeed)
            {
                sp.Children.Add(MakeRowDivider(14));
                var spdCombo = new ComboBox
                {
                    Style = (Style)FindResource("FluentComboBoxStyle"),
                    Width = 110,
                    Height = 28,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsEnabled = connected
                };
                string[] spdNames = new string[] { "极快", "较快", "标准", "较慢", "极慢" };
                for (int i = 0; i < spdNames.Length; i++) spdCombo.Items.Add(spdNames[i]);
                spdCombo.SelectedIndex = Math.Max(0, Math.Min(4, (int)_onboardSpeed));
                spdCombo.SelectionChanged += (s, e) =>
                {
                    if (spdCombo.SelectedIndex >= 0) _onboardSpeed = (byte)spdCombo.SelectedIndex;
                };
                sp.Children.Add(makeOnboardRow("灯效速度", null, spdCombo));
            }

            // Row: Direction (if supported)
            if (selectedMode.SupportsDirection)
            {
                sp.Children.Add(MakeRowDivider(14));
                var dirCombo = new ComboBox
                {
                    Style = (Style)FindResource("FluentComboBoxStyle"),
                    Width = 110,
                    Height = 28,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsEnabled = connected
                };
                dirCombo.Items.Add("正向");
                dirCombo.Items.Add("反向");
                dirCombo.SelectedIndex = _onboardDirection == 1 ? 1 : 0;
                dirCombo.SelectionChanged += (s, e) =>
                {
                    if (dirCombo.SelectedIndex >= 0) _onboardDirection = (byte)dirCombo.SelectedIndex;
                };
                sp.Children.Add(makeOnboardRow("运动方向", null, dirCombo));
            }

            // Row: Color (if supported)
            if (selectedMode.SupportsColor)
            {
                sp.Children.Add(MakeRowDivider(14));
                byte cr, cg, cb;
                ParseHexRgb(_onboardHex, out cr, out cg, out cb);

                var colorCtrl = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var swatch = new Border
                {
                    Width = 22,
                    Height = 22,
                    CornerRadius = new CornerRadius(5),
                    Background = new SolidColorBrush(Color.FromRgb(cr, cg, cb)),
                    BorderThickness = new Thickness(1),
                    Margin = new Thickness(0, 0, 6, 0),
                    Cursor = connected ? Cursors.Hand : Cursors.Arrow,
                    ToolTip = "点击打开取色盘与快捷色板"
                };
                swatch.SetResourceReference(Border.BorderBrushProperty, "SwatchBorderBrush");

                var hexBox = new TextBox
                {
                    Style = (Style)FindResource("FluentTextBoxStyle"),
                    Text = _onboardHex,
                    Width = 76,
                    Height = 24,
                    FontSize = 11.5,
                    Padding = new Thickness(6, 0, 6, 0),
                    HorizontalContentAlignment = HorizontalAlignment.Center,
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
                    var picker = new FluentColorPickerWindow(this, onboard.OnboardTitle, _onboardHex, this.Resources, liveHex => setHex(liveHex));
                    picker.ShowDialog();
                    if (!string.IsNullOrEmpty(picker.SelectedHex)) setHex(picker.SelectedHex);
                };

                colorCtrl.Children.Add(swatch);
                colorCtrl.Children.Add(hexBox);
                sp.Children.Add(makeOnboardRow("开机颜色", "点击色块打开调色盘", colorCtrl));
            }

            // Footer Action Row (Left: concise status/safety hint; Right: right-aligned action buttons per Fluent/HIG)
            sp.Children.Add(MakeRowDivider(14));
            var footerRow = new Grid { Margin = new Thickness(14, 10, 14, 10) };
            footerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            string hintMsg = !connected
                ? ("设备未就绪：" + targetDev.StatusText)
                : (!string.IsNullOrEmpty(_onboardStatusText)
                    ? _onboardStatusText
                    : (isPreviewing ? "正在临时预览板载模式（未写入 Flash）" : "临时预览不损耗 Flash，仅点击写入时固化"));

            var hintTb = new TextBlock
            {
                Text = hintMsg,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 12, 0),
                ToolTip = !string.IsNullOrEmpty(onboard.OnboardNote) ? onboard.OnboardNote : hintMsg
            };
            if (!connected) hintTb.Foreground = BrushAmber;
            else if (!string.IsNullOrEmpty(_onboardStatusText)) hintTb.Foreground = _onboardStatusIsError ? BrushRed : BrushGreen;
            else if (isPreviewing) hintTb.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            else hintTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            footerRow.Children.Add(hintTb);

            var actionRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            if (isPreviewing)
            {
                var restoreBtn = new Button
                {
                    Style = (Style)FindResource("FluentGhostButtonStyle"),
                    Content = "恢复同步",
                    Height = 27,
                    FontSize = 11.5,
                    Padding = new Thickness(8, 0, 8, 0),
                    Margin = new Thickness(0, 0, 6, 0)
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
                actionRow.Children.Add(restoreBtn);
            }

            var previewBtn = new Button
            {
                Style = (Style)FindResource("FluentSubtleButtonStyle"),
                Content = "临时预览",
                Height = 27,
                FontSize = 12,
                Padding = new Thickness(11, 0, 11, 0),
                Margin = new Thickness(0, 0, 6, 0),
                IsEnabled = connected,
                ToolTip = "仅写入硬件内存临时预览效果，不损耗 Flash 寿命"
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
                Style = (Style)FindResource("FluentAccentButtonStyle"),
                Content = "写入 Flash",
                Height = 27,
                FontSize = 12,
                Padding = new Thickness(12, 0, 12, 0),
                IsEnabled = connected,
                ToolTip = !string.IsNullOrEmpty(onboard.OnboardNote) ? onboard.OnboardNote : "固化为硬件开机默认灯效"
            };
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
                string[] labels = selectedMode.SupportsColor
                    ? new string[] { "对象", "模式", "颜色" }
                    : new string[] { "对象", "模式" };
                string[] values = selectedMode.SupportsColor
                    ? new string[] { targetDisplay, selectedMode.Name, string.Format("#{0:X2}{1:X2}{2:X2}", fr, fg, fb) }
                    : new string[] { targetDisplay, selectedMode.Name };
                Color? swColor = selectedMode.SupportsColor ? (Color?)Color.FromRgb(fr, fg, fb) : null;

                bool confirmed = ThemeManager.ShowFluentConfirm(
                    this,
                    "确认写入板载 Flash",
                    labels,
                    values,
                    swColor,
                    "即将把此灯效固化写入硬件板载 Flash（下次开机 / 进系统前默认生效）。写入完成后会自动切回 RgbLite 软件实时同步。",
                    "确认写入",
                    "取消");
                if (!confirmed) return;

                string msg;
                bool ok = onboard.ApplyOnboardEffect(_onboardTargetId, selectedMode.ModeId, fr, fg, fb, _onboardSpeed, _onboardDirection, true, out msg);
                _onboardStatusText = msg;
                _onboardStatusIsError = !ok;
                if (ok && _onSeekChannelChanged != null) _onSeekChannelChanged(0);
                RebuildDetailPanel();
            };
            actionRow.Children.Add(flashBtn);

            Grid.SetColumn(actionRow, 1);
            footerRow.Children.Add(actionRow);
            sp.Children.Add(footerRow);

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

        Grid BuildComponentRow(LedComponent comp, int indexInGroup, int groupCount, bool allowReorder)
        {
            var g = new Grid { Margin = new Thickness(14, 8, 10, 8) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Mini LED preview
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Name
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Brightness
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Enable + Overflow '⋯'

            // Mini vector thumbnail
            var thumbBezel = new Border
            {
                Width = 28, Height = 28, CornerRadius = new CornerRadius(5),
                Background = new SolidColorBrush(Color.FromRgb(14, 16, 22)),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            thumbBezel.SetResourceReference(Border.BorderBrushProperty, "SubTileBorderBrush");
            var thumbCanvas = new Canvas { Width = 26, Height = 26 };
            DrawLedPreview(thumbCanvas, comp.Width, comp.Height, comp.LocalCoords, 26, 26, 1.7, false);
            thumbBezel.Child = thumbCanvas;
            g.Children.Add(thumbBezel);

            // Name & LED count
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            var nameTb = new TextBlock { Text = comp.Name, FontSize = 12.5, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis };
            nameTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            info.Children.Add(nameTb);
            Grid.SetColumn(info, 1);
            g.Children.Add(info);

            // Per-device brightness slider (with integer tick snap + wheel ±1)
            var brPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            var brSlider = new Slider
            {
                Style = (Style)FindResource("FluentSliderStyle"),
                Width = 82, Minimum = 0, Maximum = 100, Value = Math.Max(0, Math.Min(100, comp.Brightness)),
                IsSnapToTickEnabled = true, TickFrequency = 1, SmallChange = 1, LargeChange = 5,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "该设备独立亮度（支持滚轮微调）"
            };
            var brVal = new TextBlock { Text = comp.Brightness + "%", FontSize = 11.5, Width = 34, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
            brVal.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            brSlider.PreviewMouseWheel += (s, e) =>
            {
                double step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 5 : 1;
                brSlider.Value = Math.Max(0, Math.Min(100, Math.Round(brSlider.Value) + (e.Delta > 0 ? step : -step)));
                e.Handled = true;
            };
            brSlider.ValueChanged += (s, e) =>
            {
                comp.Brightness = (int)Math.Round(brSlider.Value);
                brVal.Text = comp.Brightness + "%";
                NotifyLayoutChanged(false);
            };
            brPanel.Children.Add(brSlider);
            brPanel.Children.Add(brVal);
            Grid.SetColumn(brPanel, 2);
            g.Children.Add(brPanel);

            // Toggle + Overflow '⋯' menu (replaces 3-5 repeated bordered buttons per row!)
            var act = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var enToggle = new CheckBox
            {
                Style = (Style)FindResource("FluentToggleStyle"),
                IsChecked = comp.Enabled,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
                ToolTip = "启用 / 单独关闭该设备灯光"
            };
            enToggle.Checked += (s, e) => { comp.Enabled = true; NotifyLayoutChanged(false); };
            enToggle.Unchecked += (s, e) => { comp.Enabled = false; NotifyLayoutChanged(false); };
            act.Children.Add(enToggle);

            bool isFixedPlugin = false;
            if (_deviceMgr != null && string.IsNullOrWhiteSpace(comp.ModelFile))
            {
                foreach (var d in _deviceMgr.Devices)
                    if (string.Equals(d.Kind, comp.Kind, StringComparison.OrdinalIgnoreCase) && d is IFixedGeometryDevice)
                    { isFixedPlugin = true; break; }
            }

            var menu = new ContextMenu { Style = (Style)FindResource("FluentContextMenuStyle") };

            if (allowReorder && groupCount > 1)
            {
                var miUp = new MenuItem { Header = "上移顺序", IsEnabled = indexInGroup > 0 };
                miUp.Click += (s, e) => MoveComponentInChannel(comp, -1);
                menu.Items.Add(miUp);

                var miDn = new MenuItem { Header = "下移顺序", IsEnabled = indexInGroup < groupCount - 1 };
                miDn.Click += (s, e) => MoveComponentInChannel(comp, +1);
                menu.Items.Add(miDn);

                menu.Items.Add(new Separator());
            }

            if (comp.Kind != "ram" && !isFixedPlugin)
            {
                var miSwap = new MenuItem { Header = "更换模型 JSON…" };
                miSwap.Click += (s, e) => ReplaceComponentModelDialog(comp);
                menu.Items.Add(miSwap);
            }

            var miRen = new MenuItem { Header = "重命名…" };
            miRen.Click += (s, e) =>
            {
                string nextName = PromptSimpleText("重命名设备", "输入新的设备名称：", comp.Name);
                if (!string.IsNullOrWhiteSpace(nextName))
                {
                    comp.Name = nextName.Trim();
                    NotifyLayoutChanged(true);
                }
            };
            menu.Items.Add(miRen);

            menu.Items.Add(new Separator());

            var miDel = new MenuItem { Header = "删除设备", Foreground = BrushRed };
            miDel.Click += (s, e) =>
            {
                _layout.Components.Remove(comp);
                NotifyLayoutChanged(true);
            };
            menu.Items.Add(miDel);

            var moreBtn = new Button
            {
                Style = (Style)FindResource("FluentGhostButtonStyle"),
                Content = "⋯",
                Width = 26,
                Height = 24,
                FontSize = 14,
                Padding = new Thickness(0, -2, 0, 0),
                ToolTip = "更多操作（更换模型、重命名、顺序、删除）"
            };
            moreBtn.Click += (s, e) =>
            {
                menu.PlacementTarget = moreBtn;
                menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
                menu.IsOpen = true;
            };
            act.Children.Add(moreBtn);

            Grid.SetColumn(act, 3);
            g.Children.Add(act);

            return g;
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
                        ThemeManager.ShowFluentAlert(
                            this,
                            "灯珠数量超限",
                            string.Format("Channel {0} 添加后将达到 {1} 颗灯珠，超过 YICO 单通道上限 {2} 颗。", targetChannel, chNow + m.LedCount, YicoChannelMaxLeds));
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
                        ThemeManager.ShowFluentAlert(
                            this,
                            "灯珠数量超限",
                            string.Format("Channel {0} 更换模型后将达到 {1} 颗灯珠，超过 YICO 单通道上限 {2} 颗。", comp.Channel, chNow + m.LedCount, YicoChannelMaxLeds));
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
                        ThemeManager.ShowFluentAlert(this, "添加内存条", "地址 0x" + addr.ToString("X2") + " 的内存条已存在。");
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
                ThemeManager.ShowFluentAlert(this, "地址格式无效", "请输入有效的十六进制 SMBus 地址（如 0x72）。");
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

            var ok = new Button { Style = (Style)dlg.FindResource("FluentAccentButtonStyle"), Content = "确定", Height = 28 };
            ok.Click += (s, e) => { result = tb.Text; dlg.DialogResult = true; };
            Grid.SetColumn(ok, 0);
            btns.Children.Add(ok);

            var cancel = new Button { Style = (Style)dlg.FindResource("FluentGhostButtonStyle"), Content = "取消", Height = 28 };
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
                Style = (Style)FindResource("FluentGhostButtonStyle"),
                Content = "浏览 .json…",
                Height = 24,
                FontSize = 11,
                Padding = new Thickness(8, 0, 8, 0),
                Margin = new Thickness(0, 0, 4, 0),
                ToolTip = "直接选择外部任意标准 .json 灯光布局文件并导入本地 Components 目录"
            };
            browseJsonBtn.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
            browseJsonBtn.Click += (s, e) => ImportExternalJsonFile();
            hdrBtns.Children.Add(browseJsonBtn);

            var pickDirBtn = new Button { Style = (Style)FindResource("FluentGhostButtonStyle"), Content = "扫描目录…", Height = 24, FontSize = 11, Padding = new Thickness(8, 0, 8, 0) };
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

            _libAddBtn = new Button { Style = (Style)FindResource("FluentAccentButtonStyle"), Content = isReplace ? "确认更换模型（保留画布位置）" : "添加到目标通道", Height = 32, IsEnabled = false };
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

            _ledSlider = new Slider { Style = (Style)FindResource("FluentSliderStyle"), Minimum = 1, Maximum = 132, Value = 16, IsSnapToTickEnabled = true, TickFrequency = 1, SmallChange = 1, Margin = new Thickness(0, 0, 0, 12) };
            _ledSlider.ValueChanged += (s, e) => UpdateCustomPreview();
            cForm.Children.Add(_ledSlider);

            _matrixPanel = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 12) };
            _matrixValText = new TextBlock { Text = "矩阵尺寸：8 列 × 4 行 (32 颗)", FontSize = 12, Margin = new Thickness(0, 0, 0, 6) };
            _matrixValText.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            _matrixPanel.Children.Add(_matrixValText);
            _colsSlider = new Slider { Style = (Style)FindResource("FluentSliderStyle"), Minimum = 1, Maximum = 24, Value = 8, IsSnapToTickEnabled = true, TickFrequency = 1, SmallChange = 1, Margin = new Thickness(0, 0, 0, 6) };
            _colsSlider.ValueChanged += (s, e) => UpdateCustomPreview();
            _rowsSlider = new Slider { Style = (Style)FindResource("FluentSliderStyle"), Minimum = 1, Maximum = 24, Value = 4, IsSnapToTickEnabled = true, TickFrequency = 1, SmallChange = 1 };
            _rowsSlider.ValueChanged += (s, e) => UpdateCustomPreview();
            _matrixPanel.Children.Add(_colsSlider);
            _matrixPanel.Children.Add(_rowsSlider);
            cForm.Children.Add(_matrixPanel);

            var customAddBtn = new Button { Style = (Style)FindResource("FluentAccentButtonStyle"), Content = isReplace ? "生成并更换模型（自动存为本地 JSON）" : "生成并添加到目标通道（自动存为本地 JSON）", Height = 32, Margin = new Thickness(0, 6, 0, 0) };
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
            bool changed = (showCustom && _customPanel.Visibility != Visibility.Visible) ||
                           (!showCustom && _libPanel.Visibility != Visibility.Visible);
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
            if (IsLoaded && changed)
                ThemeManager.AnimateHorizontalEntrance(showCustom ? (UIElement)_customPanel : _libPanel, showCustom ? 10 : -10, 170);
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
                ThemeManager.ShowFluentAlert(this, "导入模型失败", "无法解析该 JSON 文件，请确认其包含有效的 LedCoordinates 灯珠坐标数组。");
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
