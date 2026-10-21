using System.Windows.Controls;

namespace Rog20Control;

public partial class EnginePage : UserControl
{
    public EnginePage()
    {
        InitializeComponent();
        var model = App.Model!;
        DataContext = model;
        // Follow the tail of the log.
        model.LogAppended += () =>
        {
            if (LogList.Items.Count > 0) LogList.ScrollIntoView(LogList.Items[^1]);
        };
        Loaded += (_, _) =>
        {
            if (LogList.Items.Count > 0) LogList.ScrollIntoView(LogList.Items[^1]);
        };
    }
}
