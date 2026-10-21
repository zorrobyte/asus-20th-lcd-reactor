using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace Rog20Control;

/// <summary>Every registered scene as a card with live thumbnails; the selected one opens a detail panel.</summary>
public partial class GalleryPage : UserControl
{
    public static readonly DependencyProperty SelectedProperty =
        DependencyProperty.Register(nameof(Selected), typeof(SceneInfo), typeof(GalleryPage), new PropertyMetadata(null));

    private readonly AppModel _model = App.Model!;
    private string _filter = "all";

    public SceneInfo? Selected { get => (SceneInfo?)GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }

    public GalleryPage()
    {
        InitializeComponent();
        DataContext = _model;
        Cards.ItemsSource = _model.Scenes;
        Subtitle.Text = $"{_model.Scenes.Length} scenes. Pick one to preview it, show it on a screen right now, or add it to a playlist.";
        _model.PropertyChanged += OnModelChanged;
        UpdateNote();
    }

    /// <summary>Opens the detail panel for a scene (used by the screenshot tool too).</summary>
    public void Select(string id) => Selected = _model.Scenes.FirstOrDefault(s => s.Id == id);

    private void OnCardClick(object sender, RoutedEventArgs e) =>
        Selected = Selected == ((Button)sender).Tag ? null : (SceneInfo)((Button)sender).Tag;

    private void OnCloseDetail(object sender, RoutedEventArgs e) => Selected = null;

    private void OnFilter(object sender, RoutedEventArgs e)
    {
        _filter = (string)((RadioButton)sender).Tag;
        if (Cards == null) return;
        Cards.ItemsSource = _model.Scenes.Where(s => _filter == "all" || (_filter == "gpu" ? s.Gpu : s.Aio)).ToArray();
    }

    private void OnShow(object sender, RoutedEventArgs e)
    {
        if (Selected != null) _model.ShowNow((string)((Button)sender).Tag, Selected.Id);
    }

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        if (Selected == null) return;
        var button = (Button)sender;
        var screen = _model.Screen((string)button.Tag);
        screen.AddScene(Selected.Id);
        button.Content = "Added ✓";
        _ = Task.Delay(1500).ContinueWith(_ => Dispatcher.Invoke(() => button.Content = "Add to playlist"));
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppModel.HoldSeconds) or nameof(AppModel.IsRunning)) UpdateNote();
    }

    private void UpdateNote()
    {
        Note.Text = !_model.IsRunning ? "Start the engine to show scenes on the screens."
            : _model.HoldSeconds == 0 ? "\"Show now\" holds the scene until you resume the playlist on the Live page."
            : $"\"Show now\" holds the scene for {EntryModel.Duration(_model.HoldSeconds)}, then the playlist resumes.";
    }
}
