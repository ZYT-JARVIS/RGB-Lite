using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

namespace RgbLite
{
    /// <summary>
    /// Reads Windows 11 Light/Dark app theme and official Explorer AccentPalette,
    /// maintaining live DynamicResource brushes for all windows and controls.
    /// </summary>
    public static class ThemeManager
    {
        public static bool IsLightTheme { get; private set; }
        public static Color AccentColor { get; private set; }
        public static Color AccentContrastColor { get; private set; }

        public const string FluentControlStylesXaml = @"
<ResourceDictionary xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
                    xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"">

    <Style x:Key=""FluentListBoxItemStyle"" TargetType=""{x:Type ListBoxItem}"">
        <Setter Property=""Foreground"" Value=""{DynamicResource TextListBrush}""/>
        <Setter Property=""FontSize"" Value=""12.5""/>
        <Setter Property=""Padding"" Value=""10,7""/>
        <Setter Property=""Margin"" Value=""0,1""/>
        <Setter Property=""Cursor"" Value=""Hand""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{x:Type ListBoxItem}"">
                    <Border x:Name=""Bd"" Background=""Transparent"" CornerRadius=""5"" Padding=""{TemplateBinding Padding}"">
                        <Grid>
                            <Border x:Name=""Pill"" Width=""3"" Height=""14"" CornerRadius=""1.5"" Background=""{DynamicResource AccentBrush}""
                                    HorizontalAlignment=""Left"" Margin=""-6,0,0,0"" Visibility=""Collapsed""/>
                            <ContentPresenter Margin=""4,0,0,0"" VerticalAlignment=""Center""/>
                        </Grid>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Setter TargetName=""Bd"" Property=""Background"" Value=""{DynamicResource ListHoverBrush}""/>
                        </Trigger>
                        <Trigger Property=""IsSelected"" Value=""True"">
                            <Setter TargetName=""Bd"" Property=""Background"" Value=""{DynamicResource ListSelectedBrush}""/>
                            <Setter TargetName=""Pill"" Property=""Visibility"" Value=""Visible""/>
                            <Setter Property=""Foreground"" Value=""{DynamicResource TextPrimaryBrush}""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key=""FluentTextBoxStyle"" TargetType=""{x:Type TextBox}"">
        <Setter Property=""Foreground"" Value=""{DynamicResource TextPrimaryBrush}""/>
        <Setter Property=""CaretBrush"" Value=""{DynamicResource AccentBrush}""/>
        <Setter Property=""Background"" Value=""{DynamicResource ControlBgBrush}""/>
        <Setter Property=""BorderBrush"" Value=""{DynamicResource ControlBorderBrush}""/>
        <Setter Property=""BorderThickness"" Value=""1""/>
        <Setter Property=""Height"" Value=""32""/>
        <Setter Property=""Padding"" Value=""10,0""/>
        <Setter Property=""FontSize"" Value=""12.5""/>
        <Setter Property=""VerticalContentAlignment"" Value=""Center""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{x:Type TextBox}"">
                    <Border x:Name=""Bd"" Background=""{TemplateBinding Background}"" BorderBrush=""{TemplateBinding BorderBrush}""
                            BorderThickness=""{TemplateBinding BorderThickness}"" CornerRadius=""4"">
                        <ScrollViewer x:Name=""PART_ContentHost"" Margin=""0"" VerticalAlignment=""Center""/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsKeyboardFocused"" Value=""True"">
                            <Setter TargetName=""Bd"" Property=""BorderBrush"" Value=""{DynamicResource AccentBrush}""/>
                            <Setter TargetName=""Bd"" Property=""Background"" Value=""{DynamicResource ControlHoverBgBrush}""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key=""FluentComboBoxItemStyle"" TargetType=""{x:Type ComboBoxItem}"">
        <Setter Property=""Foreground"" Value=""{DynamicResource TextPrimaryBrush}""/>
        <Setter Property=""FontSize"" Value=""12.5""/>
        <Setter Property=""Height"" Value=""30""/>
        <Setter Property=""Padding"" Value=""10,0,10,0""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{x:Type ComboBoxItem}"">
                    <Border x:Name=""Bd"" Background=""Transparent"" CornerRadius=""4"" Margin=""0,1"" Padding=""{TemplateBinding Padding}"">
                        <Grid>
                            <Border x:Name=""Pill"" Width=""3"" Height=""14"" CornerRadius=""1.5"" Background=""{DynamicResource AccentBrush}""
                                    HorizontalAlignment=""Left"" Margin=""-6,0,0,0"" Visibility=""Collapsed""/>
                            <ContentPresenter VerticalAlignment=""Center"" Margin=""4,0,0,0""/>
                        </Grid>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsHighlighted"" Value=""True"">
                            <Setter TargetName=""Bd"" Property=""Background"" Value=""{DynamicResource ListHoverBrush}""/>
                        </Trigger>
                        <Trigger Property=""IsSelected"" Value=""True"">
                            <Setter TargetName=""Bd"" Property=""Background"" Value=""{DynamicResource ListSelectedBrush}""/>
                            <Setter TargetName=""Pill"" Property=""Visibility"" Value=""Visible""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key=""FluentComboBoxStyle"" TargetType=""{x:Type ComboBox}"">
        <Setter Property=""Foreground"" Value=""{DynamicResource TextPrimaryBrush}""/>
        <Setter Property=""Background"" Value=""{DynamicResource ControlBgBrush}""/>
        <Setter Property=""BorderBrush"" Value=""{DynamicResource ControlBorderBrush}""/>
        <Setter Property=""Height"" Value=""30""/>
        <Setter Property=""FontSize"" Value=""12.5""/>
        <Setter Property=""ItemContainerStyle"" Value=""{StaticResource FluentComboBoxItemStyle}""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{x:Type ComboBox}"">
                    <Grid>
                        <ToggleButton Focusable=""False"" ClickMode=""Press""
                                      IsChecked=""{Binding Path=IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}"">
                            <ToggleButton.Template>
                                <ControlTemplate TargetType=""{x:Type ToggleButton}"">
                                    <Border x:Name=""MainBorder""
                                            Background=""{Binding Background, RelativeSource={RelativeSource AncestorType=ComboBox}}""
                                            BorderBrush=""{Binding BorderBrush, RelativeSource={RelativeSource AncestorType=ComboBox}}""
                                            BorderThickness=""1"" CornerRadius=""4"">
                                        <Grid>
                                            <Grid.ColumnDefinitions>
                                                <ColumnDefinition Width=""*""/>
                                                <ColumnDefinition Width=""24""/>
                                            </Grid.ColumnDefinitions>
                                            <Path Grid.Column=""1"" Data=""M 0 0 L 4 4 L 8 0"" Stroke=""{DynamicResource TextSecondaryBrush}"" StrokeThickness=""1.3""
                                                  HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
                                        </Grid>
                                    </Border>
                                    <ControlTemplate.Triggers>
                                        <Trigger Property=""IsMouseOver"" Value=""True"">
                                            <Setter TargetName=""MainBorder"" Property=""Background"" Value=""{DynamicResource ControlHoverBgBrush}""/>
                                        </Trigger>
                                        <Trigger Property=""IsChecked"" Value=""True"">
                                            <Setter TargetName=""MainBorder"" Property=""BorderBrush"" Value=""{DynamicResource AccentBrush}""/>
                                        </Trigger>
                                    </ControlTemplate.Triggers>
                                </ControlTemplate>
                            </ToggleButton.Template>
                        </ToggleButton>
                        <ContentPresenter IsHitTestVisible=""False"" Content=""{TemplateBinding SelectionBoxItem}""
                                          Margin=""10,0,26,0"" VerticalAlignment=""Center"" HorizontalAlignment=""Left""/>
                        <Popup Placement=""Bottom"" VerticalOffset=""4"" IsOpen=""{TemplateBinding IsDropDownOpen}""
                               AllowsTransparency=""True"" Focusable=""False"" PopupAnimation=""Fade"">
                            <Border MinWidth=""{TemplateBinding ActualWidth}"" MaxHeight=""240""
                                    Background=""{DynamicResource PopupBgBrush}"" BorderBrush=""{DynamicResource PopupBorderBrush}"" BorderThickness=""1"" CornerRadius=""8"" Padding=""4"">
                                <ScrollViewer VerticalScrollBarVisibility=""Auto"">
                                    <StackPanel IsItemsHost=""True""/>
                                </ScrollViewer>
                            </Border>
                        </Popup>
                    </Grid>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key=""FluentSliderStyle"" TargetType=""{x:Type Slider}"">
        <Setter Property=""Height"" Value=""22""/>
        <Setter Property=""IsMoveToPointEnabled"" Value=""True""/>
        <Setter Property=""SnapsToDevicePixels"" Value=""True""/>
        <Setter Property=""UseLayoutRounding"" Value=""True""/>
        <Setter Property=""Cursor"" Value=""Hand""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{x:Type Slider}"">
                    <Grid Height=""20"" VerticalAlignment=""Center"" SnapsToDevicePixels=""True"">
                        <Border Height=""4"" CornerRadius=""2"" Background=""{DynamicResource SliderTrackBrush}"" VerticalAlignment=""Center""/>
                        <Track x:Name=""PART_Track"" Height=""20"" VerticalAlignment=""Center"">
                            <Track.DecreaseRepeatButton>
                                <RepeatButton Command=""Slider.DecreaseLarge"" OverridesDefaultStyle=""True"" Focusable=""False"" VerticalAlignment=""Stretch"">
                                    <RepeatButton.Template>
                                        <ControlTemplate TargetType=""{x:Type RepeatButton}"">
                                            <Grid Background=""Transparent"" VerticalAlignment=""Stretch"">
                                                <Border Height=""4"" CornerRadius=""2,0,0,2"" Background=""{DynamicResource AccentBrush}"" VerticalAlignment=""Center""/>
                                            </Grid>
                                        </ControlTemplate>
                                    </RepeatButton.Template>
                                </RepeatButton>
                            </Track.DecreaseRepeatButton>
                            <Track.IncreaseRepeatButton>
                                <RepeatButton Command=""Slider.IncreaseLarge"" OverridesDefaultStyle=""True"" Focusable=""False"" VerticalAlignment=""Stretch"">
                                    <RepeatButton.Template>
                                        <ControlTemplate TargetType=""{x:Type RepeatButton}"">
                                            <Border Background=""Transparent""/>
                                        </ControlTemplate>
                                    </RepeatButton.Template>
                                </RepeatButton>
                            </Track.IncreaseRepeatButton>
                            <Track.Thumb>
                                <Thumb Width=""16"" Height=""20"" Focusable=""False"" VerticalAlignment=""Center"">
                                    <Thumb.Template>
                                        <ControlTemplate TargetType=""{x:Type Thumb}"">
                                            <Grid Width=""16"" Height=""20"" Background=""Transparent"">
                                                <Ellipse Width=""16"" Height=""16"" Fill=""{DynamicResource SliderThumbFillBrush}"" Stroke=""{DynamicResource SliderThumbStrokeBrush}"" StrokeThickness=""1"" VerticalAlignment=""Center"" HorizontalAlignment=""Center""/>
                                                <Ellipse x:Name=""Dot"" Width=""9"" Height=""9"" Fill=""{DynamicResource AccentBrush}"" VerticalAlignment=""Center"" HorizontalAlignment=""Center""/>
                                            </Grid>
                                            <ControlTemplate.Triggers>
                                                <Trigger Property=""IsMouseOver"" Value=""True"">
                                                    <Setter TargetName=""Dot"" Property=""Width"" Value=""11""/>
                                                    <Setter TargetName=""Dot"" Property=""Height"" Value=""11""/>
                                                </Trigger>
                                            </ControlTemplate.Triggers>
                                        </ControlTemplate>
                                    </Thumb.Template>
                                </Thumb>
                            </Track.Thumb>
                        </Track>
                    </Grid>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key=""FluentToggleStyle"" TargetType=""{x:Type CheckBox}"">
        <Setter Property=""Cursor"" Value=""Hand""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{x:Type CheckBox}"">
                    <Border x:Name=""Track"" Width=""36"" Height=""18"" CornerRadius=""9""
                            Background=""Transparent"" BorderBrush=""{DynamicResource ToggleBorderBrush}"" BorderThickness=""1.2"">
                        <Ellipse x:Name=""Knob"" Width=""10"" Height=""10"" Fill=""{DynamicResource ToggleKnobOffBrush}""
                                 HorizontalAlignment=""Left"" VerticalAlignment=""Center"" Margin=""3,0,0,0""/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsChecked"" Value=""True"">
                            <Setter TargetName=""Track"" Property=""Background"" Value=""{DynamicResource AccentBrush}""/>
                            <Setter TargetName=""Track"" Property=""BorderBrush"" Value=""{DynamicResource AccentBrush}""/>
                            <Setter TargetName=""Knob"" Property=""Fill"" Value=""{DynamicResource AccentContrastBrush}""/>
                            <Setter TargetName=""Knob"" Property=""HorizontalAlignment"" Value=""Right""/>
                            <Setter TargetName=""Knob"" Property=""Margin"" Value=""0,0,3,0""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key=""FluentSubtleButtonStyle"" TargetType=""{x:Type Button}"">
        <Setter Property=""Foreground"" Value=""{DynamicResource TextPrimaryBrush}""/>
        <Setter Property=""Background"" Value=""{DynamicResource ControlBgBrush}""/>
        <Setter Property=""BorderBrush"" Value=""{DynamicResource ControlBorderBrush}""/>
        <Setter Property=""BorderThickness"" Value=""1""/>
        <Setter Property=""Height"" Value=""28""/>
        <Setter Property=""Padding"" Value=""10,0""/>
        <Setter Property=""FontSize"" Value=""12""/>
        <Setter Property=""Cursor"" Value=""Hand""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{x:Type Button}"">
                    <Border x:Name=""Bd"" Background=""{TemplateBinding Background}"" BorderBrush=""{TemplateBinding BorderBrush}""
                            BorderThickness=""1"" CornerRadius=""4"" Padding=""{TemplateBinding Padding}"">
                        <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Setter TargetName=""Bd"" Property=""Background"" Value=""{DynamicResource ControlHoverBgBrush}""/>
                        </Trigger>
                        <Trigger Property=""IsPressed"" Value=""True"">
                            <Setter TargetName=""Bd"" Property=""Background"" Value=""{DynamicResource ControlPressedBgBrush}""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style TargetType=""{x:Type ScrollBar}"">
        <Setter Property=""Width"" Value=""8""/>
        <Setter Property=""MinWidth"" Value=""8""/>
        <Setter Property=""Background"" Value=""Transparent""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{x:Type ScrollBar}"">
                    <Grid Background=""Transparent"" Margin=""1,2"">
                        <Track x:Name=""PART_Track"" IsDirectionReversed=""True"">
                            <Track.DecreaseRepeatButton>
                                <RepeatButton Command=""ScrollBar.PageUpCommand"" OverridesDefaultStyle=""True"" Focusable=""False"">
                                    <RepeatButton.Template>
                                        <ControlTemplate TargetType=""{x:Type RepeatButton}"">
                                            <Border Background=""Transparent""/>
                                        </ControlTemplate>
                                    </RepeatButton.Template>
                                </RepeatButton>
                            </Track.DecreaseRepeatButton>
                            <Track.IncreaseRepeatButton>
                                <RepeatButton Command=""ScrollBar.PageDownCommand"" OverridesDefaultStyle=""True"" Focusable=""False"">
                                    <RepeatButton.Template>
                                        <ControlTemplate TargetType=""{x:Type RepeatButton}"">
                                            <Border Background=""Transparent""/>
                                        </ControlTemplate>
                                    </RepeatButton.Template>
                                </RepeatButton>
                            </Track.IncreaseRepeatButton>
                            <Track.Thumb>
                                <Thumb>
                                    <Thumb.Template>
                                        <ControlTemplate TargetType=""{x:Type Thumb}"">
                                            <Border x:Name=""ThumbBar"" Background=""{DynamicResource ScrollThumbBrush}"" CornerRadius=""3"" Margin=""1,0""/>
                                            <ControlTemplate.Triggers>
                                                <Trigger Property=""IsMouseOver"" Value=""True"">
                                                    <Setter TargetName=""ThumbBar"" Property=""Background"" Value=""{DynamicResource ScrollThumbHoverBrush}""/>
                                                </Trigger>
                                                <Trigger Property=""IsDragging"" Value=""True"">
                                                    <Setter TargetName=""ThumbBar"" Property=""Background"" Value=""{DynamicResource ScrollThumbDragBrush}""/>
                                                </Trigger>
                                            </ControlTemplate.Triggers>
                                        </ControlTemplate>
                                    </Thumb.Template>
                                </Thumb>
                            </Track.Thumb>
                        </Track>
                    </Grid>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

</ResourceDictionary>";

