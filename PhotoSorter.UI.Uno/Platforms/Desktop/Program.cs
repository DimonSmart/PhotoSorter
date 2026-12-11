using Uno.UI.Hosting;

namespace PhotoSorter.UI.Uno;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        UnoPlatformHostBuilder.Create()
            .App(() => new App())
            .UseX11()
            .UseMacOS()
            .UseWin32()
            .Build().Run();
    }
}
