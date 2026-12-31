using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;

namespace RgbLite
{
    /// <summary>
    /// Reads Windows 11 Light/Dark app theme and official Explorer AccentPalette,
    /// maintaining live DynamicResource brushes, Fluent animated control templates,
    /// and lightweight GPU-accelerated UI transition helpers.
    /// </summary>
    public static class ThemeManager
    {
        sealed class AnimState
        {
            public int Version;
        }

        static readonly ConditionalWeakTable<UIElement, AnimState> _animStates = new ConditionalWeakTable<UIElement, AnimState>();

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
                    <Grid>
                        <Border x:Name=""HoverBg"" Background=""{DynamicResource ListHoverBrush}"" CornerRadius=""5"" Opacity=""0"" IsHitTestVisible=""False""/>
                        <Border x:Name=""SelectBg"" Background=""{DynamicResource ListSelectedBrush}"" CornerRadius=""5"" Opacity=""0"" IsHitTestVisible=""False""/>
                        <Border x:Name=""Bd"" Background=""Transparent"" CornerRadius=""5"" Padding=""{TemplateBinding Padding}"">
                            <Grid>
                                <Border x:Name=""Pill"" Width=""3"" Height=""14"" CornerRadius=""1.5"" Background=""{DynamicResource AccentBrush}""
                                        HorizontalAlignment=""Left"" Margin=""-6,0,0,0"" Opacity=""0"" RenderTransformOrigin=""0.5,0.5"" IsHitTestVisible=""False"">
                                    <Border.RenderTransform>
                                        <ScaleTransform ScaleX=""1"" ScaleY=""0.25""/>
                                    </Border.RenderTransform>
                                </Border>
                                <ContentPresenter Margin=""4,0,0,0"" VerticalAlignment=""Center""/>
                            </Grid>
                        </Border>
                    </Grid>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Trigger.EnterActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""HoverBg"" Storyboard.TargetProperty=""Opacity"" To=""1"" Duration=""0:0:0.11"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.EnterActions>
                            <Trigger.ExitActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""HoverBg"" Storyboard.TargetProperty=""Opacity"" To=""0"" Duration=""0:0:0.16"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.ExitActions>
                        </Trigger>
                        <Trigger Property=""IsSelected"" Value=""True"">
                            <Setter Property=""Foreground"" Value=""{DynamicResource TextPrimaryBrush}""/>
                            <Trigger.EnterActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""SelectBg"" Storyboard.TargetProperty=""Opacity"" To=""1"" Duration=""0:0:0.14"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                        <DoubleAnimation Storyboard.TargetName=""Pill"" Storyboard.TargetProperty=""Opacity"" To=""1"" Duration=""0:0:0.14""/>
                                        <DoubleAnimation Storyboard.TargetName=""Pill"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(ScaleTransform.ScaleY)"" To=""1"" Duration=""0:0:0.19"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.EnterActions>
                            <Trigger.ExitActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""SelectBg"" Storyboard.TargetProperty=""Opacity"" To=""0"" Duration=""0:0:0.15""/>
                                        <DoubleAnimation Storyboard.TargetName=""Pill"" Storyboard.TargetProperty=""Opacity"" To=""0"" Duration=""0:0:0.12""/>
                                        <DoubleAnimation Storyboard.TargetName=""Pill"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(ScaleTransform.ScaleY)"" To=""0.25"" Duration=""0:0:0.13"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseIn""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.ExitActions>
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
                    <Grid>
                        <Border x:Name=""Bd"" Background=""{TemplateBinding Background}"" BorderBrush=""{TemplateBinding BorderBrush}""
                                BorderThickness=""{TemplateBinding BorderThickness}"" CornerRadius=""4""/>
                        <Border x:Name=""HoverBg"" Background=""{DynamicResource ControlHoverBgBrush}"" CornerRadius=""4"" Opacity=""0"" IsHitTestVisible=""False""/>
                        <Border x:Name=""FocusBg"" Background=""{DynamicResource ControlHoverBgBrush}"" BorderBrush=""{DynamicResource AccentBrush}""
                                BorderThickness=""1"" CornerRadius=""4"" Opacity=""0"" IsHitTestVisible=""False""/>
                        <ScrollViewer x:Name=""PART_ContentHost"" Margin=""1,0"" VerticalAlignment=""Center""/>
                    </Grid>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Trigger.EnterActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""HoverBg"" Storyboard.TargetProperty=""Opacity"" To=""1"" Duration=""0:0:0.11""/>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.EnterActions>
                            <Trigger.ExitActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""HoverBg"" Storyboard.TargetProperty=""Opacity"" To=""0"" Duration=""0:0:0.15""/>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.ExitActions>
                        </Trigger>
                        <Trigger Property=""IsKeyboardFocused"" Value=""True"">
                            <Trigger.EnterActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""FocusBg"" Storyboard.TargetProperty=""Opacity"" To=""1"" Duration=""0:0:0.14"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.EnterActions>
                            <Trigger.ExitActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""FocusBg"" Storyboard.TargetProperty=""Opacity"" To=""0"" Duration=""0:0:0.16""/>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.ExitActions>
                        </Trigger>
                        <Trigger Property=""IsEnabled"" Value=""False"">
                            <Setter Property=""Opacity"" Value=""0.45""/>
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
                    <Grid Margin=""0,1"">
                        <Border x:Name=""HoverBg"" Background=""{DynamicResource ListHoverBrush}"" CornerRadius=""4"" Opacity=""0"" IsHitTestVisible=""False""/>
                        <Border x:Name=""SelectBg"" Background=""{DynamicResource ListSelectedBrush}"" CornerRadius=""4"" Opacity=""0"" IsHitTestVisible=""False""/>
                        <Border x:Name=""Bd"" Background=""Transparent"" CornerRadius=""4"" Padding=""{TemplateBinding Padding}"">
                            <Grid>
                                <Border x:Name=""Pill"" Width=""3"" Height=""14"" CornerRadius=""1.5"" Background=""{DynamicResource AccentBrush}""
                                        HorizontalAlignment=""Left"" Margin=""-6,0,0,0"" Opacity=""0"" RenderTransformOrigin=""0.5,0.5"" IsHitTestVisible=""False"">
                                    <Border.RenderTransform>
                                        <ScaleTransform ScaleX=""1"" ScaleY=""0.25""/>
                                    </Border.RenderTransform>
                                </Border>
                                <ContentPresenter VerticalAlignment=""Center"" Margin=""4,0,0,0""/>
                            </Grid>
                        </Border>
                    </Grid>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsHighlighted"" Value=""True"">
                            <Trigger.EnterActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""HoverBg"" Storyboard.TargetProperty=""Opacity"" To=""1"" Duration=""0:0:0.10""/>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.EnterActions>
                            <Trigger.ExitActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""HoverBg"" Storyboard.TargetProperty=""Opacity"" To=""0"" Duration=""0:0:0.14""/>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.ExitActions>
                        </Trigger>
                        <Trigger Property=""IsSelected"" Value=""True"">
                            <Trigger.EnterActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""SelectBg"" Storyboard.TargetProperty=""Opacity"" To=""1"" Duration=""0:0:0.13""/>
                                        <DoubleAnimation Storyboard.TargetName=""Pill"" Storyboard.TargetProperty=""Opacity"" To=""1"" Duration=""0:0:0.13""/>
                                        <DoubleAnimation Storyboard.TargetName=""Pill"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(ScaleTransform.ScaleY)"" To=""1"" Duration=""0:0:0.17"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.EnterActions>
                            <Trigger.ExitActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""SelectBg"" Storyboard.TargetProperty=""Opacity"" To=""0"" Duration=""0:0:0.13""/>
                                        <DoubleAnimation Storyboard.TargetName=""Pill"" Storyboard.TargetProperty=""Opacity"" To=""0"" Duration=""0:0:0.11""/>
                                        <DoubleAnimation Storyboard.TargetName=""Pill"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(ScaleTransform.ScaleY)"" To=""0.25"" Duration=""0:0:0.11""/>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.ExitActions>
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
        <Setter Property=""Cursor"" Value=""Hand""/>
        <Setter Property=""ItemContainerStyle"" Value=""{StaticResource FluentComboBoxItemStyle}""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{x:Type ComboBox}"">
                    <Grid>
                        <ToggleButton Focusable=""False"" ClickMode=""Press""
                                      IsChecked=""{Binding Path=IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}"">
                            <ToggleButton.Template>
                                <ControlTemplate TargetType=""{x:Type ToggleButton}"">
                                    <Grid>
                                        <Border x:Name=""MainBorder""
                                                Background=""{Binding Background, RelativeSource={RelativeSource AncestorType=ComboBox}}""
                                                BorderBrush=""{Binding BorderBrush, RelativeSource={RelativeSource AncestorType=ComboBox}}""
                                                BorderThickness=""1"" CornerRadius=""4""/>
                                        <Border x:Name=""HoverBg"" Background=""{DynamicResource ControlHoverBgBrush}"" CornerRadius=""4"" Opacity=""0"" IsHitTestVisible=""False""/>
                                        <Border x:Name=""OpenBorder"" BorderBrush=""{DynamicResource AccentBrush}"" BorderThickness=""1"" CornerRadius=""4"" Opacity=""0"" IsHitTestVisible=""False""/>
                                        <Grid>
                                            <Grid.ColumnDefinitions>
                                                <ColumnDefinition Width=""*""/>
                                                <ColumnDefinition Width=""24""/>
                                            </Grid.ColumnDefinitions>
                                            <Path x:Name=""Chevron"" Grid.Column=""1"" Data=""M 0 0 L 4 4 L 8 0"" Stroke=""{DynamicResource TextSecondaryBrush}"" StrokeThickness=""1.3""
                                                  HorizontalAlignment=""Center"" VerticalAlignment=""Center"" RenderTransformOrigin=""0.5,0.5"">
                                                <Path.RenderTransform>
                                                    <RotateTransform Angle=""0""/>
                                                </Path.RenderTransform>
                                            </Path>
                                        </Grid>
                                    </Grid>
                                    <ControlTemplate.Triggers>
                                        <Trigger Property=""IsMouseOver"" Value=""True"">
                                            <Trigger.EnterActions>
                                                <BeginStoryboard>
                                                    <Storyboard>
                                                        <DoubleAnimation Storyboard.TargetName=""HoverBg"" Storyboard.TargetProperty=""Opacity"" To=""1"" Duration=""0:0:0.11""/>
                                                    </Storyboard>
                                                </BeginStoryboard>
                                            </Trigger.EnterActions>
                                            <Trigger.ExitActions>
                                                <BeginStoryboard>
                                                    <Storyboard>
                                                        <DoubleAnimation Storyboard.TargetName=""HoverBg"" Storyboard.TargetProperty=""Opacity"" To=""0"" Duration=""0:0:0.15""/>
                                                    </Storyboard>
                                                </BeginStoryboard>
                                            </Trigger.ExitActions>
                                        </Trigger>
                                        <Trigger Property=""IsChecked"" Value=""True"">
                                            <Trigger.EnterActions>
                                                <BeginStoryboard>
                                                    <Storyboard>
                                                        <DoubleAnimation Storyboard.TargetName=""OpenBorder"" Storyboard.TargetProperty=""Opacity"" To=""1"" Duration=""0:0:0.14""/>
                                                        <DoubleAnimation Storyboard.TargetName=""Chevron"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(RotateTransform.Angle)"" To=""180"" Duration=""0:0:0.17"">
                                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                                        </DoubleAnimation>
                                                    </Storyboard>
                                                </BeginStoryboard>
                                            </Trigger.EnterActions>
                                            <Trigger.ExitActions>
                                                <BeginStoryboard>
                                                    <Storyboard>
                                                        <DoubleAnimation Storyboard.TargetName=""OpenBorder"" Storyboard.TargetProperty=""Opacity"" To=""0"" Duration=""0:0:0.15""/>
                                                        <DoubleAnimation Storyboard.TargetName=""Chevron"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(RotateTransform.Angle)"" To=""0"" Duration=""0:0:0.17"">
                                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                                        </DoubleAnimation>
                                                    </Storyboard>
                                                </BeginStoryboard>
                                            </Trigger.ExitActions>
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
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsEnabled"" Value=""False"">
                            <Setter Property=""Opacity"" Value=""0.45""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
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
                                            <Grid Width=""16"" Height=""20"" Background=""Transparent"" UseLayoutRounding=""False"" SnapsToDevicePixels=""False"">
                                                <Ellipse Width=""16"" Height=""16"" Fill=""{DynamicResource SliderThumbFillBrush}"" Stroke=""{DynamicResource SliderThumbStrokeBrush}"" StrokeThickness=""1"" VerticalAlignment=""Center"" HorizontalAlignment=""Center""/>
                                                <Ellipse x:Name=""Dot"" Width=""8"" Height=""8"" Fill=""{DynamicResource AccentBrush}"" VerticalAlignment=""Center"" HorizontalAlignment=""Center"" RenderTransformOrigin=""0.5,0.5"">
                                                    <Ellipse.RenderTransform>
                                                        <TransformGroup>
                                                            <ScaleTransform ScaleX=""1"" ScaleY=""1""/>
                                                            <ScaleTransform ScaleX=""1"" ScaleY=""1""/>
                                                        </TransformGroup>
                                                    </Ellipse.RenderTransform>
                                                </Ellipse>
                                            </Grid>
                                            <ControlTemplate.Triggers>
                                                <Trigger Property=""IsMouseOver"" Value=""True"">
                                                    <Trigger.EnterActions>
                                                        <BeginStoryboard>
                                                            <Storyboard>
                                                                <DoubleAnimation Storyboard.TargetName=""Dot"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(TransformGroup.Children)[0].(ScaleTransform.ScaleX)"" To=""1.25"" Duration=""0:0:0.14"">
                                                                    <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                                                </DoubleAnimation>
                                                                <DoubleAnimation Storyboard.TargetName=""Dot"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(TransformGroup.Children)[0].(ScaleTransform.ScaleY)"" To=""1.25"" Duration=""0:0:0.14"">
                                                                    <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                                                </DoubleAnimation>
                                                            </Storyboard>
                                                        </BeginStoryboard>
                                                    </Trigger.EnterActions>
                                                    <Trigger.ExitActions>
                                                        <BeginStoryboard>
                                                            <Storyboard>
                                                                <DoubleAnimation Storyboard.TargetName=""Dot"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(TransformGroup.Children)[0].(ScaleTransform.ScaleX)"" To=""1"" Duration=""0:0:0.15"">
                                                                    <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                                                </DoubleAnimation>
                                                                <DoubleAnimation Storyboard.TargetName=""Dot"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(TransformGroup.Children)[0].(ScaleTransform.ScaleY)"" To=""1"" Duration=""0:0:0.15"">
                                                                    <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                                                </DoubleAnimation>
                                                            </Storyboard>
                                                        </BeginStoryboard>
                                                    </Trigger.ExitActions>
                                                </Trigger>
                                                <Trigger Property=""IsDragging"" Value=""True"">
                                                    <Trigger.EnterActions>
                                                        <BeginStoryboard>
                                                            <Storyboard>
                                                                <DoubleAnimation Storyboard.TargetName=""Dot"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(TransformGroup.Children)[1].(ScaleTransform.ScaleX)"" To=""0.75"" Duration=""0:0:0.09"">
                                                                    <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                                                </DoubleAnimation>
                                                                <DoubleAnimation Storyboard.TargetName=""Dot"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(TransformGroup.Children)[1].(ScaleTransform.ScaleY)"" To=""0.75"" Duration=""0:0:0.09"">
                                                                    <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                                                </DoubleAnimation>
                                                            </Storyboard>
                                                        </BeginStoryboard>
                                                    </Trigger.EnterActions>
                                                    <Trigger.ExitActions>
                                                        <BeginStoryboard>
                                                            <Storyboard>
                                                                <DoubleAnimation Storyboard.TargetName=""Dot"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(TransformGroup.Children)[1].(ScaleTransform.ScaleX)"" To=""1"" Duration=""0:0:0.14"">
                                                                    <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                                                </DoubleAnimation>
                                                                <DoubleAnimation Storyboard.TargetName=""Dot"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(TransformGroup.Children)[1].(ScaleTransform.ScaleY)"" To=""1"" Duration=""0:0:0.14"">
                                                                    <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                                                </DoubleAnimation>
                                                            </Storyboard>
                                                        </BeginStoryboard>
                                                    </Trigger.ExitActions>
                                                </Trigger>
                                            </ControlTemplate.Triggers>
                                        </ControlTemplate>
                                    </Thumb.Template>
                                </Thumb>
                            </Track.Thumb>
                        </Track>
                    </Grid>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsEnabled"" Value=""False"">
                            <Setter Property=""Opacity"" Value=""0.45""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key=""FluentToggleStyle"" TargetType=""{x:Type CheckBox}"">
        <Setter Property=""Cursor"" Value=""Hand""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{x:Type CheckBox}"">
                    <Grid Width=""36"" Height=""18"" Background=""Transparent"">
                        <Border x:Name=""OffTrack"" CornerRadius=""9"" Background=""Transparent"" BorderBrush=""{DynamicResource ToggleBorderBrush}"" BorderThickness=""1.2""/>
                        <Border x:Name=""OnTrack"" CornerRadius=""9"" Background=""{DynamicResource AccentBrush}"" Opacity=""0"" IsHitTestVisible=""False""/>
                        <Border x:Name=""Knob"" Width=""10"" Height=""10"" CornerRadius=""5"" Background=""{DynamicResource ToggleKnobOffBrush}""
                                HorizontalAlignment=""Left"" VerticalAlignment=""Center"" Margin=""4,0,0,0"" RenderTransformOrigin=""0.5,0.5"" IsHitTestVisible=""False"">
                            <Border.RenderTransform>
                                <TransformGroup>
                                    <ScaleTransform ScaleX=""1"" ScaleY=""1""/>
                                    <ScaleTransform ScaleX=""1"" ScaleY=""1""/>
                                    <TranslateTransform X=""0"" Y=""0""/>
                                </TransformGroup>
                            </Border.RenderTransform>
                            <Border x:Name=""KnobOnFill"" CornerRadius=""5"" Background=""{DynamicResource AccentContrastBrush}"" Opacity=""0"" IsHitTestVisible=""False""/>
                        </Border>
                    </Grid>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Trigger.EnterActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""Knob"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(TransformGroup.Children)[0].(ScaleTransform.ScaleX)"" To=""1.12"" Duration=""0:0:0.12"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                        <DoubleAnimation Storyboard.TargetName=""Knob"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(TransformGroup.Children)[0].(ScaleTransform.ScaleY)"" To=""1.12"" Duration=""0:0:0.12"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.EnterActions>
                            <Trigger.ExitActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""Knob"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(TransformGroup.Children)[0].(ScaleTransform.ScaleX)"" To=""1"" Duration=""0:0:0.14"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                        <DoubleAnimation Storyboard.TargetName=""Knob"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(TransformGroup.Children)[0].(ScaleTransform.ScaleY)"" To=""1"" Duration=""0:0:0.14"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.ExitActions>
                        </Trigger>
                        <Trigger Property=""IsPressed"" Value=""True"">
                            <Trigger.EnterActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""Knob"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(TransformGroup.Children)[1].(ScaleTransform.ScaleX)"" To=""1.26"" Duration=""0:0:0.08"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                        <DoubleAnimation Storyboard.TargetName=""Knob"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(TransformGroup.Children)[1].(ScaleTransform.ScaleY)"" To=""0.94"" Duration=""0:0:0.08"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.EnterActions>
                            <Trigger.ExitActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""Knob"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(TransformGroup.Children)[1].(ScaleTransform.ScaleX)"" To=""1"" Duration=""0:0:0.14"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                        <DoubleAnimation Storyboard.TargetName=""Knob"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(TransformGroup.Children)[1].(ScaleTransform.ScaleY)"" To=""1"" Duration=""0:0:0.14"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.ExitActions>
                        </Trigger>
                        <Trigger Property=""IsChecked"" Value=""True"">
                            <Trigger.EnterActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""OnTrack"" Storyboard.TargetProperty=""Opacity"" To=""1"" Duration=""0:0:0.16"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                        <DoubleAnimation Storyboard.TargetName=""KnobOnFill"" Storyboard.TargetProperty=""Opacity"" To=""1"" Duration=""0:0:0.15""/>
                                        <DoubleAnimation Storyboard.TargetName=""Knob"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(TransformGroup.Children)[2].(TranslateTransform.X)"" To=""18"" Duration=""0:0:0.19"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.EnterActions>
                            <Trigger.ExitActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""OnTrack"" Storyboard.TargetProperty=""Opacity"" To=""0"" Duration=""0:0:0.16"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                        <DoubleAnimation Storyboard.TargetName=""KnobOnFill"" Storyboard.TargetProperty=""Opacity"" To=""0"" Duration=""0:0:0.15""/>
                                        <DoubleAnimation Storyboard.TargetName=""Knob"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(TransformGroup.Children)[2].(TranslateTransform.X)"" To=""0"" Duration=""0:0:0.19"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.ExitActions>
                        </Trigger>
                        <Trigger Property=""IsEnabled"" Value=""False"">
                            <Setter Property=""Opacity"" Value=""0.45""/>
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
                            BorderThickness=""{TemplateBinding BorderThickness}"" CornerRadius=""4"" RenderTransformOrigin=""0.5,0.5"">
                        <Border.RenderTransform>
                            <ScaleTransform ScaleX=""1"" ScaleY=""1""/>
                        </Border.RenderTransform>
                        <Grid>
                            <Border x:Name=""HoverOverlay"" Background=""{DynamicResource ControlHoverBgBrush}"" CornerRadius=""3"" Opacity=""0"" IsHitTestVisible=""False""/>
                            <Border x:Name=""PressOverlay"" Background=""{DynamicResource ControlPressedBgBrush}"" CornerRadius=""3"" Opacity=""0"" IsHitTestVisible=""False""/>
                            <ContentPresenter Margin=""{TemplateBinding Padding}"" HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
                        </Grid>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Trigger.EnterActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""HoverOverlay"" Storyboard.TargetProperty=""Opacity"" To=""1"" Duration=""0:0:0.11"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.EnterActions>
                            <Trigger.ExitActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""HoverOverlay"" Storyboard.TargetProperty=""Opacity"" To=""0"" Duration=""0:0:0.16"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.ExitActions>
                        </Trigger>
                        <Trigger Property=""IsPressed"" Value=""True"">
                            <Trigger.EnterActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""PressOverlay"" Storyboard.TargetProperty=""Opacity"" To=""1"" Duration=""0:0:0.06""/>
                                        <DoubleAnimation Storyboard.TargetName=""Bd"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(ScaleTransform.ScaleX)"" To=""0.97"" Duration=""0:0:0.07"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                        <DoubleAnimation Storyboard.TargetName=""Bd"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(ScaleTransform.ScaleY)"" To=""0.97"" Duration=""0:0:0.07"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.EnterActions>
                            <Trigger.ExitActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""PressOverlay"" Storyboard.TargetProperty=""Opacity"" To=""0"" Duration=""0:0:0.13""/>
                                        <DoubleAnimation Storyboard.TargetName=""Bd"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(ScaleTransform.ScaleX)"" To=""1"" Duration=""0:0:0.14"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                        <DoubleAnimation Storyboard.TargetName=""Bd"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(ScaleTransform.ScaleY)"" To=""1"" Duration=""0:0:0.14"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.ExitActions>
                        </Trigger>
                        <Trigger Property=""IsEnabled"" Value=""False"">
                            <Setter Property=""Opacity"" Value=""0.45""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key=""FluentGhostButtonStyle"" TargetType=""{x:Type Button}"">
        <Setter Property=""Foreground"" Value=""{DynamicResource TextSecondaryBrush}""/>
        <Setter Property=""Background"" Value=""Transparent""/>
        <Setter Property=""BorderThickness"" Value=""0""/>
        <Setter Property=""Height"" Value=""26""/>
        <Setter Property=""Padding"" Value=""8,0""/>
        <Setter Property=""FontSize"" Value=""12""/>
        <Setter Property=""Cursor"" Value=""Hand""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{x:Type Button}"">
                    <Border x:Name=""Bd"" Background=""{TemplateBinding Background}"" CornerRadius=""4"" RenderTransformOrigin=""0.5,0.5"">
                        <Border.RenderTransform>
                            <ScaleTransform ScaleX=""1"" ScaleY=""1""/>
                        </Border.RenderTransform>
                        <Grid>
                            <Border x:Name=""HoverOverlay"" Background=""{DynamicResource ListHoverBrush}"" CornerRadius=""4"" Opacity=""0"" IsHitTestVisible=""False""/>
                            <Border x:Name=""PressOverlay"" Background=""{DynamicResource ControlPressedBgBrush}"" CornerRadius=""4"" Opacity=""0"" IsHitTestVisible=""False""/>
                            <ContentPresenter Margin=""{TemplateBinding Padding}"" HorizontalAlignment=""{TemplateBinding HorizontalContentAlignment}"" VerticalAlignment=""Center""/>
                        </Grid>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Setter Property=""Foreground"" Value=""{DynamicResource TextPrimaryBrush}""/>
                            <Trigger.EnterActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""HoverOverlay"" Storyboard.TargetProperty=""Opacity"" To=""1"" Duration=""0:0:0.10"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.EnterActions>
                            <Trigger.ExitActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""HoverOverlay"" Storyboard.TargetProperty=""Opacity"" To=""0"" Duration=""0:0:0.15""/>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.ExitActions>
                        </Trigger>
                        <Trigger Property=""IsPressed"" Value=""True"">
                            <Trigger.EnterActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""PressOverlay"" Storyboard.TargetProperty=""Opacity"" To=""1"" Duration=""0:0:0.06""/>
                                        <DoubleAnimation Storyboard.TargetName=""Bd"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(ScaleTransform.ScaleX)"" To=""0.97"" Duration=""0:0:0.07"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                        <DoubleAnimation Storyboard.TargetName=""Bd"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(ScaleTransform.ScaleY)"" To=""0.97"" Duration=""0:0:0.07"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.EnterActions>
                            <Trigger.ExitActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""PressOverlay"" Storyboard.TargetProperty=""Opacity"" To=""0"" Duration=""0:0:0.12""/>
                                        <DoubleAnimation Storyboard.TargetName=""Bd"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(ScaleTransform.ScaleX)"" To=""1"" Duration=""0:0:0.14"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                        <DoubleAnimation Storyboard.TargetName=""Bd"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(ScaleTransform.ScaleY)"" To=""1"" Duration=""0:0:0.14"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.ExitActions>
                        </Trigger>
                        <Trigger Property=""IsEnabled"" Value=""False"">
                            <Setter Property=""Opacity"" Value=""0.40""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key=""FluentAccentButtonStyle"" TargetType=""{x:Type Button}"">
        <Setter Property=""Foreground"" Value=""{DynamicResource AccentContrastBrush}""/>
        <Setter Property=""Background"" Value=""{DynamicResource AccentBrush}""/>
        <Setter Property=""BorderThickness"" Value=""0""/>
        <Setter Property=""Height"" Value=""26""/>
        <Setter Property=""Padding"" Value=""11,0""/>
        <Setter Property=""FontSize"" Value=""12""/>
        <Setter Property=""FontWeight"" Value=""SemiBold""/>
        <Setter Property=""Cursor"" Value=""Hand""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{x:Type Button}"">
                    <Border x:Name=""Bd"" Background=""{TemplateBinding Background}"" CornerRadius=""4"" RenderTransformOrigin=""0.5,0.5"">
                        <Border.RenderTransform>
                            <ScaleTransform ScaleX=""1"" ScaleY=""1""/>
                        </Border.RenderTransform>
                        <Grid>
                            <Border x:Name=""HoverOverlay"" Background=""#22FFFFFF"" CornerRadius=""4"" Opacity=""0"" IsHitTestVisible=""False""/>
                            <Border x:Name=""PressOverlay"" Background=""#26000000"" CornerRadius=""4"" Opacity=""0"" IsHitTestVisible=""False""/>
                            <ContentPresenter Margin=""{TemplateBinding Padding}"" HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
                        </Grid>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Trigger.EnterActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""HoverOverlay"" Storyboard.TargetProperty=""Opacity"" To=""1"" Duration=""0:0:0.10""/>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.EnterActions>
                            <Trigger.ExitActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""HoverOverlay"" Storyboard.TargetProperty=""Opacity"" To=""0"" Duration=""0:0:0.15""/>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.ExitActions>
                        </Trigger>
                        <Trigger Property=""IsPressed"" Value=""True"">
                            <Trigger.EnterActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""PressOverlay"" Storyboard.TargetProperty=""Opacity"" To=""1"" Duration=""0:0:0.06""/>
                                        <DoubleAnimation Storyboard.TargetName=""Bd"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(ScaleTransform.ScaleX)"" To=""0.97"" Duration=""0:0:0.07"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                        <DoubleAnimation Storyboard.TargetName=""Bd"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(ScaleTransform.ScaleY)"" To=""0.97"" Duration=""0:0:0.07"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.EnterActions>
                            <Trigger.ExitActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""PressOverlay"" Storyboard.TargetProperty=""Opacity"" To=""0"" Duration=""0:0:0.12""/>
                                        <DoubleAnimation Storyboard.TargetName=""Bd"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(ScaleTransform.ScaleX)"" To=""1"" Duration=""0:0:0.14"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                        <DoubleAnimation Storyboard.TargetName=""Bd"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(ScaleTransform.ScaleY)"" To=""1"" Duration=""0:0:0.14"">
                                            <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.ExitActions>
                        </Trigger>
                        <Trigger Property=""IsEnabled"" Value=""False"">
                            <Setter Property=""Opacity"" Value=""0.45""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key=""FluentMenuItemStyle"" TargetType=""{x:Type MenuItem}"">
        <Setter Property=""Foreground"" Value=""{DynamicResource TextPrimaryBrush}""/>
        <Setter Property=""FontSize"" Value=""12.5""/>
        <Setter Property=""Padding"" Value=""12,7""/>
        <Setter Property=""Cursor"" Value=""Hand""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{x:Type MenuItem}"">
                    <Grid Margin=""2,1"">
                        <Border x:Name=""HoverBg"" Background=""{DynamicResource ListHoverBrush}"" CornerRadius=""4"" Opacity=""0"" IsHitTestVisible=""False""/>
                        <Border Padding=""{TemplateBinding Padding}"">
                            <ContentPresenter ContentSource=""Header"" VerticalAlignment=""Center""/>
                        </Border>
                    </Grid>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsHighlighted"" Value=""True"">
                            <Trigger.EnterActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""HoverBg"" Storyboard.TargetProperty=""Opacity"" To=""1"" Duration=""0:0:0.09""/>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.EnterActions>
                            <Trigger.ExitActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""HoverBg"" Storyboard.TargetProperty=""Opacity"" To=""0"" Duration=""0:0:0.12""/>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.ExitActions>
                        </Trigger>
                        <Trigger Property=""IsEnabled"" Value=""False"">
                            <Setter Property=""Opacity"" Value=""0.40""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key=""FluentSeparatorStyle"" TargetType=""{x:Type Separator}"">
        <Setter Property=""Height"" Value=""1""/>
        <Setter Property=""Margin"" Value=""8,4""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{x:Type Separator}"">
                    <Border Height=""1"" Background=""{DynamicResource DividerBrush}"" SnapsToDevicePixels=""True""/>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key=""FluentContextMenuStyle"" TargetType=""{x:Type ContextMenu}"">
        <Style.Resources>
            <Style TargetType=""{x:Type MenuItem}"" BasedOn=""{StaticResource FluentMenuItemStyle}""/>
            <Style TargetType=""{x:Type Separator}"" BasedOn=""{StaticResource FluentSeparatorStyle}""/>
        </Style.Resources>
        <Setter Property=""OverridesDefaultStyle"" Value=""True""/>
        <Setter Property=""SnapsToDevicePixels"" Value=""True""/>
        <Setter Property=""HasDropShadow"" Value=""True""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{x:Type ContextMenu}"">
                    <Border Background=""{DynamicResource PopupBgBrush}"" BorderBrush=""{DynamicResource PopupBorderBrush}""
                            BorderThickness=""1"" CornerRadius=""8"" Padding=""3,4"" MinWidth=""160"">
                        <StackPanel IsItemsHost=""True"" KeyboardNavigation.DirectionalNavigation=""Cycle""/>
                    </Border>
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
                                            <Grid x:Name=""ThumbWrap"" Margin=""1,0"" RenderTransformOrigin=""1,0.5"">
                                                <Grid.RenderTransform>
                                                    <ScaleTransform ScaleX=""0.62"" ScaleY=""1""/>
                                                </Grid.RenderTransform>
                                                <Border x:Name=""ThumbBar"" Background=""{DynamicResource ScrollThumbBrush}"" CornerRadius=""3""/>
                                                <Border x:Name=""ThumbHover"" Background=""{DynamicResource ScrollThumbHoverBrush}"" CornerRadius=""3"" Opacity=""0"" IsHitTestVisible=""False""/>
                                                <Border x:Name=""ThumbDrag"" Background=""{DynamicResource ScrollThumbDragBrush}"" CornerRadius=""3"" Opacity=""0"" IsHitTestVisible=""False""/>
                                            </Grid>
                                            <ControlTemplate.Triggers>
                                                <Trigger Property=""IsMouseOver"" Value=""True"">
                                                    <Trigger.EnterActions>
                                                        <BeginStoryboard>
                                                            <Storyboard>
                                                                <DoubleAnimation Storyboard.TargetName=""ThumbWrap"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(ScaleTransform.ScaleX)"" To=""1"" Duration=""0:0:0.13"">
                                                                    <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                                                </DoubleAnimation>
                                                                <DoubleAnimation Storyboard.TargetName=""ThumbHover"" Storyboard.TargetProperty=""Opacity"" To=""1"" Duration=""0:0:0.12""/>
                                                            </Storyboard>
                                                        </BeginStoryboard>
                                                    </Trigger.EnterActions>
                                                    <Trigger.ExitActions>
                                                        <BeginStoryboard>
                                                            <Storyboard>
                                                                <DoubleAnimation Storyboard.TargetName=""ThumbWrap"" Storyboard.TargetProperty=""(UIElement.RenderTransform).(ScaleTransform.ScaleX)"" To=""0.62"" Duration=""0:0:0.18"">
                                                                    <DoubleAnimation.EasingFunction><CubicEase EasingMode=""EaseOut""/></DoubleAnimation.EasingFunction>
                                                                </DoubleAnimation>
                                                                <DoubleAnimation Storyboard.TargetName=""ThumbHover"" Storyboard.TargetProperty=""Opacity"" To=""0"" Duration=""0:0:0.16""/>
                                                            </Storyboard>
                                                        </BeginStoryboard>
                                                    </Trigger.ExitActions>
                                                </Trigger>
                                                <Trigger Property=""IsDragging"" Value=""True"">
                                                    <Trigger.EnterActions>
                                                        <BeginStoryboard>
                                                            <Storyboard>
                                                                <DoubleAnimation Storyboard.TargetName=""ThumbDrag"" Storyboard.TargetProperty=""Opacity"" To=""1"" Duration=""0:0:0.09""/>
                                                            </Storyboard>
                                                        </BeginStoryboard>
                                                    </Trigger.EnterActions>
                                                    <Trigger.ExitActions>
                                                        <BeginStoryboard>
                                                            <Storyboard>
                                                                <DoubleAnimation Storyboard.TargetName=""ThumbDrag"" Storyboard.TargetProperty=""Opacity"" To=""0"" Duration=""0:0:0.14""/>
                                                            </Storyboard>
                                                        </BeginStoryboard>
                                                    </Trigger.ExitActions>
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

