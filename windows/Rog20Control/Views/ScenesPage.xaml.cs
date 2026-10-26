using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Rog20Control;

/// <summary>One screen at a time: its playlist on the left, the scenes it can show on the right.</summary>
public partial class ScenesPage : UserControl
{
    public static readonly DependencyProperty ScreenProperty =
        DependencyProperty.Register(nameof(Screen), typeof(ScreenModel), typeof(ScenesPage), new PropertyMetadata(null));

    public static readonly DependencyProperty LibraryColumnsProperty =
        DependencyProperty.Register(nameof(LibraryColumns), typeof(int), typeof(ScenesPage), new PropertyMetadata(2));

    private const double CardWidth = 205;
    private readonly AppModel _model = App.Model!;

    public ScreenModel Screen { get => (ScreenModel)GetValue(ScreenProperty); set => SetValue(ScreenProperty, value); }
    public int LibraryColumns { get => (int)GetValue(LibraryColumnsProperty); set => SetValue(LibraryColumnsProperty, value); }

    public ScenesPage()
    {
        Screen = _model.Gpu;
        InitializeComponent();
        DataContext = _model;
        _model.PropertyChanged += OnModelChanged;
        UpdateCaption();
    }

    /// <summary>Shows a screen's playlist and library (used by the screenshot tool too).</summary>
    public void Pick(string target)
    {
        if (target == "aio") PickAio.IsChecked = true;
        else PickGpu.IsChecked = true;
    }

    private void OnPickScreen(object sender, RoutedEventArgs e)
    {
        Screen = _model.Screen((string)((RadioButton)sender).Tag);
        UpdateCaption();
        LibraryScroll?.ScrollToTop();
    }

    private void OnLibrarySize(object sender, SizeChangedEventArgs e) =>
        LibraryColumns = Math.Max(1, (int)(e.NewSize.Width / CardWidth));

    /// <summary>Clicking a row (not its controls) switches the screen to that entry now.</summary>
    private void OnRowClick(object sender, MouseButtonEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d != null && d != sender; d = VisualTreeHelper.GetParent(d))
            if (d is ButtonBase or TextBoxBase) return;
        ((EntryModel)((FrameworkElement)sender).DataContext).Jump();
    }

    /// <summary>Enter commits a typed duration.</summary>
    private void OnDurationKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ((TextBox)sender).GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        Keyboard.ClearFocus();
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppModel.HoldSeconds) or nameof(AppModel.IsRunning)) UpdateCaption();
    }

    private void UpdateCaption()
    {
        if (LibraryCaption == null) return;
        string hold = !_model.IsRunning ? "Start the engine to show a scene right away."
            : _model.HoldSeconds == 0 ? "▶ shows a scene until you resume the playlist."
            : $"▶ shows a scene for {EntryModel.Duration(_model.HoldSeconds)}, then the playlist resumes.";
        LibraryCaption.Text = $"{Screen.LibraryText}. {hold}";
    }
}
