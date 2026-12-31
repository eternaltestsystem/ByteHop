using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;

namespace ByteHop.ViewModels;

/// <summary>A yes-or-no question before something that cannot be undone, such as emptying the trash.</summary>
public sealed partial class ConfirmViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly Func<Task> _onConfirm;

    public ConfirmViewModel(string title, string text, string confirmLabel, Func<Task> onConfirm, MainViewModel main,
        bool isDanger = true)
    {
        Title = title;
        Text = text;
        ConfirmLabel = confirmLabel;
        IsDanger = isDanger;
        _onConfirm = onConfirm;
        _main = main;
    }

    public string Title { get; }

    public string Text { get; }

    public string ConfirmLabel { get; }

    /// <summary>Red button for deleting; blue for harmless choices.</summary>
    public bool IsDanger { get; }

    public bool IsNotDanger => !IsDanger;

    [RelayCommand]
    private async Task Confirm()
    {
        _main.CloseDialog(this);
        await _onConfirm();
    }

    [RelayCommand]
    private void Cancel() => _main.CloseDialog(this);
}
