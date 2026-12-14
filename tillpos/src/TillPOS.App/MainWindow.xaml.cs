using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TillPOS.Presentation;

namespace TillPOS.App;

/// <summary>Hosts the screens. Watches all keyboard input for scanner bursts so a scan always reaches the sale (or returns)
/// screen, whatever has focus, and undoes what the scan typed into a focused text box.</summary>
public partial class MainWindow : Window
{
    private readonly ScanBuffer scanBuffer = new(() => DateTimeOffset.Now);
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(15) };

    private static readonly TimeSpan BurstGap = TimeSpan.FromMilliseconds(50);
    private DateTimeOffset lastInput = DateTimeOffset.MinValue;
    private (TextBox Box, string Text, int Caret)? beforeBurst;

    public MainWindow()
    {
        InitializeComponent();
        PreviewTextInput += OnPreviewTextInput;
        PreviewKeyDown += OnPreviewKeyDown;
        clock.Tick += (_, _) => UpdateClock();
        clock.Start();
        Loaded += (_, _) => UpdateClock();
        FitHost.SizeChanged += (_, _) => Fit();
    }

    /// <summary>The smallest area (device-independent pixels, header included) every screen is laid out for without scrolling.</summary>
    public const double FitWidth = 1280, FitHeight = 720;

    /// <summary>Below <see cref="FitWidth"/> x <see cref="FitHeight"/> everything is scaled down evenly to fit; above it, nothing is
    /// scaled and the layouts stretch.</summary>
    private void Fit()
    {
        var scale = Math.Min(1.0, Math.Min(FitHost.ActualWidth / FitWidth, FitHost.ActualHeight / FitHeight));
        if (double.IsNaN(scale) || scale <= 0) return;
        FitRoot.LayoutTransform = scale >= 1.0 ? Transform.Identity : new ScaleTransform(scale, scale);
    }

    private void UpdateClock()
    {
        if (DataContext is ShellViewModel shell) shell.Clock = DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>Remembers the focused box's text as it was before each burst of fast input starts (Preview runs before
    /// the box inserts the character), so a burst that turns out to be a scan can be undone wherever the caret was.</summary>
    private void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        var now = DateTimeOffset.Now;
        if (now - lastInput > BurstGap)
            beforeBurst = Keyboard.FocusedElement is TextBox box ? (box, box.Text, box.CaretIndex) : null;
        lastInput = now;
        foreach (var c in e.Text) scanBuffer.OnChar(c);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        var code = scanBuffer.OnChar('\r');
        if (code is null) return;

        // A scan never acts as typing: put the focused box back as it was before the burst and swallow its Enter.
        // Only the sale, returns and deliveries screens use it; elsewhere (payment, close shift) it is ignored, so a scan can never
        // change a cash amount or count, or press "Complete". On returns it is a receipt number while finding the receipt,
        // and an item while choosing or building the return list; it never confirms the refund.
        if (beforeBurst is { } saved && ReferenceEquals(Keyboard.FocusedElement, saved.Box))
        {
            saved.Box.Text = saved.Text;
            saved.Box.CaretIndex = Math.Min(saved.Caret, saved.Text.Length);
        }
        beforeBurst = null;
        e.Handled = true;
        RouteScan(code);
    }

    /// <summary>Hands a completed scan to the current screen (sale, returns or deliveries; the login screen throws the PIN digits
    /// away). Also used by the Reports window, so a scan made while it has focus reaches the screen as if it had focus.</summary>
    public void RouteScan(string code)
    {
        if (DataContext is ShellViewModel { Current: SaleViewModel sale }) sale.Scan(code);
        else if (DataContext is ShellViewModel { Current: ReturnViewModel returns }) returns.Scan(code);
        // Deliveries: a delivery slip opens that delivery; an item's barcode is added to the open delivery.
        else if (DataContext is ShellViewModel { Current: DeliveriesViewModel deliveries }) deliveries.Scan(code);
        // The login screen took the scan's digits as PIN digits; throw them away.
        else if (DataContext is ShellViewModel { Current: LoginViewModel login }) login.ClearCommand.Execute(null);
    }
}
