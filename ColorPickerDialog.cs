using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace RgbLite
{
    /// <summary>
    /// Native Win11 Fluent Dark HSV color picker popup with real-time LED preview callback.
    /// </summary>
    public sealed class FluentColorPickerWindow : Window
    {
        readonly string _initialHex;
        readonly Action<string> _onLiveColorChanged;
        bool _accepted;
        bool _suppressEvents;

        double _hue; // 0..360
        double _sat; // 0..1
        double _val; // 0..1

        readonly Border _svBaseFill;
        readonly Grid _svArea;
        readonly Ellipse _svMarkerOuter;
        readonly Ellipse _svMarkerInner;
        readonly Grid _hueArea;
        readonly Border _hueThumb;
        readonly Border _previewSwatch;
        readonly TextBox _hexBox;
        readonly TextBlock _rgbInfoText;

        bool _draggingSv;
        bool _draggingHue;

        public string SelectedHex { get; private set; }

        public FluentColorPickerWindow(Window owner, string title, string initialHex, ResourceDictionary fluentRes, Action<string> onLiveColorChanged)
        {
            _initialHex = NormalizeHex(initialHex);
            SelectedHex = _initialHex;
            _onLiveColorChanged = onLiveColorChanged;

            byte ir, ig, ib;
            ParseHex(_initialHex, out ir, out ig, out ib);
            RgbToHsv(ir, ig, ib, out _hue, out _sat, out _val);

            Owner = owner;
            if (owner != null && owner.Icon != null) Icon = owner.Icon;
            Title = string.IsNullOrEmpty(title) ? "选择颜色" : ("选择颜色 · " + title);
            Width = 310;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            FontFamily = owner != null ? owner.FontFamily : new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI");
            ThemeManager.InstallResources(this);
            SetResourceReference(BackgroundProperty, "WindowFallbackBgBrush");

            SourceInitialized += (s, e) => ThemeManager.ApplyBackdropToWindow(this);
            KeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { _accepted = false; Close(); }
                else if (e.Key == Key.Enter) { _accepted = true; Close(); }
            };
            Closed += (s, e) =>
            {
                if (!_accepted && _onLiveColorChanged != null)
                    _onLiveColorChanged(_initialHex);
            };

            var root = new StackPanel { Margin = new Thickness(16, 12, 16, 14) };

            // 1. 2D Saturation x Value Color Square (GPU-accelerated layered gradients)
            var svBezel = new Border
            {
                Height = 175,
                CornerRadius = new CornerRadius(6),
                BorderBrush = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                ClipToBounds = true,
                Margin = new Thickness(0, 0, 0, 12)
            };

            _svArea = new Grid { Cursor = Cursors.Cross, Background = Brushes.Transparent };
            _svBaseFill = new Border();
            var whiteGrad = new Border
            {
                Background = new LinearGradientBrush(
                    Color.FromArgb(255, 255, 255, 255),
                    Color.FromArgb(0, 255, 255, 255),
                    new Point(0, 0.5), new Point(1, 0.5))
            };
            var blackGrad = new Border
            {
                Background = new LinearGradientBrush(
                    Color.FromArgb(0, 0, 0, 0),
                    Color.FromArgb(255, 0, 0, 0),
                    new Point(0.5, 0), new Point(0.5, 1))
            };

            var svOverlay = new Canvas { IsHitTestVisible = false };
            _svMarkerOuter = new Ellipse
            {
                Width = 14, Height = 14,
                Stroke = Brushes.White,
                StrokeThickness = 2,
                Fill = Brushes.Transparent
            };
            _svMarkerInner = new Ellipse
            {
                Width = 10, Height = 10,
                Stroke = new SolidColorBrush(Color.FromArgb(200, 0, 0, 0)),
                StrokeThickness = 1,
                Fill = Brushes.Transparent
            };
            svOverlay.Children.Add(_svMarkerOuter);
            svOverlay.Children.Add(_svMarkerInner);

            _svArea.Children.Add(_svBaseFill);
            _svArea.Children.Add(whiteGrad);
            _svArea.Children.Add(blackGrad);
            _svArea.Children.Add(svOverlay);

            _svArea.MouseLeftButtonDown += (s, e) => { _draggingSv = true; _svArea.CaptureMouse(); UpdateSvFromPoint(e.GetPosition(_svArea)); };
            _svArea.MouseMove += (s, e) => { if (_draggingSv) UpdateSvFromPoint(e.GetPosition(_svArea)); };
            _svArea.MouseLeftButtonUp += (s, e) => { if (_draggingSv) { _draggingSv = false; _svArea.ReleaseMouseCapture(); } };
            _svArea.SizeChanged += (s, e) => UpdateMarkers();

            svBezel.Child = _svArea;
            root.Children.Add(svBezel);

            // 2. Rainbow Hue Bar
            var hueGrad = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
            hueGrad.GradientStops.Add(new GradientStop(Color.FromRgb(255, 0, 0), 0.000));
            hueGrad.GradientStops.Add(new GradientStop(Color.FromRgb(255, 255, 0), 0.167));
            hueGrad.GradientStops.Add(new GradientStop(Color.FromRgb(0, 255, 0), 0.333));
            hueGrad.GradientStops.Add(new GradientStop(Color.FromRgb(0, 255, 255), 0.500));
            hueGrad.GradientStops.Add(new GradientStop(Color.FromRgb(0, 0, 255), 0.667));
            hueGrad.GradientStops.Add(new GradientStop(Color.FromRgb(255, 0, 255), 0.833));
            hueGrad.GradientStops.Add(new GradientStop(Color.FromRgb(255, 0, 0), 1.000));

            _hueArea = new Grid { Height = 20, Margin = new Thickness(0, 0, 0, 12), Cursor = Cursors.Hand, Background = Brushes.Transparent };
            var hueTrack = new Border
            {
                Height = 12,
                CornerRadius = new CornerRadius(6),
                Background = hueGrad,
                BorderBrush = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center
            };
            var hueCanvas = new Canvas { IsHitTestVisible = false };
            _hueThumb = new Border
            {
                Width = 16, Height = 16,
                CornerRadius = new CornerRadius(8),
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(32, 32, 36)),
                BorderThickness = new Thickness(2)
            };
            hueCanvas.Children.Add(_hueThumb);
            _hueArea.Children.Add(hueTrack);
            _hueArea.Children.Add(hueCanvas);

            _hueArea.MouseLeftButtonDown += (s, e) => { _draggingHue = true; _hueArea.CaptureMouse(); UpdateHueFromPoint(e.GetPosition(_hueArea)); };
            _hueArea.MouseMove += (s, e) => { if (_draggingHue) UpdateHueFromPoint(e.GetPosition(_hueArea)); };
            _hueArea.MouseLeftButtonUp += (s, e) => { if (_draggingHue) { _draggingHue = false; _hueArea.ReleaseMouseCapture(); } };
            _hueArea.SizeChanged += (s, e) => UpdateMarkers();

            root.Children.Add(_hueArea);

            // 3. Preview Swatch + Hex Input + RGB Readout
            var infoRow = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            infoRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            infoRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            infoRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _previewSwatch = new Border
            {
                Width = 36, Height = 36,
                CornerRadius = new CornerRadius(6),
                BorderBrush = new SolidColorBrush(Color.FromArgb(55, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center
            };
            infoRow.Children.Add(_previewSwatch);

            var hexStack = new StackPanel();
            _hexBox = new TextBox
            {
                Height = 28,
                Text = _initialHex
            };
            object tbStyle = TryFindResource("FluentTextBoxStyle");
            if (tbStyle is Style) _hexBox.Style = (Style)tbStyle;
            _hexBox.TextChanged += (s, e) =>
            {
                if (_suppressEvents) return;
                string raw = (_hexBox.Text ?? "").Trim().TrimStart('#');
                if (raw.Length == 6)
                {
                    byte r, g, b;
                    if (TryParseHex(raw, out r, out g, out b))
                    {
                        RgbToHsv(r, g, b, out _hue, out _sat, out _val);
                        SyncVisuals(false, true);
                    }
                }
            };
            hexStack.Children.Add(_hexBox);

            _rgbInfoText = new TextBlock
            {
                FontSize = 11,
                Margin = new Thickness(2, 4, 0, 0)
            };
            _rgbInfoText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            hexStack.Children.Add(_rgbInfoText);

            Grid.SetColumn(hexStack, 2);
            infoRow.Children.Add(hexStack);
            root.Children.Add(infoRow);

            // 3.5 Quick preset swatches (moved out of main inspector to keep main UI clean)
            var quickRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
            string[] quickHexes = new string[] { "#00B8FF", "#FF1800", "#00FF88", "#A855F7", "#FFD000", "#FF5CA8", "#FFFFFF", "#000000" };
            foreach (string qh in quickHexes)
            {
                string qCopy = qh;
                byte qr, qg, qb;
                TryParseHex(qCopy.TrimStart('#'), out qr, out qg, out qb);
                var sw = new Border
                {
                    Width = 24,
                    Height = 20,
                    CornerRadius = new CornerRadius(4),
                    Margin = new Thickness(0, 0, 6, 4),
                    Background = new SolidColorBrush(Color.FromRgb(qr, qg, qb)),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    ToolTip = qCopy
                };
                sw.SetResourceReference(Border.BorderBrushProperty, "SwatchBorderBrush");
                sw.MouseLeftButtonDown += (s, e) =>
                {
                    RgbToHsv(qr, qg, qb, out _hue, out _sat, out _val);
                    SyncVisuals(true, true);
                };
                quickRow.Children.Add(sw);
            }
            root.Children.Add(quickRow);

            // 4. Confirm / Cancel buttons
            var btnRow = new Grid();
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            object accentBtnStyleObj = TryFindResource("FluentAccentButtonStyle");
            object btnStyleObj = TryFindResource("FluentSubtleButtonStyle");
            var okBtn = new Button
            {
                Content = "确定",
                Height = 30
            };
            if (accentBtnStyleObj is Style) okBtn.Style = (Style)accentBtnStyleObj;
            else if (btnStyleObj is Style) { okBtn.Style = (Style)btnStyleObj; okBtn.SetResourceReference(Control.ForegroundProperty, "AccentBrush"); }
            okBtn.Click += (s, e) => { _accepted = true; Close(); };
            Grid.SetColumn(okBtn, 0);
            btnRow.Children.Add(okBtn);

            var cancelBtn = new Button
            {
                Content = "取消",
                Height = 30
            };
            if (btnStyleObj is Style) cancelBtn.Style = (Style)btnStyleObj;
            cancelBtn.Click += (s, e) => { _accepted = false; Close(); };
            Grid.SetColumn(cancelBtn, 2);
            btnRow.Children.Add(cancelBtn);

            root.Children.Add(btnRow);
            Content = root;

            Loaded += (s, e) => SyncVisuals(true, false);
        }

        void UpdateSvFromPoint(Point pt)
        {
            double w = Math.Max(1, _svArea.ActualWidth);
            double h = Math.Max(1, _svArea.ActualHeight);
            _sat = Math.Max(0, Math.Min(1, pt.X / w));
            _val = 1.0 - Math.Max(0, Math.Min(1, pt.Y / h));
            SyncVisuals(true, true);
        }

        void UpdateHueFromPoint(Point pt)
        {
            double w = Math.Max(1, _hueArea.ActualWidth);
            double t = Math.Max(0, Math.Min(1, pt.X / w));
            _hue = t * 359.99;
            SyncVisuals(true, true);
        }

        void SyncVisuals(bool updateHexBox, bool notifyLive)
        {
            byte hr, hg, hb;
            HsvToRgb(_hue, 1.0, 1.0, out hr, out hg, out hb);
            _svBaseFill.Background = new SolidColorBrush(Color.FromRgb(hr, hg, hb));

            byte r, g, b;
            HsvToRgb(_hue, _sat, _val, out r, out g, out b);
            string hex = string.Format("#{0:X2}{1:X2}{2:X2}", r, g, b);
            SelectedHex = hex;

            _previewSwatch.Background = new SolidColorBrush(Color.FromRgb(r, g, b));
            _rgbInfoText.Text = string.Format("R: {0}   G: {1}   B: {2}", r, g, b);

            if (updateHexBox)
            {
                _suppressEvents = true;
                _hexBox.Text = hex;
                _suppressEvents = false;
            }

            UpdateMarkers();

            if (notifyLive && _onLiveColorChanged != null)
                _onLiveColorChanged(hex);
        }

        void UpdateMarkers()
        {
            double sw = _svArea.ActualWidth;
            double sh = _svArea.ActualHeight;
            if (sw > 1 && sh > 1)
            {
                double x = _sat * sw;
                double y = (1.0 - _val) * sh;
                Canvas.SetLeft(_svMarkerOuter, x - 7);
                Canvas.SetTop(_svMarkerOuter, y - 7);
                Canvas.SetLeft(_svMarkerInner, x - 5);
                Canvas.SetTop(_svMarkerInner, y - 5);
            }

            double hw = _hueArea.ActualWidth;
            double hh = _hueArea.ActualHeight;
            if (hw > 1 && hh > 1)
            {
                double hx = (_hue / 360.0) * hw;
                Canvas.SetLeft(_hueThumb, Math.Max(0, Math.Min(hw - 16, hx - 8)));
                Canvas.SetTop(_hueThumb, (hh - 16) / 2.0);
            }
        }

        static string NormalizeHex(string hex)
        {
            byte r, g, b;
            ParseHex(hex, out r, out g, out b);
            return string.Format("#{0:X2}{1:X2}{2:X2}", r, g, b);
        }

        static void ParseHex(string hex, out byte r, out byte g, out byte b)
        {
            if (!TryParseHex((hex ?? "").Trim().TrimStart('#'), out r, out g, out b))
            {
                r = 0; g = 184; b = 255;
            }
        }

        static bool TryParseHex(string raw, out byte r, out byte g, out byte b)
        {
            r = g = b = 0;
            if (string.IsNullOrEmpty(raw) || raw.Length != 6) return false;
            try
            {
                r = Convert.ToByte(raw.Substring(0, 2), 16);
                g = Convert.ToByte(raw.Substring(2, 2), 16);
                b = Convert.ToByte(raw.Substring(4, 2), 16);
                return true;
            }
            catch { return false; }
        }

        static void RgbToHsv(byte r, byte g, byte b, out double h, out double s, out double v)
        {
            double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
            double max = Math.Max(rf, Math.Max(gf, bf));
            double min = Math.Min(rf, Math.Min(gf, bf));
            double delta = max - min;

            v = max;
            s = (max <= 0.0001) ? 0 : (delta / max);

            if (delta <= 0.0001) h = 0;
            else if (max == rf) h = 60.0 * (((gf - bf) / delta) % 6.0);
            else if (max == gf) h = 60.0 * (((bf - rf) / delta) + 2.0);
            else h = 60.0 * (((rf - gf) / delta) + 4.0);

            if (h < 0) h += 360.0;
        }

        static void HsvToRgb(double h, double s, double v, out byte r, out byte g, out byte b)
        {
            h = ((h % 360.0) + 360.0) % 360.0;
            double c = v * s;
            double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
            double m = v - c;
            double rf, gf, bf;

            if (h < 60)      { rf = c; gf = x; bf = 0; }
            else if (h < 120){ rf = x; gf = c; bf = 0; }
            else if (h < 180){ rf = 0; gf = c; bf = x; }
            else if (h < 240){ rf = 0; gf = x; bf = c; }
            else if (h < 300){ rf = x; gf = 0; bf = c; }
            else             { rf = c; gf = 0; bf = x; }

            r = (byte)Math.Round(Math.Max(0, Math.Min(255, (rf + m) * 255.0)));
            g = (byte)Math.Round(Math.Max(0, Math.Min(255, (gf + m) * 255.0)));
            b = (byte)Math.Round(Math.Max(0, Math.Min(255, (bf + m) * 255.0)));
        }

        void ApplyBackdrop()
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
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
                        Background = Brushes.Transparent;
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
    }
}
