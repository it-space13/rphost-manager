using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace rphost_manager
{
    public sealed class WorkerService : BackgroundService
    {
        private AppSettings Settings { get; }
        private IRpHostManagerService RpHostManager { get; }

        public WorkerService(IRpHostManagerService rpHostManager, IOptions<AppSettings> settings)
        {
            Settings = settings.Value;
            RpHostManager = rpHostManager;
        }

        public override Task StartAsync(CancellationToken cancellationToken)
        {
            FileLogger.Log("rphost manager " + typeof(WorkerService).Assembly.GetName().Version
                + " is started. Server " + Settings.ServerAddress
                + ", COM " + (string.IsNullOrWhiteSpace(Settings.CLSID) ? Settings.ComProgId : "{" + Settings.CLSID + "}")
                + ", periodicity " + Settings.InspectionPeriodicity + " s"
                + (Settings.DryRun ? ", DRY-RUN mode (settings of working servers are not changed)." : "."));
            return base.StartAsync(cancellationToken);
        }

        public override async Task StopAsync(CancellationToken cancellationToken)
        {
            FileLogger.Log("rphost manager is stopping ...");
            // base.StopAsync отменяет stoppingToken и ждёт завершения текущей инспекции
            // (в том числе восстановления лимитов рабочего сервера) не дольше HostOptions.ShutdownTimeout
            await base.StopAsync(cancellationToken);
            FileLogger.Log("rphost manager is stopped.");
        }

        protected override Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // COM-вызовы синхронные (позднее связывание), поэтому цикл инспекции работает в отдельном долгоживущем потоке
            return Task.Factory.StartNew(() => DoWork(stoppingToken), stoppingToken,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        private void DoWork(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    RpHostManager.InspectWorkingProcesses();
                }
                catch (Exception error)
                {
                    FileLogger.Log(ExceptionHelper.GetErrorText(error));
                }

                if (stoppingToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(Math.Max(10, Settings.InspectionPeriodicity))))
                {
                    return;
                }
            }
        }
    }
}
