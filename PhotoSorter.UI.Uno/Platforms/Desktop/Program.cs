using Uno.UI.Hosting;

namespace PhotoSorter.UI.Uno;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (OperatingSystem.IsMacOS())
        {
            global::Uno.UI.FeatureConfiguration.Rendering.UseMetalOnMacOS = false;
        }

        UnoPlatformHostBuilder.Create()
            .App(() => new App())
            .UseX11()
            .UseMacOS()
            .UseWin32()
            .Build().Run();
    }
}
