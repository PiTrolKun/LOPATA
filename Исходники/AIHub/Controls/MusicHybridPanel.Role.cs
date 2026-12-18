using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Markup;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using RadioButton = System.Windows.Controls.RadioButton;

namespace AIHub.Controls;

internal sealed partial class MusicHybridPanel
{
    // One instance of each template per panel. The window's regular combo reserves 44 px
    // for the arrow and padding, which would hide values in the narrow workspace layout.
    private static ResourceDictionary CreateTemplates() => (ResourceDictionary)XamlReader.Parse("""
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <ControlTemplate x:Key="Role" TargetType="RadioButton">
            <Border x:Name="Frame" CornerRadius="10" BorderThickness="1.25" Background="Transparent"
                    BorderBrush="{DynamicResource LineBrush}">
              <Grid>
                <Border x:Name="Tint" CornerRadius="9" Opacity="0" Background="{TemplateBinding Foreground}"/>
                <Grid Width="17" Height="17" Margin="{TemplateBinding Padding}" HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}"
                      VerticalAlignment="{TemplateBinding VerticalContentAlignment}">
                  <Ellipse x:Name="Ring" StrokeThickness="1.5" Stroke="{DynamicResource TextSecondaryBrush}"/>
                  <Ellipse x:Name="Dot" Margin="4" Fill="{TemplateBinding Foreground}" Visibility="Collapsed"/>
                </Grid>
              </Grid>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsChecked" Value="True">
                <Setter TargetName="Frame" Property="BorderBrush" Value="{Binding Foreground, RelativeSource={RelativeSource TemplatedParent}}"/>
                <Setter TargetName="Tint" Property="Opacity" Value=".09"/>
                <Setter TargetName="Ring" Property="Stroke" Value="{Binding Foreground, RelativeSource={RelativeSource TemplatedParent}}"/>
                <Setter TargetName="Dot" Property="Visibility" Value="Visible"/>
              </Trigger>
              <Trigger Property="IsMouseOver" Value="True">
                <Setter TargetName="Tint" Property="Opacity" Value=".15"/>
              </Trigger>
              <Trigger Property="IsKeyboardFocused" Value="True">
                <Setter TargetName="Frame" Property="BorderBrush" Value="{DynamicResource TextPrimaryBrush}"/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
          <ControlTemplate x:Key="Choice" TargetType="ComboBox">
            <Grid>
              <ToggleButton IsChecked="{Binding IsDropDownOpen, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}"
                            Focusable="False" ClickMode="Press" Cursor="Hand">
                <ToggleButton.Template>
                  <ControlTemplate TargetType="ToggleButton">
                    <Border Background="{DynamicResource SecondaryButtonBackgroundBrush}" CornerRadius="6">
                      <Path Data="M0,0 L4,4 L8,0" StrokeThickness="1.4" StrokeLineJoin="Round"
                            Stroke="{DynamicResource TextPrimaryBrush}" HorizontalAlignment="Right"
                            VerticalAlignment="Center" Margin="0,0,8,0"/>
                    </Border>
                  </ControlTemplate>
                </ToggleButton.Template>
              </ToggleButton>
              <Viewbox Margin="7,2,22,2" IsHitTestVisible="False" HorizontalAlignment="Left"
                       VerticalAlignment="Center" StretchDirection="DownOnly">
                <ContentPresenter Content="{TemplateBinding SelectionBoxItem}"
                                  ContentTemplate="{TemplateBinding SelectionBoxItemTemplate}"
                                  TextElement.Foreground="{DynamicResource TextPrimaryBrush}"/>
              </Viewbox>
              <Border x:Name="Outline" CornerRadius="6" BorderThickness="1" IsHitTestVisible="False"
                      BorderBrush="{DynamicResource LineBrush}"/>
              <Popup x:Name="PART_Popup" Placement="Bottom" AllowsTransparency="True" Focusable="False"
                     IsOpen="{TemplateBinding IsDropDownOpen}">
                <Border Background="{DynamicResource PanelBrush}" BorderBrush="{DynamicResource LineBrush}"
                        BorderThickness="1" CornerRadius="6" MinWidth="{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}">
                  <ScrollViewer MaxHeight="240" CanContentScroll="True">
                    <ItemsPresenter KeyboardNavigation.DirectionalNavigation="Contained"/>
                  </ScrollViewer>
                </Border>
              </Popup>
            </Grid>
            <ControlTemplate.Triggers>
              <Trigger Property="IsKeyboardFocusWithin" Value="True">
                <Setter TargetName="Outline" Property="BorderBrush" Value="{DynamicResource AccentBrush}"/>
              </Trigger>
              <Trigger Property="IsMouseOver" Value="True">
                <Setter TargetName="Outline" Property="BorderBrush" Value="{DynamicResource TextPrimaryBrush}"/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </ResourceDictionary>
        """);

