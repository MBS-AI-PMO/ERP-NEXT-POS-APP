using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using TillPOS.Core.Reports;
using TillPOS.Presentation;

namespace TillPOS.App.Dialogs;

/// <summary>The Reports window (supervisor only, read-only). Non-modal and not owned by the main window (its own taskbar entry;
/// it can go behind the sale screen), so the cashier keeps selling and sees the bill while it is open. A barcode scanned while it
/// has focus is handed to the main window's current screen (sale, returns or deliveries) and what the scan typed into a filter
/// box here is undone, so a scan is never lost or typed into a report filter. It remembers neither its position nor its size.</summary>
public partial class ReportsWindow : Window
{
    private static readonly TimeSpan BurstGap = TimeSpan.FromMilliseconds(50);

    /// <summary>The smallest area the content is laid out for; below it everything is scaled down evenly (as MainWindow does).</summary>
    private const double FitWidth = 1180, FitHeight = 600;

    // A separate window: the main window's scanner watch does not see this input, so this one watches its own.
    private readonly ScanBuffer scanBuffer = new(() => DateTimeOffset.Now);
    private readonly ReportsViewModel vm;
    private readonly MainWindow? main;
    private DateTimeOffset lastInput = DateTimeOffset.MinValue;
    private (TextBox Box, string Text, int Caret)? beforeBurst;
    private bool syncing;

