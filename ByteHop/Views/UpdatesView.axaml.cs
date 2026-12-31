using Avalonia;
using Avalonia.Controls;

namespace ByteHop.Views;

public partial class UpdatesView : UserControl
{
    /// <summary>Below this width the page uses the narrower margin of the other pages.</summary>
    private const double NarrowWidth = 560;

    public UpdatesView()
    {
        InitializeComponent();
        SizeChanged += (_, e) => Root.Margin = e.NewSize.Width < NarrowWidth ? new Thickness(16) : new Thickness(24);
    }
}
