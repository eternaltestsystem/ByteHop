using Avalonia;
using Avalonia.Controls;

namespace ByteHop.Views;

public partial class SharesView : UserControl
{
    /// <summary>Below this width the button moves under the heading.</summary>
    private const double WideWidth = 600;

    public SharesView()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            var wide = e.NewSize.Width >= WideWidth;
            Grid.SetColumn(AddButton, wide ? 1 : 0);
            Grid.SetRow(AddButton, wide ? 0 : 1);
            AddButton.Margin = wide ? new Thickness(16, 0, 0, 0) : new Thickness(0, 12, 0, 0);
            AddButton.HorizontalAlignment = wide ? Avalonia.Layout.HorizontalAlignment.Right : Avalonia.Layout.HorizontalAlignment.Stretch;
        };
    }
}