        public static void RefreshFromSystem()
        {
            IsLightTheme = ReadAppsUseLightTheme();
            AccentColor = ReadSystemAccentColor(IsLightTheme);
            double lum = 0.299 * AccentColor.R + 0.587 * AccentColor.G + 0.114 * AccentColor.B;
            AccentContrastColor = lum > 150 ? Color.FromRgb(13, 17, 23) : Color.FromRgb(255, 255, 255);
        }

        public static void InstallResources(Window win)
        {
            if (win == null) return;
            var styles = (ResourceDictionary)XamlReader.Parse(FluentControlStylesXaml);
            win.Resources.MergedDictionaries.Add(styles);
            ApplyBrushes(win.Resources);
            win.SetResourceReference(Window.ForegroundProperty, "TextPrimaryBrush");
        }

        public static void UpdateWindowTheme(Window win)
        {
            if (win == null) return;
            ApplyBrushes(win.Resources);
            ApplyBackdropToWindow(win);
        }

        public static void ApplyBrushes(ResourceDictionary res)
        {
            res["AccentBrush"]         = Freeze(new SolidColorBrush(AccentColor));
            res["AccentContrastBrush"] = Freeze(new SolidColorBrush(AccentContrastColor));

            if (IsLightTheme)
            {
                res["TextPrimaryBrush"]       = Freeze(new SolidColorBrush(Color.FromRgb(24, 24, 27)));
                res["TextListBrush"]          = Freeze(new SolidColorBrush(Color.FromRgb(38, 40, 46)));
                res["TextSecondaryBrush"]     = Freeze(new SolidColorBrush(Color.FromRgb(95, 100, 110)));
                res["TextMutedBrush"]         = Freeze(new SolidColorBrush(Color.FromRgb(130, 136, 146)));
                res["CardBgBrush"]            = Freeze(new SolidColorBrush(Color.FromArgb(185, 255, 255, 255)));
                res["CardBorderBrush"]        = Freeze(new SolidColorBrush(Color.FromArgb(26, 0, 0, 0)));
                res["SubTileBgBrush"]         = Freeze(new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)));
                res["SubTileBorderBrush"]     = Freeze(new SolidColorBrush(Color.FromArgb(22, 0, 0, 0)));
                res["ControlBgBrush"]         = Freeze(new SolidColorBrush(Color.FromArgb(165, 255, 255, 255)));
                res["ControlHoverBgBrush"]    = Freeze(new SolidColorBrush(Color.FromArgb(220, 248, 249, 252)));
                res["ControlPressedBgBrush"]  = Freeze(new SolidColorBrush(Color.FromArgb(24, 0, 0, 0)));
                res["ControlBorderBrush"]     = Freeze(new SolidColorBrush(Color.FromArgb(34, 0, 0, 0)));
                res["PopupBgBrush"]           = Freeze(new SolidColorBrush(Color.FromRgb(249, 249, 251)));
                res["PopupBorderBrush"]       = Freeze(new SolidColorBrush(Color.FromArgb(34, 0, 0, 0)));
                res["SliderTrackBrush"]       = Freeze(new SolidColorBrush(Color.FromArgb(46, 0, 0, 0)));
                res["SliderThumbFillBrush"]   = Freeze(new SolidColorBrush(Color.FromRgb(255, 255, 255)));
                res["SliderThumbStrokeBrush"] = Freeze(new SolidColorBrush(Color.FromArgb(42, 0, 0, 0)));
                res["ToggleBorderBrush"]      = Freeze(new SolidColorBrush(Color.FromRgb(118, 122, 132)));
                res["ToggleKnobOffBrush"]     = Freeze(new SolidColorBrush(Color.FromRgb(92, 96, 106)));
                res["ScrollThumbBrush"]       = Freeze(new SolidColorBrush(Color.FromArgb(62, 0, 0, 0)));
                res["ScrollThumbHoverBrush"]  = Freeze(new SolidColorBrush(Color.FromArgb(95, 0, 0, 0)));
                res["ScrollThumbDragBrush"]   = Freeze(new SolidColorBrush(Color.FromArgb(130, 0, 0, 0)));
                res["ListHoverBrush"]         = Freeze(new SolidColorBrush(Color.FromArgb(14, 0, 0, 0)));
                res["ListSelectedBrush"]      = Freeze(new SolidColorBrush(Color.FromArgb(22, 0, 0, 0)));
                res["TabActiveBgBrush"]       = Freeze(new SolidColorBrush(Color.FromArgb(225, 255, 255, 255)));
                res["SwatchBorderBrush"]      = Freeze(new SolidColorBrush(Color.FromArgb(60, 0, 0, 0)));
                res["WindowFallbackBgBrush"]  = Freeze(new SolidColorBrush(Color.FromRgb(243, 243, 246)));
            }
            else
            {
                res["TextPrimaryBrush"]       = Freeze(new SolidColorBrush(Color.FromRgb(243, 243, 243)));
                res["TextListBrush"]          = Freeze(new SolidColorBrush(Color.FromRgb(228, 232, 238)));
                res["TextSecondaryBrush"]     = Freeze(new SolidColorBrush(Color.FromRgb(154, 158, 166)));
                res["TextMutedBrush"]         = Freeze(new SolidColorBrush(Color.FromRgb(142, 149, 160)));
                res["CardBgBrush"]            = Freeze(new SolidColorBrush(Color.FromArgb(18, 255, 255, 255)));
                res["CardBorderBrush"]        = Freeze(new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)));
                res["SubTileBgBrush"]         = Freeze(new SolidColorBrush(Color.FromArgb(12, 255, 255, 255)));
                res["SubTileBorderBrush"]     = Freeze(new SolidColorBrush(Color.FromArgb(18, 255, 255, 255)));
                res["ControlBgBrush"]         = Freeze(new SolidColorBrush(Color.FromArgb(16, 255, 255, 255)));
                res["ControlHoverBgBrush"]    = Freeze(new SolidColorBrush(Color.FromArgb(26, 255, 255, 255)));
                res["ControlPressedBgBrush"]  = Freeze(new SolidColorBrush(Color.FromArgb(11, 255, 255, 255)));
                res["ControlBorderBrush"]     = Freeze(new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)));
                res["PopupBgBrush"]           = Freeze(new SolidColorBrush(Color.FromRgb(43, 45, 51)));
                res["PopupBorderBrush"]       = Freeze(new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)));
                res["SliderTrackBrush"]       = Freeze(new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)));
                res["SliderThumbFillBrush"]   = Freeze(new SolidColorBrush(Color.FromRgb(62, 66, 74)));
                res["SliderThumbStrokeBrush"] = Freeze(new SolidColorBrush(Color.FromArgb(50, 255, 255, 255)));
                res["ToggleBorderBrush"]      = Freeze(new SolidColorBrush(Color.FromRgb(142, 148, 160)));
                res["ToggleKnobOffBrush"]     = Freeze(new SolidColorBrush(Color.FromRgb(200, 205, 214)));
                res["ScrollThumbBrush"]       = Freeze(new SolidColorBrush(Color.FromArgb(56, 255, 255, 255)));
                res["ScrollThumbHoverBrush"]  = Freeze(new SolidColorBrush(Color.FromArgb(96, 255, 255, 255)));
                res["ScrollThumbDragBrush"]   = Freeze(new SolidColorBrush(Color.FromArgb(136, 255, 255, 255)));
                res["ListHoverBrush"]         = Freeze(new SolidColorBrush(Color.FromArgb(20, 255, 255, 255)));
                res["ListSelectedBrush"]      = Freeze(new SolidColorBrush(Color.FromArgb(26, 255, 255, 255)));
                res["TabActiveBgBrush"]       = Freeze(new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)));
                res["SwatchBorderBrush"]      = Freeze(new SolidColorBrush(Color.FromArgb(75, 255, 255, 255)));
                res["WindowFallbackBgBrush"]  = Freeze(new SolidColorBrush(Color.FromRgb(32, 32, 34)));
            }
        }

        public static void ApplyBackdropToWindow(Window win)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(win).Handle;
                if (hwnd == IntPtr.Zero) return;
                int dark = IsLightTheme ? 0 : 1;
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
                        win.Background = Brushes.Transparent;
                        return;
                    }
                }
                win.SetResourceReference(Window.BackgroundProperty, "WindowFallbackBgBrush");
            }
            catch { }
        }

        static bool ReadAppsUseLightTheme()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (k != null)
                    {
                        object v = k.GetValue("AppsUseLightTheme");
                        if (v != null) return Convert.ToInt32(v) != 0;
                    }
                }
            }
            catch { }
            return false;
        }

        static Color ReadSystemAccentColor(bool lightTheme)
        {
            // 1. Official Windows 10/11 Explorer AccentPalette (8 RGBA colors: Light3, Light2, Light1, Base, Dark1, Dark2, Dark3)
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent"))
                {
                    if (k != null)
                    {
                        byte[] pal = k.GetValue("AccentPalette") as byte[];
                        if (pal != null && pal.Length >= 28)
                        {
                            // Light2 (index 1 -> offset 4) for Dark Mode; Dark1 (index 4 -> offset 16) for Light Mode
                            int off = lightTheme ? 16 : 4;
                            return Color.FromRgb(pal[off], pal[off + 1], pal[off + 2]);
                        }
                    }
                }
            }
            catch { }

            // 2. Fallback: DWM AccentColor (ABGR) or SystemParameters.WindowGlassColor
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM"))
                {
                    if (k != null)
                    {
                        object v = k.GetValue("AccentColor");
                        if (v != null)
                        {
                            uint abgr = unchecked((uint)Convert.ToInt32(v));
                            return Color.FromRgb((byte)(abgr & 0xFF), (byte)((abgr >> 8) & 0xFF), (byte)((abgr >> 16) & 0xFF));
                        }
                    }
                }
            }
            catch { }

            try
            {
                Color c = SystemParameters.WindowGlassColor;
                if (c.A > 0) return Color.FromRgb(c.R, c.G, c.B);
            }
            catch { }

            return lightTheme ? Color.FromRgb(0, 103, 192) : Color.FromRgb(96, 205, 255);
        }

        static T Freeze<T>(T f) where T : Freezable { if (f.CanFreeze) f.Freeze(); return f; }

        [StructLayout(LayoutKind.Sequential)]
        struct MARGINS { public int Left, Right, Top, Bottom; }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("dwmapi.dll")]
        static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS pMarInset);
    }
}
