using System.Windows;
using System.Windows.Markup;

namespace CPUBoostSwitch;

/// <summary>
/// Стили ComboBox, ComboBoxItem и TextBox в цветах темы приложения. Стандартные шаблоны WPF
/// рисуют их белыми и в тёмной теме. Цвета берутся через DynamicResource из ресурсов главного
/// окна (CardBrush, CardAltBrush, TextBrush, BorderBrush, AccentBrush, AccentSoftBrush), поэтому
/// переключение темы перекрашивает элементы сразу, без перестройки страницы.
/// Словарь добавляется только в ресурсы главного окна: у других окон этих кистей нет.
/// </summary>
internal static class ThemedControls
{
    // Пространства имён XAML собираются из частей, как TaskSchemaNamespace в MainWindow.
    private static readonly string PresentationNs = "http" + "://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly string XamlNs = "http" + "://schemas.microsoft.com/winfx/2006/xaml";

    private const string Body = @"
  <Style x:Key='CbsComboToggle' TargetType='ToggleButton'>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='ClickMode' Value='Press'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ToggleButton'>
          <Border x:Name='Bd' Background='{DynamicResource CardAltBrush}' BorderBrush='{DynamicResource BorderBrush}'
                  BorderThickness='1' CornerRadius='6' SnapsToDevicePixels='True'>
            <Path HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,0,11,0'
                  Data='M0,0 L4,4 L8,0' Stroke='{DynamicResource MutedBrush}' StrokeThickness='1.5'
                  StrokeStartLineCap='Round' StrokeEndLineCap='Round'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource AccentBrush}'/>
            </Trigger>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource AccentBrush}'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='ComboBox'>
    <Setter Property='Foreground' Value='{DynamicResource TextBrush}'/>
    <Setter Property='MinHeight' Value='32'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='SnapsToDevicePixels' Value='True'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='ScrollViewer.HorizontalScrollBarVisibility' Value='Disabled'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ComboBox'>
          <Grid>
            <ToggleButton Style='{StaticResource CbsComboToggle}'
                          IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'/>
            <ContentPresenter IsHitTestVisible='False' Margin='10,0,30,0' VerticalAlignment='Center' HorizontalAlignment='Left'
                              Content='{TemplateBinding SelectionBoxItem}'
                              ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}'
                              ContentTemplateSelector='{TemplateBinding ItemTemplateSelector}'
                              TextBlock.Foreground='{TemplateBinding Foreground}'/>
            <Popup x:Name='PART_Popup' Placement='Bottom' AllowsTransparency='True' Focusable='False'
                   PopupAnimation='Fade' IsOpen='{TemplateBinding IsDropDownOpen}'>
              <Border Margin='0,4,0,0' Padding='4' CornerRadius='6' BorderThickness='1'
                      MinWidth='{TemplateBinding ActualWidth}' MaxHeight='{TemplateBinding MaxDropDownHeight}'
                      Background='{DynamicResource CardBrush}' BorderBrush='{DynamicResource BorderBrush}'>
                <ScrollViewer SnapsToDevicePixels='True' VerticalScrollBarVisibility='Auto'>
                  <ItemsPresenter KeyboardNavigation.DirectionalNavigation='Contained'/>
                </ScrollViewer>
              </Border>
            </Popup>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsEnabled' Value='False'>
              <Setter Property='Opacity' Value='0.5'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='ComboBoxItem'>
    <Setter Property='Foreground' Value='{DynamicResource TextBrush}'/>
    <Setter Property='Padding' Value='8,6'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ComboBoxItem'>
          <Border x:Name='Bd' Background='Transparent' CornerRadius='4' Padding='{TemplateBinding Padding}'>
            <ContentPresenter/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsHighlighted' Value='True'>
              <Setter TargetName='Bd' Property='Background' Value='{DynamicResource CardAltBrush}'/>
            </Trigger>
            <Trigger Property='IsSelected' Value='True'>
              <Setter TargetName='Bd' Property='Background' Value='{DynamicResource AccentSoftBrush}'/>
              <Setter Property='Foreground' Value='{DynamicResource AccentBrush}'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='TextBox'>
    <Setter Property='Foreground' Value='{DynamicResource TextBrush}'/>
    <Setter Property='Background' Value='{DynamicResource CardAltBrush}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource BorderBrush}'/>
    <Setter Property='CaretBrush' Value='{DynamicResource TextBrush}'/>
    <Setter Property='SelectionBrush' Value='{DynamicResource AccentBrush}'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TextBox'>
          <Border x:Name='Bd' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
                  BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='6' SnapsToDevicePixels='True'>
            <ScrollViewer x:Name='PART_ContentHost' Focusable='False'
                          HorizontalScrollBarVisibility='Hidden' VerticalScrollBarVisibility='Hidden'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource AccentBrush}'/>
            </Trigger>
            <Trigger Property='IsKeyboardFocused' Value='True'>
              <Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource AccentBrush}'/>
            </Trigger>
            <Trigger Property='IsEnabled' Value='False'>
              <Setter Property='Opacity' Value='0.5'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
";

    /// <summary>Создаёт словарь стилей; при ошибке разбора возвращает null (останутся стандартные стили).</summary>
    public static ResourceDictionary? Create()
    {
        try
        {
            var xaml = $"<ResourceDictionary xmlns='{PresentationNs}' xmlns:x='{XamlNs}'>{Body}</ResourceDictionary>";
            return (ResourceDictionary)XamlReader.Parse(xaml);
        }
        catch (Exception error)
        {
            App.WriteCrashLog("Themed controls", error);
            return null;
        }
    }
}
