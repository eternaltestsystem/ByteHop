using Avalonia.Controls;

namespace ByteHop.Views;

public partial class SettingsView : UserControl
{
    /// <summary>Below this width both cards stack instead of standing side by side.</summary>
    private const double TwoColumnWidth = 760;

    public SettingsView()
    {
        InitializeComponent();
        SizeChanged += (_, e) => Arrange(e.NewSize.Width >= TwoColumnWidth);
    }

    private void Arrange(bool twoColumns)
    {
        Columns.ColumnDefinitions[1].Width = new GridLength(twoColumns ? 16 : 0);
        Columns.ColumnDefinitions[2].Width = twoColumns ? new GridLength(340) : new GridLength(0);
        Grid.SetColumn(DeviceCard, twoColumns ? 2 : 0);
        Grid.SetRow(DeviceCard, twoColumns ? 0 : 1);
        DeviceCard.Margin = twoColumns ? default : new Avalonia.Thickness(0, 16, 0, 0);
    }
}
