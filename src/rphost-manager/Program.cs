using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System;

namespace rphost_manager
{
    public static class Program
    {
        public static void Main(string[] args)
        {
            if (!OperatingSystem.IsWindows())
            {
                Console.Error.WriteLine("rphost-manager works on Windows only (COM connector 1C).");
                return;
            }
            CreateHostBuilder(args).Build().Run();
        }

        private static IHostBuilder CreateHostBuilder(string[] args)
        {
            return Host.CreateDefaultBuilder(args)
                .UseContentRoot(AppContext.BaseDirectory)
                .UseWindowsService(options => options.ServiceName = "1C RpHost Manager")
                .ConfigureAppConfiguration((context, config) =>
                {
                    config.SetBasePath(AppContext.BaseDirectory);
                })
                .ConfigureServices((context, services) =>
                {
                    IConfiguration config = context.Configuration;

                    AppSettings settings = new AppSettings();
                    config.Bind(settings);
                    FileLogger.LogSize = settings.LogSize;

                    services.Configure<AppSettings>(config);
                    services.Configure<HostOptions>(config.GetSection("HostOptions"));
#pragma warning disable CA1416 // проверка платформы выполнена в Main
                    services.AddSingleton<IRpHostManagerService, RpHostManagerService>();
#pragma warning restore CA1416
                    services.AddHostedService<WorkerService>();
                });
        }
    }
}
