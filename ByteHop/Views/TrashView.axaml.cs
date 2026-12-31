using Avalonia;
using Avalonia.Controls;

namespace ByteHop.Views;

public partial class TrashView : UserControl
{
    /// <summary>Below this width each item takes three lines instead of one table row.</summary>
    private const double WideWidth = 760;

    /// <summary>Below this width the button moves under the heading.</summary>
    private const double HeaderWidth = 560;

    public TrashView()
    {
        InitializeComponent();
        SizeChanged += (_, e) => Arrange(e.NewSize.Width);
    }

    private void Arrange(double width)
    {
        Classes.Set("compact", width < WideWidth);
        Root.Margin = width < HeaderWidth ? new Thickness(16) : new Thickness(24);

        var headerWide = width >= HeaderWidth;
        Grid.SetColumn(ClearButton, headerWide ? 1 : 0);
        Grid.SetRow(ClearButton, headerWide ? 0 : 1);
        ClearButton.Margin = headerWide ? new Thickness(16, 0, 0, 0) : new Thickness(0, 10, 0, 0);
        ClearButton.HorizontalAlignment = headerWide
            ? Avalonia.Layout.HorizontalAlignment.Right
            : Avalonia.Layout.HorizontalAlignment.Left;
    }
}
