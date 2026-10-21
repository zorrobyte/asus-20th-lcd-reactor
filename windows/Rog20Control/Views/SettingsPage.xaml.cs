using System.Windows.Controls;

namespace Rog20Control;

public partial class SettingsPage : UserControl
{
    public SettingsPage()
    {
        InitializeComponent();
        DataContext = App.Model;
    }
}
