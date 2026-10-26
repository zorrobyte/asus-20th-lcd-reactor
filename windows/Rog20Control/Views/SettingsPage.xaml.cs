using System.Windows.Controls;
using System.Windows.Input;

namespace Rog20Control;

public partial class SettingsPage : UserControl
{
    public SettingsPage()
    {
        InitializeComponent();
        DataContext = App.Model;
    }

    /// <summary>Enter commits a text field.</summary>
    private void OnEnterCommits(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ((TextBox)sender).GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        Keyboard.ClearFocus();
    }
}
