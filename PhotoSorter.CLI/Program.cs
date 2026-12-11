using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PhotoSorterEngine.Interfaces;
using PhotoSorterEngine;
using Microsoft.Extensions.Configuration;


namespace PhotoSorter.CLI
{
    internal class Program
    {
        public static async Task Main(string[] args)
        {
            await Host.CreateDefaultBuilder(args)
            .UseContentRoot(AppContext.BaseDirectory)
            .ConfigureServices((hostContext, services) =>
            {
                services
                   .AddHostedService<ConsoleHostedService>()

                   .AddSingleton<IFileCreationDatetimeExtractor, FileCreationDatetimeExtractor>()
                   .AddSingleton<IRenamer, Renamer>()
                   .AddSingleton<ImportPlanner>()
                   .AddSingleton<ImportExecutor>()

                   .AddSingleton<System.IO.Abstractions.IFileSystem, System.IO.Abstractions.FileSystem>()
                   .AddOptions<PhotoSorterSettings>()
                       .Bind(hostContext.Configuration.GetSection("PhotoSorter"));

            })
             .ConfigureHostConfiguration(hostConfig =>
             {
                 hostConfig.AddEnvironmentVariables();
                 hostConfig.AddCommandLine(args);
             })
             .RunConsoleAsync();
        }
    }
}