    /// <param name="main">The main window scans are handed to (it is not this window's owner).</param>
    public ReportsWindow(ReportsViewModel vm, MainWindow? main)
    {
        InitializeComponent();
        this.vm = vm;
        this.main = main;
        DataContext = vm;
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);
        PaymentBox.ItemsSource = Enum.GetValues<PaymentFilter>();
        GroupingBox.ItemsSource = Enum.GetValues<ReportGrouping>();
        PreviewTextInput += OnPreviewTextInput;
        PreviewKeyDown += OnPreviewKeyDown;
        KeyDown += (_, e) =>
        {
            // Bubbling, so an open calendar or drop-down takes its own Esc first.
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        };
        FitHost.SizeChanged += (_, _) => Fit();
        vm.PropertyChanged += OnViewModelChanged;
        Closed += (_, _) => vm.PropertyChanged -= OnViewModelChanged;
        FillAll();
    }

    private void Fit()
    {
        var scale = Math.Min(1.0, Math.Min(FitHost.ActualWidth / FitWidth, FitHost.ActualHeight / FitHeight));
        if (double.IsNaN(scale) || scale <= 0) return;
        FitRoot.LayoutTransform = scale >= 1.0 ? Transform.Identity : new ScaleTransform(scale, scale);
    }

    // ---- Scanner -------------------------------------------------------------------------------------------------------

    /// <summary>Remembers the focused box as it was before each burst of fast input (see MainWindow), so a scan typed into a filter
    /// box can be taken back out of it.</summary>
    private void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        var now = DateTimeOffset.Now;
        if (now - lastInput > BurstGap)
            beforeBurst = Keyboard.FocusedElement is TextBox box ? (box, box.Text, box.CaretIndex) : null;
        lastInput = now;
        foreach (var c in e.Text) scanBuffer.OnChar(c);
    }

    /// <summary>A scan's Enter: put the focused box back as it was before the burst, swallow the Enter, and hand the code to the
    /// main window's current screen exactly as if that screen had focus.</summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        var code = scanBuffer.OnChar('\r');
        if (code is null) return;
        if (beforeBurst is { } saved && ReferenceEquals(Keyboard.FocusedElement, saved.Box))
        {
            saved.Box.Text = saved.Text;
            saved.Box.CaretIndex = Math.Min(saved.Caret, saved.Text.Length);
        }
        beforeBurst = null;
        e.Handled = true;
        main?.RouteScan(code);
    }

    // ---- Lists that need an "All" choice, and the Sales by type total row -----------------------------------------------

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ReportsViewModel.Cashiers):
            case nameof(ReportsViewModel.Cashier) when Chosen(CashierBox) != vm.Cashier:
                Fill(CashierBox, vm.Cashiers, vm.Cashier, "All cashiers");
                break;
            case nameof(ReportsViewModel.Counters):
            case nameof(ReportsViewModel.Counter) when Chosen(CounterBox) != vm.Counter:
                Fill(CounterBox, vm.Counters, vm.Counter, "All counters");
                break;
            case nameof(ReportsViewModel.DepartmentNames):
            case nameof(ReportsViewModel.Department) when Chosen(DepartmentBox) != vm.Department:
                Fill(DepartmentBox, vm.DepartmentNames, vm.Department, "All departments");
                break;
            case nameof(ReportsViewModel.TypeRows):
            case nameof(ReportsViewModel.TypeTotals):
                FillTypes();
                break;
            case nameof(ReportsViewModel.SelectedReport):
                FillPaymentState();
                break;
        }
    }

    private void FillAll()
    {
        Fill(CashierBox, vm.Cashiers, vm.Cashier, "All cashiers");
        Fill(CounterBox, vm.Counters, vm.Counter, "All counters");
        Fill(DepartmentBox, vm.DepartmentNames, vm.Department, "All departments");
        FillTypes();
        FillPaymentState();
    }

    /// <summary>The first item is "All" (null); the chosen name stays listed even when the new period has no bills for it, so the
    /// box always shows the filter in force.</summary>
    private void Fill(ComboBox box, IReadOnlyList<string> names, string? chosen, string all)
    {
        syncing = true;
        try
        {
            var items = new List<string> { all };
            items.AddRange(names);
            if (chosen is not null && !names.Contains(chosen)) items.Add(chosen);
            box.ItemsSource = items;
            box.SelectedIndex = chosen is null ? 0 : items.IndexOf(chosen, 1);
        }
        finally
        {
            syncing = false;
        }
    }

    private static string? Chosen(ComboBox box) => box.SelectedIndex <= 0 ? null : box.SelectedItem as string;

    private void CashierChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!syncing && CashierBox.SelectedIndex >= 0) vm.Cashier = Chosen(CashierBox);
    }

    private void CounterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!syncing && CounterBox.SelectedIndex >= 0) vm.Counter = Chosen(CounterBox);
    }

    private void DepartmentChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!syncing && DepartmentBox.SelectedIndex >= 0) vm.Department = Chosen(DepartmentBox);
    }

    /// <summary>The periods, then the total for the whole range as the last (bold) row.</summary>
    private void FillTypes() =>
        TypeGrid.ItemsSource = vm.TypeTotals is { } total ? [.. vm.TypeRows, total] : vm.TypeRows;

    /// <summary>The payment filter does not apply to Shifts and Activity: greyed out there.</summary>
    private void FillPaymentState() =>
        PaymentBox.IsEnabled = vm.SelectedReport is not (ReportsViewModel.ShiftsReport or ReportsViewModel.ActivityReport);

    private void CloseClick(object sender, RoutedEventArgs e) => Close();
}

/// <summary>DateOnly (view model) to the DateTime? of a DatePicker; a cleared date leaves the filter as it was.</summary>
public sealed class DateOnlyConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is DateOnly d ? d.ToDateTime(TimeOnly.MinValue) : null;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is DateTime t ? DateOnly.FromDateTime(t) : Binding.DoNothing;
}

/// <summary>A time in shop time (UTC+4) as yyyy-MM-dd HH:mm; null shows the parameter (e.g. "open").</summary>
public sealed class ShopTimeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is DateTimeOffset at
            ? at.ToOffset(TimeSpan.FromHours(4)).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : parameter as string ?? "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>True when a day of the ERPNext match has anything that does not agree, so the row is highlighted.</summary>
public sealed class MatchProblemConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is MatchRow r && (r.Difference != 0m || r.TillBills != r.ErpBills || r.NotInErp > 0 || r.NotConsolidated > 0
            || r.LostChange > 0 || r.ErpOnly > 0 || r.CancelledInErp > 0);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Visible when the value is not null (or an empty string).</summary>
public sealed class NotNullToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is null || value is string { Length: 0 } ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
