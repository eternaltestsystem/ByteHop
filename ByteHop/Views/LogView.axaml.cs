using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace ByteHop.Views;

public partial class LogView : UserControl
{
    /// <summary>Below this width the session list becomes a drop-down and each entry takes two lines.</summary>
    private const double WideWidth = 900;

    /// <summary>Below this width the page buttons move under the page sizes.</summary>
    private const double PagerWidth = 560;

    private bool _wide = true;
    private bool _filtersOpen;

    public LogView()
    {
        InitializeComponent();
        SizeChanged += (_, e) => Arrange(e.NewSize.Width);
    }

    private void Arrange(double width)
    {
        var wide = width >= WideWidth;
        _wide = wide;
        Classes.Set("compact", !wide);
        SessionColumn.IsVisible = wide;
        SessionPicker.IsVisible = !wide;
        // On phones the bar above already says "Protokoll"; the delete button goes to the filters.
        Header.IsVisible = wide;
        FilterToggle.IsVisible = !wide;
        CompactDeleteButton.IsVisible = !wide;
        ShowFilters();
        Columns.ColumnDefinitions[0].Width = wide ? new GridLength(290) : new GridLength(0);
        Columns.Margin = wide ? new Thickness(24) : new Thickness(16);
        Search.Width = wide ? 230 : double.NaN;
        Search.MinWidth = wide ? 0 : width - 32;

        // Page sizes on one line, page buttons below on phones.
        var pagerWide = width >= PagerWidth;
        Grid.SetColumn(PageButtons, pagerWide ? 2 : 0);
        Grid.SetRow(PageButtons, pagerWide ? 0 : 1);
        PageButtons.Margin = pagerWide ? default : new Thickness(0, 10, 0, 0);
    }

    private void OnFilterToggleClick(object? sender, RoutedEventArgs e)
    {
        _filtersOpen = !_filtersOpen;
        ShowFilters();
    }

    /// <summary>Always on a wide screen; on phones only while unfolded.</summary>
    private void ShowFilters()
    {
        FilterArea.IsVisible = _wide || _filtersOpen;
        FilterChevron.RenderTransform = _filtersOpen ? new RotateTransform(180) : null;
    }
}
