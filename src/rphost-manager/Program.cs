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
            bool check = Array.Exists(args, a => string.Equals(a, "--check", StringComparison.OrdinalIgnoreCase));
            string[] hostArgs = Array.FindAll(args, a => !string.Equals(a, "--check", StringComparison.OrdinalIgnoreCase));
            IHost host = CreateHostBuilder(hostArgs).Build();

            // rphost-manager.exe --check : одна инспекция в консоли, всегда в режиме DryRun
            if (check)
            {
                Console.OutputEncoding = System.Text.Encoding.UTF8;
                FileLogger.EchoToConsole = true;
                AppSettings settings = host.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<AppSettings>>().Value;
                settings.DryRun = true;
                settings.WorkingServerResetCooldown = 0;
                FileLogger.Log("--check: single inspection, DRY-RUN, server " + settings.ServerAddress
                    + ", COM " + (string.IsNullOrWhiteSpace(settings.CLSID) ? settings.ComProgId : "{" + settings.CLSID + "}")
                    + ", marshaling " + settings.ComArgumentMarshaling
                    + ", process " + (Environment.Is64BitProcess ? "x64" : "x86") + ", OS user " + Environment.UserName
                    + ", cluster user '" + settings.UserName + "'");
#pragma warning disable CA1416
                host.Services.GetRequiredService<IRpHostManagerService>().InspectWorkingProcesses();
#pragma warning restore CA1416
                FileLogger.Log("--check: finished.");
                return;
            }

            host.Run();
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
                    // Настройки службы читаются ТОЛЬКО из appsettings.json, без переменных окружения:
                    // CreateDefaultBuilder добавляет AddEnvironmentVariables() без префикса, и системная
                    // переменная Windows USERNAME (ключи регистронезависимы) перекрывала "UserName" из json —
                    // служба аутентифицировалась в кластере под пользователем ОС (v2.0.0–v2.0.1).
                    IConfiguration config = new ConfigurationBuilder()
                        .SetBasePath(AppContext.BaseDirectory)
                        .AddJsonFile("appsettings.json", optional: false, reloadOnChange: false)
                        .Build();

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
