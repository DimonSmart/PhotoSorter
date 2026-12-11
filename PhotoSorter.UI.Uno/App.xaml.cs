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
            .AddSingleton<WorkbenchViewModel>(s => new(s.GetRequiredService<ImportPlanner>(), s.GetRequiredService<ImportExecutor>(), s.GetRequiredService<IRenamer>(), s.GetRequiredService<SettingsStore>()))
            .BuildServiceProvider();
        var vm = services.GetRequiredService<WorkbenchViewModel>();
        var page = new WorkbenchPage(vm, services.GetRequiredService<IFolderSelection>());
        window = new Window { Title = "PhotoSorter — Preview Workbench", Content = page };
        page.Loaded += RestoreWindowSize;
        window.Activated += (_, _) => vm.RefreshValidation();
        var settingsTimer = page.DispatcherQueue.CreateTimer();
        settingsTimer.Interval = TimeSpan.FromMilliseconds(500);
        settingsTimer.Tick += (_, _) => { settingsTimer.Stop(); vm.FlushSettings(); };
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(vm.Settings)) return;
            settingsTimer.Stop();
            settingsTimer.Start();
        };
        window.Activate();
        void RestoreWindowSize(object sender, RoutedEventArgs eventArgs)
        {
            page.Loaded -= RestoreWindowSize;
            try
            {
                var display = DisplayInformation.GetForCurrentView();
                var size = vm.Settings.WindowSizeForDisplay(display.ScreenWidthInRawPixels, display.ScreenHeightInRawPixels);
                window.AppWindow.Resize(new SizeInt32(size.Width, size.Height));
                var marker = Environment.GetEnvironmentVariable("PHOTOSORTER_SMOKE_LAYOUT_MARKER");
                if (!string.IsNullOrEmpty(marker))
                    _ = RecordWindowLayout(marker, display);
            }
            catch (NotSupportedException) { }
            catch (NotImplementedException) { }
        }
        async Task RecordWindowLayout(string marker, DisplayInformation display)
        {
            await Task.Delay(4000);
            var size = window.AppWindow.Size;
            File.WriteAllText(marker + ".window", FormattableString.Invariant($"window={size.Width}x{size.Height} display={display.ScreenWidthInRawPixels}x{display.ScreenHeightInRawPixels} scale={display.RawPixelsPerViewPixel}"));
        }
        bool closePrompt = false;
        window.AppWindow.Closing += (_, closing) =>
        {
            if (!vm.IsAnalyzing) return;
            closing.Cancel = true;
            if (closePrompt) return;
            closePrompt = true;
            if (!page.DispatcherQueue.TryEnqueue(async () => await PromptCloseAsync())) closePrompt = false;
        };
        async Task PromptCloseAsync()
        {
            try
            {
                var dialog = new Microsoft.UI.Xaml.Controls.ContentDialog
                {
                    Title = "Operation in progress", Content = "Continue the operation or cancel and close after it finishes safely?",
                    PrimaryButtonText = "Cancel and close", CloseButtonText = "Continue", XamlRoot = page.XamlRoot
                };
                if (await dialog.ShowAsync() != Microsoft.UI.Xaml.Controls.ContentDialogResult.Primary) return;
                vm.Cancel();
                await vm.WaitForIdleAsync();
                window.Close();
            }
            finally { closePrompt = false; }
        }
        window.Closed += (_, _) =>
        {
            settingsTimer.Stop();
            try
            {
                var size = window.AppWindow.Size;
                if (size.Width > 0 && size.Height > 0)
                    vm.Update(vm.Settings with { WindowWidth = size.Width, WindowHeight = size.Height });
            }
            catch (NotSupportedException) { }
            catch (NotImplementedException) { }
            finally { settingsTimer.Stop(); vm.FlushSettings(); }
        };
    }
}
