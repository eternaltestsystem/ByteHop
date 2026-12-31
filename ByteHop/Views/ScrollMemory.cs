using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using ByteHop.ViewModels;

namespace ByteHop.Views;

/// <summary>
/// Connects the list of a side with its <see cref="PaneViewModel"/>: reports how far it is scrolled
/// and scrolls to where the view model asks, so going back to a folder lands where one left it.
/// </summary>
public static class ScrollMemory
{
    /// <summary>Tries after a new list, since the list knows its full height only once rows are laid out.</summary>
    private const int MaxTries = 5;

    public static readonly AttachedProperty<bool> IsEnabledProperty =
        AvaloniaProperty.RegisterAttached<ScrollViewer, bool>("IsEnabled", typeof(ScrollMemory));

    private static readonly AttachedProperty<Link?> LinkProperty =
        AvaloniaProperty.RegisterAttached<ScrollViewer, Link?>("Link", typeof(ScrollMemory));

    static ScrollMemory()
    {
        IsEnabledProperty.Changed.AddClassHandler<ScrollViewer>((viewer, e) =>
        {
            viewer.GetValue(LinkProperty)?.Dispose();
            viewer.SetValue(LinkProperty, e.NewValue is true ? new Link(viewer) : null);
        });
    }

    public static bool GetIsEnabled(ScrollViewer viewer) => viewer.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(ScrollViewer viewer, bool value) => viewer.SetValue(IsEnabledProperty, value);

    private sealed class Link : IDisposable
    {
        private readonly ScrollViewer _viewer;
        private PaneViewModel? _pane;
        private double? _target;
        private bool _laidOut;
        private int _tries;

        public Link(ScrollViewer viewer)
        {
            _viewer = viewer;
            _viewer.DataContextChanged += OnDataContextChanged;
            _viewer.ScrollChanged += OnScrollChanged;
            _viewer.LayoutUpdated += OnLayoutUpdated;
            OnDataContextChanged(null, EventArgs.Empty);
        }

        public void Dispose()
        {
            _viewer.DataContextChanged -= OnDataContextChanged;
            _viewer.ScrollChanged -= OnScrollChanged;
            _viewer.LayoutUpdated -= OnLayoutUpdated;
            Attach(null);
        }

        private void OnDataContextChanged(object? sender, EventArgs e) => Attach(_viewer.DataContext as PaneViewModel);

        private void Attach(PaneViewModel? pane)
        {
            if (_pane is not null)
            {
                _pane.ScrollRequested -= OnScrollRequested;
            }

            _pane = pane;
            if (_pane is not null)
            {
                _pane.ScrollRequested += OnScrollRequested;
            }
        }

        private void OnScrollRequested(object? sender, double offset)
        {
            _target = offset;
            _tries = 0;
            _laidOut = false;
            // Background comes after the layout of the new rows; before that the list still has the old height.
            Dispatcher.UIThread.Post(() =>
            {
                _laidOut = true;
                Apply();
            }, DispatcherPriority.Background);
        }

        private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
        {
            // While a new list is put in place, the offsets in between are not the reader's.
            if (_target is null && _pane is not null)
            {
                _pane.ScrollOffset = _viewer.Offset.Y;
            }
        }

        private void OnLayoutUpdated(object? sender, EventArgs e)
        {
            if (_target is not null && _laidOut)
            {
                Apply();
            }
        }

        private void Apply()
        {
            if (_target is not { } target)
            {
                return;
            }

            var reachable = Math.Max(0, _viewer.Extent.Height - _viewer.Viewport.Height);
            var wanted = Math.Min(target, reachable);
            if (Math.Abs(_viewer.Offset.Y - wanted) > 0.5)
            {
                _viewer.Offset = new Vector(_viewer.Offset.X, wanted);
            }

            // Done once the list is tall enough for the place, or after a few layouts if it is not.
            if (reachable >= target || ++_tries >= MaxTries)
            {
                _target = null;
                if (_pane is not null)
                {
                    _pane.ScrollOffset = _viewer.Offset.Y;
                }
            }
        }
    }
}
