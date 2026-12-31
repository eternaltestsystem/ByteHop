using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace ByteHop.Views;

public partial class ConnectByAddressDialog : UserControl
{
    public ConnectByAddressDialog()
    {
        InitializeComponent();
    }

    /// <summary>The cursor starts in the address field.</summary>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Dispatcher.UIThread.Post(() => AddressBox.Focus());
    }
}
