namespace TillPOS.App.Views;

public partial class LoginView : System.Windows.Controls.UserControl
{
    public LoginView()
    {
        InitializeComponent();
        Loaded += (_, _) => Focus();
        PreviewTextInput += (_, e) =>
        {
            if (DataContext is not TillPOS.Presentation.LoginViewModel vm) return;
            foreach (var c in e.Text)
                if (c is >= '0' and <= '9') vm.DigitCommand.Execute(c.ToString());
            e.Handled = true;
        };
    }

    /// <summary>Opens the link in the PC's browser; a PC without one simply stays on the login screen.</summary>
    private void OpenLink(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        e.Handled = true;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (System.Exception)
        {
            // Only a courtesy link: nothing on the till depends on it.
        }
    }
}
