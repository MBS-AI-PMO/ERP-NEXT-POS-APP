using System.Windows.Controls;
using System.Windows.Input;

namespace TillPOS.App.Views;

/// <summary>The Deliveries screen (see DeliveriesViewModel). Every button is non-focusable and the scan box holds the
/// keyboard (it takes focus back after a click in the list), so a scanner read is never lost; Esc goes back to the sale.</summary>
public partial class DeliveriesView : UserControl
{
    public DeliveriesView()
    {
        InitializeComponent();
        Loaded += (_, _) => Keyboarding.FocusWhenReady(this, () => ScanBox);
        // Clicking a row takes keyboard focus; give it back so the next scanner read lands in the scan box.
        DeliveryList.PreviewMouseUp += (_, _) => Keyboarding.FocusWhenReady(this, () => ScanBox);
        DeliveryList.SelectionChanged += (_, _) => Keyboarding.FocusWhenReady(this, () => ScanBox);
        // A scanner types the slip's number (or an item's barcode) into the focused box and presses Enter: the box is bound to
        // DeliveriesViewModel.ScanText and Enter runs ScanEnteredCommand, exactly as on the sale screen.
    }
}
