using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TillPOS.Presentation;

namespace TillPOS.App.Dialogs;

/// <summary>Today's bills (Ctrl+B). Typing or scanning goes to the search box; the arrow keys move through the list while the
/// search box keeps the focus; Enter or a double-click shows the selected bill.</summary>
public partial class TodaysBillsDialog : Window
{
    private readonly TodaysBillsViewModel vm;

    public TodaysBillsDialog(TodaysBillsViewModel vm)
    {
        InitializeComponent();
        this.vm = vm;
        DataContext = vm;
        MaxHeight = SystemParameters.WorkArea.Height * 0.95;
        Activated += (_, _) => SearchBox.Focus();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                vm.ViewSelectedCommand.Execute(null);
            }
            else if (e.Key is Key.Down or Key.Up)
            {
                e.Handled = true;
                Move(e.Key == Key.Down ? 1 : -1);
            }
        };
    }

    private void Move(int by)
    {
        var at = vm.Selected is { } row ? vm.Bills.IndexOf(row) : -1;
        var next = Math.Clamp(at + by, 0, vm.Bills.Count - 1);
        if (vm.Bills.Count == 0) return;
        vm.Selected = vm.Bills[next];
        BillList.ScrollIntoView(vm.Selected);
    }

    private void BillDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: TodaysBillRow row }) vm.Selected = row;
        vm.ViewSelectedCommand.Execute(null);
    }
}
