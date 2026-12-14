using System.Windows;
using System.Windows.Controls;

namespace Mesura.App.Pages;

/// <summary>
/// Graphics (<see cref="GraphicsViewModel"/>, 1.0 P1; settings since F7-01). A dock page since F7-01: the dock shows how many offered settings are ticked, Clear and Apply. Facts and the per-game
/// section only read.
/// </summary>
public partial class GraphicsPage : UserControl, IDockPage
{
    public GraphicsPage() => InitializeComponent();

    /// <summary>The page's summary and primary action, shown in the command dock while the page is open.</summary>
    public DataTemplate? DockTemplate => (DataTemplate?)Resources["DockActions"];

    /// <summary>One column in a narrow window, two in a medium one, three when the page has the room (as on the System page).</summary>
    private void OnColumnsResized(object sender, SizeChangedEventArgs e)
    {
        if (DataContext is GraphicsViewModel vm && e.WidthChanged)
        {
            var width = e.NewSize.Width;
            vm.SetColumns(width < 620 ? 1 : width < 1060 ? 2 : 3);
        }
    }
}
