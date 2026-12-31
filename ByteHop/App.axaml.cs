using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using ByteHop.Core.Devices;
using ByteHop.Localization;
using ByteHop.Services;
using ByteHop.ViewModels;
using ByteHop.Views;

namespace ByteHop;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
#if DEBUG
        this.AttachDeveloperTools();
#endif
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var factory = AppHost.DeviceFactory
                      ?? throw new InvalidOperationException("The platform project did not set AppHost.DeviceFactory.");

        MainView? currentView = null;
        var device = factory(new AvaloniaFolderPicker(() => TopLevel.GetTopLevel(currentView)));
        // Every device makes previews for the other side; only computers show them.
        device.ThumbnailMaker = new AvaloniaThumbnailMaker();
        Loc.SetLanguage(device.Settings.Language);
        var viewModel = new MainViewModel(device);

        MainView CreateView() => currentView = new MainView { DataContext = viewModel };

        // Views take their texts when they are built, so a new language builds them again.
        Loc.LanguageChanged += (_, _) =>
        {
            if (TopLevel.GetTopLevel(currentView) is ContentControl top)
            {
                top.Content = CreateView();
            }
        };

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow { Content = CreateView() };
            desktop.MainWindow = window;
            if (device is DesktopDevice computer)
            {
                computer.Notifier = (title, text) => Dispatcher.UIThread.Post(() => DesktopNotifier.Show(window, title, text));
            }

            // Say goodbye in the network so others remove this device at once.
            desktop.ShutdownRequested += (_, _) => device.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
        }
        else if (ApplicationLifetime is IActivityApplicationLifetime activity)
        {
            // Android may create the activity again; each one gets a fresh view on the same view model.
            activity.MainViewFactory = CreateView;
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
        {
            singleView.MainView = CreateView();
        }

        _ = viewModel.StartAsync();
        base.OnFrameworkInitializationCompleted();
    }
}
