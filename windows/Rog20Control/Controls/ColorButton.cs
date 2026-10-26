using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;

namespace Rog20Control;

/// <summary>A colour swatch that opens a <see cref="ColorPicker"/> in a popup: for places too small for a whole picker.</summary>
public sealed class ColorButton : Button
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(string), typeof(ColorButton),
        new FrameworkPropertyMetadata("#FFFFFF", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((ColorButton)d).Paint()));

    private readonly Border _swatch;
    private readonly TextBlock _hex;
    private Popup? _popup;

    public ColorButton()
    {
        Style = (Style)Application.Current.FindResource("BtnSecondary");
        Padding = new Thickness(5, 4, 10, 4);
        HorizontalContentAlignment = HorizontalAlignment.Left;
        _swatch = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1),
            BorderBrush = (Brush)Application.Current.FindResource("EdgeStrong") };
        _hex = new TextBlock { FontFamily = (FontFamily)Application.Current.FindResource("Mono"), FontSize = 12, FontWeight = FontWeights.Normal,
            Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { _swatch, _hex } };
        ToolTip = "Pick a colour";
        Paint();
    }

    public string Value { get => (string)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    private void Paint()
    {
        var c = ColorPicker.ParseHex(Value) ?? Colors.White;
        _swatch.Background = new SolidColorBrush(c);
        _hex.Text = ColorPicker.Hex(c);
    }

    protected override void OnClick()
    {
        base.OnClick();
        if (_popup == null)
        {
            var picker = new ColorPicker { Width = 268, BoxHeight = 132 };
            picker.SetBinding(ColorPicker.ValueProperty, new Binding(nameof(Value)) { Source = this, Mode = BindingMode.TwoWay });
            _popup = new Popup
            {
                PlacementTarget = this, Placement = PlacementMode.Bottom, VerticalOffset = 6, StaysOpen = false, AllowsTransparency = true,
                PopupAnimation = PopupAnimation.Fade,
                Child = new Border
                {
                    Background = (Brush)Application.Current.FindResource("Surface2"), BorderBrush = (Brush)Application.Current.FindResource("EdgeStrong"),
                    BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(14), Child = picker,
                },
            };
        }
        _popup.IsOpen = true;
    }
}
