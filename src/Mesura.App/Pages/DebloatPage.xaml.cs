using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Mesura.App.Pages;

/// <summary>Debloat (<see cref="DebloatViewModel"/>).</summary>
public partial class DebloatPage : UserControl, IDockPage
{
    /// <summary>The page's summary and primary action, shown in the command dock while the page is open.</summary>
    public DataTemplate? DockTemplate => (DataTemplate?)Resources["DockActions"];

    public DebloatPage() => InitializeComponent();

    /// <summary>Space on a selected card ticks or unticks it, so the list works without a mouse. The list itself answers Space by selecting the row
    /// and says the key is handled, so this has to come first (PreviewKeyDown); on a button or the tick box inside the row Space stays theirs.</summary>
    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && e.OriginalSource is ListBoxItem { DataContext: SettingRow { CanSelect: true } row })
        {
            row.Selected = !row.Selected;
            e.Handled = true;
        }
    }
}
