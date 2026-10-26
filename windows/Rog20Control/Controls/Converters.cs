using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace Rog20Control;

/// <summary>false/null/empty -> Collapsed; "Invert" as parameter flips it.</summary>
public sealed class VisibleWhen : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool on = value switch
        {
            bool b => b,
            string s => s.Length > 0,
            int i => i != 0,
            null => false,
            _ => true,
        };
        if (parameter as string == "Invert") on = !on;
        return on ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Engine state -> status dot colour.</summary>
public sealed class StateBrush : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Application.Current.FindResource(value switch
        {
            EngineState.Running => "Ok",
            EngineState.Starting => "Warn",
            EngineState.Unreachable => "Warn",
            _ => "Bad",
        });

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>true -> the Gold brush, false -> the Faint one (connected screens, active items).</summary>
public sealed class GoldWhen : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Application.Current.FindResource(value is true ? "Gold" : "Faint");

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Checks a RadioButton when the bound value equals the parameter (segmented controls).</summary>
public sealed class Equals : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.Ordinal);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? parameter! : Binding.DoNothing;
}

/// <summary>Gold border for the selected gallery card.</summary>
public sealed class SelectedBorder : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) =>
        (Brush)Application.Current.FindResource(values.Length == 2 && ReferenceEquals(values[0], values[1]) ? "Gold" : "Edge");

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>(fraction 0-1, width) -> fraction × width: the fill of a bar.</summary>
public sealed class Fraction : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) =>
        values is [double f, double w] && !double.IsNaN(f) ? Math.Clamp(f, 0, 1) * w : 0.0;

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
