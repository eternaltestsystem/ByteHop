using Avalonia;
using Avalonia.Controls;
using ByteHop.ViewModels;

namespace ByteHop.Views;

public partial class FilesView : UserControl
{
    /// <summary>Below this width the two sides become two tabs.</summary>
    private const double WideWidth = 720;

    public FilesView()
    {
        InitializeComponent();
        SizeChanged += (_, e) => Arrange(e.NewSize.Width < WideWidth);
    }

    private void Arrange(bool compact)
    {
        if (DataContext is FilesViewModel viewModel)
        {
            viewModel.IsCompact = compact;
        }

        Root.Margin = compact ? new Thickness(12) : new Thickness(20);
        Grid.SetColumn(RemotePane, compact ? 0 : 2);
        Grid.SetColumnSpan(RemotePane, compact ? 3 : 1);
        Grid.SetColumnSpan(LocalPane, compact ? 3 : 1);
    }
}
