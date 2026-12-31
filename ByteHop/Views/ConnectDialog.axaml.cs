using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using ByteHop.ViewModels;

namespace ByteHop.Views;

public partial class ConnectDialog : UserControl
{
    private ConnectViewModel? _viewModel;

    public ConnectDialog()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(System.EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelChanged;
        }

        _viewModel = DataContext as ConnectViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelChanged;
        }
    }

    /// <summary>Puts the cursor into the code field once the other device shows its code.</summary>
    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConnectViewModel.IsWaitingForCode) && _viewModel?.IsWaitingForCode == true)
        {
            Dispatcher.UIThread.Post(() => CodeBox.Focus());
        }
    }
}