            // Smooth Win11 Fluent content entrance for child dialogs/popups (safe with DWM Mica & no WebView2 airspace conflict)
            if (win.Owner != null)
            {
                bool played = false;
                win.Loaded += (s, e) =>
                {
                    if (played) return;
                    played = true;
                    var contentEl = win.Content as UIElement;
                    if (contentEl != null) AnimateEntrance(contentEl, 8, 190);
                };
            }
        }

        static TranslateTransform EnsureTranslateTransform(UIElement el)
        {
            var tt = el.RenderTransform as TranslateTransform;
            if (tt == null || tt.IsFrozen)
            {
                tt = new TranslateTransform();
                el.RenderTransform = tt;
            }
            return tt;
        }

        static int NextAnimVersion(UIElement el)
        {
            AnimState st = _animStates.GetOrCreateValue(el);
            st.Version++;
            return st.Version;
        }

        static int CurrentAnimVersion(UIElement el)
        {
            AnimState st;
            return _animStates.TryGetValue(el, out st) ? st.Version : 0;
        }

        public static void AnimateEntrance(UIElement el)
        {
            AnimateEntrance(el, 8, 180);
        }

        public static void AnimateEntrance(UIElement el, double offsetY, int durationMs)
        {
            if (el == null) return;
            NextAnimVersion(el);
            var tt = EnsureTranslateTransform(el);
            var dur = TimeSpan.FromMilliseconds(durationMs);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

            el.BeginAnimation(UIElement.OpacityProperty, null);
            tt.BeginAnimation(TranslateTransform.XProperty, null);
            tt.BeginAnimation(TranslateTransform.YProperty, null);
            tt.X = 0;

            var opAnim = new DoubleAnimation(0.0, 1.0, dur) { EasingFunction = ease };
            var yAnim = new DoubleAnimation(offsetY, 0.0, dur) { EasingFunction = ease };
            el.BeginAnimation(UIElement.OpacityProperty, opAnim);
            tt.BeginAnimation(TranslateTransform.YProperty, yAnim);
        }