    private sealed class Role
    {
        private readonly bool _ftw;
        private readonly RadioButton _selector;
        private readonly TextBlock _caption = MusicAudioUi.Text(12);
        private readonly Viewbox _captionBox = new() { HorizontalAlignment = HorizontalAlignment.Left,
            StretchDirection = StretchDirection.DownOnly, IsHitTestVisible = false, Height = 16 };
        private readonly StackPanel _info = new() { VerticalAlignment = VerticalAlignment.Center };
        private readonly ComboBox? _options;
        private readonly TextBlock? _fixed;
        internal Grid Root { get; } = new() { Height = 70, VerticalAlignment = VerticalAlignment.Center };
        internal bool Selected => _selector.IsChecked == true;
        internal void Select() => _selector.IsChecked = true;
        internal int Index
        {
            get => _options?.SelectedIndex ?? 0;
            set { if (_options is not null) _options.SelectedIndex = value; }
        }

        internal Role(string id, string group, bool ftw, bool fixedValue, ResourceDictionary templates, Action choose)
        {
            _ftw = ftw;
            _selector = new RadioButton
            {
                GroupName = group, Cursor = System.Windows.Input.Cursors.Hand,
                HorizontalContentAlignment = ftw ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                Template = (ControlTemplate)templates["Role"]
            };
            AutomationProperties.SetAutomationId(_selector, id);
            _selector.SetResourceReference(ForegroundProperty, ftw ? Blue : Mint);
            _selector.Checked += (_, _) => choose();
            Root.Children.Add(_selector);
            Root.Children.Add(_info);
            _caption.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            _captionBox.Child = _caption;
            _info.Children.Add(_captionBox);
            if (fixedValue)
            {
                _fixed = MusicAudioUi.Text(14);
                _info.Children.Add(new Viewbox { Height = 30, Child = _fixed, StretchDirection = StretchDirection.DownOnly,
                    HorizontalAlignment = HorizontalAlignment.Left });
            }
            else
            {
                _options = new ComboBox
                {
                    Height = 30, MinHeight = 0, MinWidth = 0, FontSize = 14,
                    Template = (ControlTemplate)templates["Choice"]
                };
                AutomationProperties.SetAutomationId(_options, id + ".Choice");
                _options.SelectionChanged += (_, _) => { if (Index >= 0) choose(); };
                _info.Children.Add(_options);
            }
            SizeFor(false);
        }

        internal void SizeFor(bool compact)
        {
            _selector.Padding = new(compact ? 6 : 8);
            _selector.VerticalContentAlignment = compact ? VerticalAlignment.Top : VerticalAlignment.Center;
            _info.Margin = compact ? new(5, 0, 5, 0) : _ftw ? new(33, 0, 10, 0) : new(10, 0, 33, 0);
            _captionBox.Margin = compact ? _ftw ? new(23, 0, 0, 4) : new(0, 0, 23, 4) : new(0, 0, 0, 3);
            _caption.FontSize = compact ? 11 : 12;
        }

        internal void Localize(string stage, string label, string[] choices)
        {
            var name = stage + " · " + (_ftw ? FtwName : FlashName);
            AutomationProperties.SetName(_selector, name);
            _selector.ToolTip = name;
            _caption.Text = label;
            if (_fixed is not null)
            {
                _fixed.Text = choices[0];
                _info.IsHitTestVisible = false;
                AutomationProperties.SetHelpText(_selector, label + " · " + choices[0]);
                return;
            }
            var options = _options!;
            AutomationProperties.SetName(options, name + " · " + label);
            options.ToolTip = name + " · " + label;
            var index = Index;
            options.Items.Clear();
            foreach (var choice in choices)
            {
                var item = new ComboBoxItem { Content = choice, ToolTip = choice };
                AutomationProperties.SetName(item, choice);
                options.Items.Add(item);
            }
            Index = Math.Max(0, index);
        }

        internal void SetAvailable(int index, bool available, string hint)
        {
            var item = (ComboBoxItem)_options!.Items[index];
            item.IsEnabled = available;
            item.ToolTip = available ? AutomationProperties.GetName(item) : hint;
            ToolTipService.SetShowOnDisabled(item, true);
        }
    }
}
