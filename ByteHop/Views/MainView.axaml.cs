using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ByteHop.ViewModels;

namespace ByteHop.Views;

public partial class MainView : UserControl
{
    /// <summary>Below this width the phone layout with tabs at the bottom is used.</summary>
    public const double CompactWidth = 720;

    private MainViewModel? _viewModel;
    private ContentControl _dialogHost;
    private TopLevel? _topLevel;
    private IInputPane? _inputPane;
    private bool _refreshPending;

    public MainView()
    {
        InitializeComponent();
        _dialogHost = NewDialogHost();
        DialogLayer.Child = Scrollable(_dialogHost);
        SizeChanged += (_, e) =>
        {
            if (DataContext is MainViewModel vm)
            {
                vm.IsCompact = e.NewSize.Width < CompactWidth;
            }
        };
        DataContextChanged += (_, _) => Attach(DataContext as MainViewModel);
        // Moving from one text field to the next while the keyboard is open.
        AddHandler(GotFocusEvent, (_, _) =>
        {
            if (_inputPane?.State == InputPaneState.Open)
            {
                ScheduleShowFocused();
            }
        });
    }

    private void Attach(MainViewModel? viewModel)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelChanged;
            _viewModel.DialogHostReset -= OnDialogHostReset;
        }

        _viewModel = viewModel;
        if (viewModel is not null)
        {
            viewModel.PropertyChanged += OnViewModelChanged;
            viewModel.DialogHostReset += OnDialogHostReset;
        }

        _dialogHost.Content = viewModel?.Dialog;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.Dialog))
        {
            _dialogHost.Content = _viewModel?.Dialog;
        }
    }

    /// <summary>
    /// A new control for the dialogs: on Android the old one stayed invisible for good after a dialog
    /// was opened while the app was in the background (see <see cref="MainViewModel.DialogHostReset"/>).
    /// </summary>
    private void OnDialogHostReset(object? sender, System.EventArgs e)
    {
        _dialogHost.Content = null;
        _dialogHost = NewDialogHost();
        DialogLayer.Child = Scrollable(_dialogHost);
        _dialogHost.Content = _viewModel?.Dialog;
    }

    /// <summary>
    /// Lays out the whole view again and takes the system bars anew. On Android the system can build a
    /// new window for the running app, for example after it was in the background for a while. The view
    /// for it is made before the window can draw, with the wrong size and without the status bar's
    /// height: the tabs were gone, texts were cut off and the title ran under the status bar.
    /// </summary>
    public void RefreshLayout()
    {
        _refreshPending = false;
        if (TopLevel.GetTopLevel(this) is null)
        {
            return;
        }

        // Switched off and on, the top level reads the space of the system bars again.
        TopLevel.SetAutoSafeAreaPadding(this, false);
        TopLevel.SetAutoSafeAreaPadding(this, true);
        foreach (var control in this.GetVisualDescendants().OfType<Layoutable>())
        {
            control.InvalidateMeasure();
        }

        InvalidateMeasure();
    }

    /// <summary>Asks for <see cref="RefreshLayout"/> once the pending layout work is done.</summary>
    public void ScheduleRefreshLayout()
    {
        if (_refreshPending)
        {
            return;
        }

        _refreshPending = true;
        Dispatcher.UIThread.Post(RefreshLayout, DispatcherPriority.Background);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // Only phones and tablets have system bars; a computer window keeps its normal layout on resizing.
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel?.InsetsManager is not null)
        {
            _topLevel.ScalingChanged += OnTopLevelChanged;
            _topLevel.PropertyChanged += OnTopLevelPropertyChanged;
            ScheduleRefreshLayout();
        }

        _inputPane = _topLevel?.InputPane;
        if (_inputPane is not null)
        {
            _inputPane.StateChanged += OnInputPaneChanged;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_topLevel is not null)
        {
            _topLevel.ScalingChanged -= OnTopLevelChanged;
            _topLevel.PropertyChanged -= OnTopLevelPropertyChanged;
            _topLevel = null;
        }

        if (_inputPane is not null)
        {
            _inputPane.StateChanged -= OnInputPaneChanged;
            _inputPane = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    private void OnTopLevelChanged(object? sender, System.EventArgs e) => ScheduleRefreshLayout();

    private void OnTopLevelPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TopLevel.ClientSizeProperty)
        {
            ScheduleRefreshLayout();
        }
    }

    /// <summary>
    /// The on-screen keyboard came or went. Android draws the app edge to edge and no longer shrinks it
    /// for the keyboard, so the keyboard covered the text field being typed into: the view now ends
    /// above the keyboard, and the focused field is scrolled into sight, in dialogs as well.
    /// </summary>
    private void OnInputPaneChanged(object? sender, InputPaneStateEventArgs e)
    {
        var open = e.NewState == InputPaneState.Open;
        SetKeyboardHeight(open ? e.EndRect.Height : 0);
        if (!open)
        {
            return;
        }

        ScheduleShowFocused();
        // The keyboard can still change its height (a row of suggestions); read the final value again.
        DispatcherTimer.RunOnce(() =>
        {
            if (_inputPane?.State == InputPaneState.Open)
            {
                SetKeyboardHeight(_inputPane.OccludedRect.Height);
                ScheduleShowFocused();
            }
        }, e.AnimationDuration + System.TimeSpan.FromMilliseconds(150));
    }

    private void SetKeyboardHeight(double height)
    {
        var margin = new Thickness(0, 0, 0, System.Math.Max(0, height));
        if (LayoutRoot.Margin != margin)
        {
            LayoutRoot.Margin = margin;
        }

        // While typing, the tabs would only take space above the keyboard.
        PhoneTabs.Opacity = height > 0 ? 0 : 1;
        PhoneTabs.IsHitTestVisible = height <= 0;
        PhoneTabs.Height = height > 0 ? 0 : double.NaN;
    }

    /// <summary>Scrolls the focused control into sight once the smaller layout is done, with a little room around it.</summary>
    private void ScheduleShowFocused() => Dispatcher.UIThread.Post(() =>
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Control focused)
        {
            focused.BringIntoView(new Rect(focused.Bounds.Size).Inflate(new Thickness(0, 24)));
        }
    }, DispatcherPriority.Background);

    /// <summary>
    /// A dialog taller than the space left, on a small phone or above the keyboard, can be scrolled
    /// instead of being cut off; a short one stays in the middle.
    /// </summary>
    private static ScrollViewer Scrollable(Control dialogHost) => new()
    {
        Content = dialogHost,
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
    };

    private static ContentControl NewDialogHost() => new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(16),
    };
}