        public static void AnimateHorizontalEntrance(UIElement el, double offsetX, int durationMs)
        {
            if (el == null) return;
            NextAnimVersion(el);
            var tt = EnsureTranslateTransform(el);
            var dur = TimeSpan.FromMilliseconds(durationMs);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

            el.BeginAnimation(UIElement.OpacityProperty, null);
            tt.BeginAnimation(TranslateTransform.XProperty, null);
            tt.BeginAnimation(TranslateTransform.YProperty, null);
            tt.Y = 0;

            var opAnim = new DoubleAnimation(0.0, 1.0, dur) { EasingFunction = ease };
            var xAnim = new DoubleAnimation(offsetX, 0.0, dur) { EasingFunction = ease };
            el.BeginAnimation(UIElement.OpacityProperty, opAnim);
            tt.BeginAnimation(TranslateTransform.XProperty, xAnim);
        }

        public static void AnimateReveal(UIElement el, double offsetY, int durationMs)
        {
            if (el == null) return;
            el.Visibility = Visibility.Visible;
            AnimateEntrance(el, offsetY, durationMs);
        }

        public static void AnimateCollapse(UIElement el, double offsetY, int durationMs)
        {
            if (el == null || el.Visibility != Visibility.Visible) return;
            int ver = NextAnimVersion(el);
            var tt = EnsureTranslateTransform(el);
            var dur = TimeSpan.FromMilliseconds(durationMs);
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };

            var opAnim = new DoubleAnimation(0.0, dur) { EasingFunction = ease };
            var yAnim = new DoubleAnimation(offsetY, dur) { EasingFunction = ease };
            opAnim.Completed += (s, e) =>
            {
                if (CurrentAnimVersion(el) != ver) return;
                el.Visibility = Visibility.Collapsed;
                el.BeginAnimation(UIElement.OpacityProperty, null);
                el.Opacity = 1.0;
                tt.BeginAnimation(TranslateTransform.YProperty, null);
                tt.Y = 0;
            };
            el.BeginAnimation(UIElement.OpacityProperty, opAnim);
            tt.BeginAnimation(TranslateTransform.YProperty, yAnim);
        }

        public static void AnimateOpacity(UIElement el, double toOpacity, int durationMs)
        {
            if (el == null) return;
            var dur = TimeSpan.FromMilliseconds(durationMs);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var opAnim = new DoubleAnimation(toOpacity, dur) { EasingFunction = ease };
            el.BeginAnimation(UIElement.OpacityProperty, opAnim);
        }

        public static void ShowFluentAlert(Window owner, string title, string message)
        {
            ShowFluentDialogCore(owner, title, null, null, null, message, "确定", null);
        }

        public static bool ShowFluentConfirm(Window owner, string title, string message, string confirmText, string cancelText)
        {
            return ShowFluentDialogCore(owner, title, null, null, null, message, confirmText ?? "确定", cancelText ?? "取消");
        }

        public static bool ShowFluentConfirm(Window owner, string title, string[] summaryLabels, string[] summaryValues, Color? swatchColor, string message, string confirmText, string cancelText)
        {
            return ShowFluentDialogCore(owner, title, summaryLabels, summaryValues, swatchColor, message, confirmText ?? "确定", cancelText ?? "取消");
        }

        static bool ShowFluentDialogCore(
            Window owner,
            string title,
            string[] summaryLabels,
            string[] summaryValues,
            Color? swatchColor,
            string message,
            string confirmText,
            string cancelText)
        {
            var dlg = new Window
            {
                Owner = owner,
                Title = title ?? "提示",
                Width = 420,
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                FontFamily = owner != null ? owner.FontFamily : new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI")
            };
            if (owner != null && owner.Icon != null) dlg.Icon = owner.Icon;

            InstallResources(dlg);
            dlg.SetResourceReference(Window.BackgroundProperty, "WindowFallbackBgBrush");
            dlg.SourceInitialized += (s, e) => ApplyBackdropToWindow(dlg);

            bool accepted = false;
            var root = new StackPanel { Margin = new Thickness(20, 14, 20, 18) };

            var titleTb = new TextBlock
            {
                Text = title ?? "提示",
                FontSize = 15.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 10),
                TextWrapping = TextWrapping.Wrap
            };
            titleTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            root.Children.Add(titleTb);

            // Optional structured summary card (e.g. Flash write target / mode / color swatch)
            if (summaryLabels != null && summaryValues != null && summaryLabels.Length > 0 && summaryLabels.Length == summaryValues.Length)
            {
                var card = new Border
                {
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(0),
                    Margin = new Thickness(0, 0, 0, 12)
                };
                card.SetResourceReference(Border.BackgroundProperty, "CardBgBrush");
                card.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");

                var sp = new StackPanel();
                for (int i = 0; i < summaryLabels.Length; i++)
                {
                    if (i > 0)
                    {
                        var div = new Border { Height = 1, Margin = new Thickness(12, 0, 12, 0) };
                        div.SetResourceReference(Border.BackgroundProperty, "DividerBrush");
                        sp.Children.Add(div);
                    }
                    var row = new Grid { Margin = new Thickness(12, 7, 12, 7) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                    var lbl = new TextBlock { Text = summaryLabels[i], FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
                    lbl.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                    row.Children.Add(lbl);

                    bool isColorRow = swatchColor.HasValue && i == summaryLabels.Length - 1 && summaryLabels[i] == "颜色";
                    if (isColorRow)
                    {
                        var cWrap = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                        var sw = new Border
                        {
                            Width = 14,
                            Height = 14,
                            CornerRadius = new CornerRadius(3),
                            Background = new SolidColorBrush(swatchColor.Value),
                            BorderThickness = new Thickness(1),
                            Margin = new Thickness(0, 0, 7, 0),
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        sw.SetResourceReference(Border.BorderBrushProperty, "SwatchBorderBrush");
                        var val = new TextBlock { Text = summaryValues[i], FontSize = 12.5, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center };
                        val.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
                        cWrap.Children.Add(sw);
                        cWrap.Children.Add(val);
                        Grid.SetColumn(cWrap, 1);
                        row.Children.Add(cWrap);
                    }
                    else
                    {
                        var val = new TextBlock { Text = summaryValues[i], FontSize = 12.5, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                        val.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
                        Grid.SetColumn(val, 1);
                        row.Children.Add(val);
                    }
                    sp.Children.Add(row);
                }
                card.Child = sp;
                root.Children.Add(card);
            }

            if (!string.IsNullOrWhiteSpace(message))
            {
                var bodyTb = new TextBlock
                {
                    Text = message,
                    FontSize = 12.5,
                    LineHeight = 20,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 18)
                };
                bodyTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                root.Children.Add(bodyTb);
            }

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };

            var okBtn = new Button
            {
                Style = (Style)dlg.FindResource("FluentAccentButtonStyle"),
                Content = confirmText ?? "确定",
                Height = 30,
                MinWidth = 84,
                Padding = new Thickness(16, 0, 16, 0)
            };
            okBtn.Click += (s, e) => { accepted = true; dlg.DialogResult = true; };
            btnRow.Children.Add(okBtn);

            if (!string.IsNullOrEmpty(cancelText))
            {
                var cancelBtn = new Button
                {
                    Style = (Style)dlg.FindResource("FluentSubtleButtonStyle"),
                    Content = cancelText,
                    Height = 30,
                    MinWidth = 76,
                    Padding = new Thickness(14, 0, 14, 0),
                    Margin = new Thickness(8, 0, 0, 0)
                };
                cancelBtn.Click += (s, e) => { accepted = false; dlg.DialogResult = false; };
                btnRow.Children.Add(cancelBtn);
            }

            root.Children.Add(btnRow);
            dlg.Content = root;

            dlg.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { accepted = false; dlg.DialogResult = false; }
                else if (e.Key == Key.Enter) { accepted = true; dlg.DialogResult = true; }
            };

            dlg.ShowDialog();
            return accepted;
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
                res["DividerBrush"]           = Freeze(new SolidColorBrush(Color.FromArgb(18, 0, 0, 0)));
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
                res["DividerBrush"]           = Freeze(new SolidColorBrush(Color.FromArgb(20, 255, 255, 255)));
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
