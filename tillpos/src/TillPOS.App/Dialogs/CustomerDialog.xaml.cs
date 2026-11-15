using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TillPOS.Core.Customers;
using TillPOS.Presentation;

namespace TillPOS.App.Dialogs;

/// <summary>Customer (F1). Typing or scanning goes to the search box (a scanned member card finds its customer); the arrow keys
/// move through the list while the search box keeps the focus; Enter or a double-click puts the selected customer on the bill.
/// It fits the screen: on a small screen it takes the work area and the lists get shorter.</summary>
public partial class CustomerDialog : Window
{
    private readonly CustomerViewModel vm;

    public CustomerDialog(CustomerViewModel vm)
    {
        InitializeComponent();
        this.vm = vm;
        DataContext = vm;
        var area = SystemParameters.WorkArea;
        if (Width > area.Width * 0.98) Width = area.Width * 0.98;
        if (Height > area.Height * 0.98) Height = area.Height * 0.98;
        vm.Closed += () => DialogResult = true;
        Activated += (_, _) => SearchBox.Focus();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                vm.Choose();
            }
            else if (e.Key is Key.Down or Key.Up)
            {
                e.Handled = true;
                Move(e.Key == Key.Down ? 1 : -1);
            }
        };
    }

    public TillCustomer? Chosen => vm.Chosen;

    private void Move(int by)
    {
        if (vm.Results.Count == 0) return;
        var at = vm.Selected is { } row ? vm.Results.IndexOf(row) : -1;
        vm.Selected = vm.Results[Math.Clamp(at + by, 0, vm.Results.Count - 1)];
        CustomerList.ScrollIntoView(vm.Selected);
    }

    private void CustomerDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: TillCustomer row }) vm.Selected = row;
        vm.Choose();
    }
}
