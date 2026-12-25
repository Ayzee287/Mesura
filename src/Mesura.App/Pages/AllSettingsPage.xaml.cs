using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Mesura.App.Pages;

/// <summary>All settings (<see cref="AllSettingsViewModel"/>).</summary>
public partial class AllSettingsPage : UserControl, IDockPage
{
    /// <summary>The page's summary and primary action, shown in the command dock while the page is open.</summary>
    public DataTemplate? DockTemplate => (DataTemplate?)Resources["DockActions"];

    public AllSettingsPage() => InitializeComponent();

    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    /// <summary>Space on a selected entry ticks or unticks it, so the list works without a mouse. The list itself answers Space by selecting the row
    /// and says the key is handled, so this has to come first (PreviewKeyDown); on a button or the tick box inside the row Space stays theirs.</summary>
    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && e.OriginalSource is ListBoxItem { DataContext: SettingRow { CanSelect: true } row })
        {
            row.Selected = !row.Selected;
            e.Handled = true;
        }
    }

    /// <summary>Closing the drawer clears the selection (a ticked setting stays ticked).</summary>
    private void OnCloseDetails(object sender, RoutedEventArgs e)
    {
        if (DataContext is AllSettingsViewModel vm)
        {
            vm.SelectedRow = null;
        }
    }

    private void OnCollectionChosen(object sender, RoutedEventArgs e) => CollectionsButton.IsChecked = false;

    private void OnCollectionsClosed(object? sender, EventArgs e) => CollectionsButton.IsChecked = false;
}
