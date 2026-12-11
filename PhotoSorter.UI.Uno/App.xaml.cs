using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using PhotoSorter.Workbench;
using PhotoSorterEngine;
using PhotoSorterEngine.Interfaces;
using System.IO.Abstractions;
using Windows.Graphics;
using Windows.Graphics.Display;

namespace PhotoSorter.UI.Uno;

public partial class App : Application
{
    private Window? window;
    private ServiceProvider? services;
    public App()
    {
        Resources.MergedDictionaries.Add(new Microsoft.UI.Xaml.Controls.XamlControlsResources());
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        services = new ServiceCollection()
            .AddSingleton<IFileSystem, FileSystem>()
            .AddSingleton<IFileCreationDatetimeExtractor, FileCreationDatetimeExtractor>()
            .AddSingleton<IRenamer, Renamer>()
            .AddSingleton<ImportPlanner>()
            .AddSingleton<ImportExecutor>()
            .AddSingleton(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PHOTOSORTER_SMOKE_SETTINGS_PATH"))
                ? SettingsStore.Default() : new SettingsStore(Environment.GetEnvironmentVariable("PHOTOSORTER_SMOKE_SETTINGS_PATH")!))
            .AddSingleton<IFolderSelection, DesktopFolderSelection>()
            .AddSingleton<WorkbenchViewModel>(s => new(s.GetRequiredService<ImportPlanner>(), s.GetRequiredService<IRenamer>(), s.GetRequiredService<SettingsStore>()))
            .BuildServiceProvider();
        var vm = services.GetRequiredService<WorkbenchViewModel>();
        var page = new WorkbenchPage(vm, services.GetRequiredService<IFolderSelection>());
        window = new Window { Title = "PhotoSorter — Preview Workbench", Content = page };
        page.Loaded += RestoreWindowSize;
        window.Activate();
        void RestoreWindowSize(object sender, RoutedEventArgs eventArgs)
        {
            page.Loaded -= RestoreWindowSize;
            try
            {
                var display = DisplayInformation.GetForCurrentView();
                var size = vm.Settings.WindowSizeForDisplay(display.ScreenWidthInRawPixels, display.ScreenHeightInRawPixels);
                window.AppWindow.Resize(new SizeInt32(size.Width, size.Height));
            }
            catch (NotSupportedException) { }
            catch (NotImplementedException) { }
        }
        window.Closed += (_, _) =>
        {
            vm.Cancel();
            try
            {
                var size = window.AppWindow.Size;
                if (size.Width > 0 && size.Height > 0)
                    vm.Update(vm.Settings with { WindowWidth = size.Width, WindowHeight = size.Height });
            }
            catch (NotSupportedException) { }
            catch (NotImplementedException) { }
        };
    }
}
