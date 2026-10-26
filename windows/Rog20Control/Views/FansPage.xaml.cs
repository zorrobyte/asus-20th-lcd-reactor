using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Rog20Control;

public partial class FansPage : UserControl
{
    public FansPage()
    {
        InitializeComponent();
        DataContext = App.Model;
    }

    /// <summary>Enter commits a typed value.</summary>
    private void OnFieldKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ((TextBox)sender).GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        Keyboard.ClearFocus();
    }

    /// <summary>Clicking a channel's header opens or closes its editor.</summary>
    private void OnChannelClick(object sender, MouseButtonEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d != null && d != sender; d = VisualTreeHelper.GetParent(d))
            if (d is ButtonBase or TextBoxBase) return;
        ((FanChannelModel)((FrameworkElement)sender).DataContext).IsExpanded ^= true;
    }

    private void OnCurveClick(object sender, MouseButtonEventArgs e) => App.Model!.Fans.Selected = (FanCurveModel)((FrameworkElement)sender).DataContext;

    /// <summary>A new point 5 °C past the last one, at its duty: a starting place to drag or type from.</summary>
    private void OnAddPoint(object sender, RoutedEventArgs e)
    {
        if (App.Model!.Fans.Selected is not { } curve) return;
        var last = curve.Curve.Points.LastOrDefault();
        curve.AddPoint(Math.Min((last?.T ?? 50) + 5, 100), last?.P ?? 50);
    }
}
