using Microsoft.Extensions.Options;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;

namespace rphost_manager
{
    public interface IRpHostManagerService
    {
        void InspectWorkingProcesses();
    }

    [SupportedOSPlatform("windows")]
    public sealed class RpHostManagerService : IRpHostManagerService
    {
        private const int RESTORE_ATTEMPTS = 5;

        private object _connector;
        private object _serverAgent;
        private bool _connectorInfoLogged = false;

        // время последнего сброса по каждому рабочему серверу (защита от циклических перезапусков)
        private readonly Dictionary<string, DateTime> _lastReset = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        private AppSettings Settings { get; }
        private bool UseDispatchWrapper => !string.Equals(Settings.ComArgumentMarshaling, "Raw", StringComparison.OrdinalIgnoreCase);
        private string ProgId => string.IsNullOrWhiteSpace(Settings.ComProgId) ? "V85.COMConnector" : Settings.ComProgId;

        public RpHostManagerService(IOptions<AppSettings> options)
        {
            Settings = options.Value;
        }

        #region COM helpers

        private static object Get(object target, string name)
        {
            return target.GetType().InvokeMember(name, BindingFlags.Public | BindingFlags.GetProperty, null, target, null);
        }
        private static void Set(object target, string name, object value)
        {
            target.GetType().InvokeMember(name, BindingFlags.Public | BindingFlags.SetProperty, null, target, new object[] { value });
        }
        private object Call(object target, string name, params object[] args)
        {
            return target.GetType().InvokeMember(name, BindingFlags.Public | BindingFlags.InvokeMethod, null, target, WrapComArguments(args));
        }

        // Built-in COM interop .NET 8 при позднем связывании передаёт __ComObject-аргумент как VT_UNKNOWN,
        // а comcntr.dll ждёт VT_DISPATCH: Authenticate(cluster, ...) отвечает «Администратор кластера не аутентифицирован»,
        // аналогично страдают GetWorkingProcesses/GetWorkingServers/UpdateWorkingServer.
        // DispatchWrapper принудительно маршалит аргумент как VT_DISPATCH (поведение .NET Framework / PowerShell 5.1).
        private object[] WrapComArguments(object[] args)
        {
            if (args == null || args.Length == 0 || !UseDispatchWrapper) return args;
            object[] wrapped = new object[args.Length];
            for (int i = 0; i < args.Length; i++)
            {
                object arg = args[i];
#pragma warning disable CS0618 // DispatchWrapper помечен Obsolete, но поддерживается в .NET 8 на Windows
                wrapped[i] = (arg != null && Marshal.IsComObject(arg)) ? new DispatchWrapper(arg) : arg;
#pragma warning restore CS0618
            }
            return wrapped;
        }
        // COM может вернуть Int32/Int64/Double/Decimal в зависимости от версии платформы — приводим явно
        private static long GetInt64(object target, string name) => Convert.ToInt64(Get(target, name));
        private static bool GetBool(object target, string name) => Convert.ToBoolean(Get(target, name));
        private static string GetString(object target, string name) => Convert.ToString(Get(target, name)) ?? string.Empty;
        private static object[] ToArray(object comResult)
        {
            if (comResult == null) return Array.Empty<object>();
            if (comResult is object[] array) return array;
            if (comResult is Array any)
            {
                object[] result = new object[any.Length];
                any.CopyTo(result, 0);
                return result;
            }
            return new object[] { comResult };
        }
        private static void Release(object comObject)
        {
            if (comObject != null && Marshal.IsComObject(comObject))
            {
                Marshal.FinalReleaseComObject(comObject);
            }
        }
        private static void Release(object[] comObjects)
        {
            if (comObjects == null) return;
            for (int i = 0; i < comObjects.Length; i++)
            {
                Release(comObjects[i]);
                comObjects[i] = null;
            }
        }
        private void Dispose()
        {
            Release(_serverAgent);
            _serverAgent = null;
            Release(_connector);
            _connector = null;
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        #endregion

        public void InspectWorkingProcesses()
        {
            try
            {
                if (!InitializeConnector()) return;
                if (!InitializeServerAgent()) return;

                object[] clusters = GetClusters();
                if (clusters.Length == 0)
                {
                    FileLogger.Log("List of clusters is empty.");
                    return;
                }
                try
                {
                    foreach (object cluster in clusters)
                    {
                        try
                        {
                            InspectCluster(cluster); // IClusterInfo
                        }
                        catch (Exception error)
                        {
                            FileLogger.Log("Cluster inspection failed." + Environment.NewLine + ExceptionHelper.GetErrorText(error));
                        }
                    }
                }
                finally
                {
                    Release(clusters);
                }
            }
            finally
            {
                // соединение пересоздаётся на каждой инспекции: после рестарта ragent/rmngr старый объект невалиден
                Dispose();
            }
        }

        private bool InitializeConnector()
        {
            if (_connector != null) return true;

            Type connectorType;
            string id;
            if (string.IsNullOrWhiteSpace(Settings.CLSID))
            {
                id = "ProgID \"" + ProgId + "\"";
                connectorType = Type.GetTypeFromProgID(ProgId);
            }
            else
            {
                id = "CLSID {" + Settings.CLSID.Trim('{', '}') + "}";
                connectorType = Type.GetTypeFromCLSID(new Guid(Settings.CLSID.Trim('{', '}')));
            }

            if (connectorType == null)
            {
                FileLogger.Log(id + " is not found. Register comcntr.dll of the server platform version "
                    + "(regsvr32 \"C:\\Program Files\\1cv8\\<version>\\bin\\comcntr.dll\"). For 8.5 use ProgID V85.COMConnector.");
                return false;
            }

            if (!_connectorInfoLogged)
            {
                LogConnectorLibrary(connectorType);
                FileLogger.Log("Cluster administrator (appsettings.json): '" + Settings.UserName + "'"
                    + (string.IsNullOrEmpty(Settings.Password) ? ", password is empty" : string.Empty) + ".");
                FileLogger.Log("COM object arguments marshaling: " + (UseDispatchWrapper ? "Dispatch (VT_DISPATCH)" : "Raw") + ".");
                _connectorInfoLogged = true;
            }

            try
            {
                _connector = Activator.CreateInstance(connectorType);
            }
            catch (Exception error)
            {
                FileLogger.Log("Failed to create " + id + "." + Environment.NewLine + ExceptionHelper.GetErrorText(error));
            }

            return (_connector != null);
        }

        // Пишет в лог путь и версию зарегистрированной comcntr.dll — главная причина ошибок после перехода на 8.5
        private static void LogConnectorLibrary(Type connectorType)
        {
            try
            {
                Guid clsid = connectorType.GUID;
                using (RegistryKey key = Registry.ClassesRoot.OpenSubKey(@"CLSID\{" + clsid.ToString() + @"}\InprocServer32"))
                {
                    string path = key?.GetValue(null) as string;
                    string version = string.Empty;
                    if (!string.IsNullOrEmpty(path) && System.IO.File.Exists(path))
                    {
                        version = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileVersion;
                    }
                    FileLogger.Log("COM connector CLSID {" + clsid + "}: " + (path ?? "<InprocServer32 not found, COM+ application?>")
                        + (string.IsNullOrEmpty(version) ? string.Empty : ", version " + version)
                        + ", process " + (Environment.Is64BitProcess ? "x64" : "x86") + ".");
                }
            }
            catch (Exception error)
            {
                FileLogger.Log("Unable to read COM connector registration: " + error.Message);
            }
        }

        private bool InitializeServerAgent()
        {
            if (_serverAgent != null) return true;
            try
            {
                _serverAgent = Call(_connector, "ConnectAgent", Settings.ServerAddress); // IServerAgentConnection
            }
            catch (Exception error)
            {
                FileLogger.Log("Failed to connect " + Settings.ServerAddress + "."
                    + Environment.NewLine + ExceptionHelper.GetErrorText(error));
            }
            return (_serverAgent != null);
        }

        private object[] GetClusters()
        {
            try
            {
                return ToArray(Call(_serverAgent, "GetClusters")); // IClusterInfo[]
            }
            catch (Exception error)
            {
                FileLogger.Log("GetClusters failed." + Environment.NewLine + ExceptionHelper.GetErrorText(error));
                return Array.Empty<object>();
            }
        }

        private void InspectCluster(object cluster)
        {
            string clusterName = GetString(cluster, "ClusterName");

            if (!AuthenticateWithCluster(cluster, clusterName)) return;
            if (FileLogger.EchoToConsole) FileLogger.Log("Authenticated with cluster [" + clusterName + "] on " + Settings.ServerAddress + ".");

            Dictionary<string, ResetInfo> serversToReset = GetWorkingServersToReset(cluster);
            if (serversToReset.Count == 0)
            {
                if (FileLogger.EchoToConsole) FileLogger.Log("Cluster [" + clusterName + "]: memory limits are not exceeded.");
                return; // превышений нет — в лог не пишем, чтобы не раздувать его каждые N секунд
            }

            FileLogger.Log("Cluster [" + clusterName + "] on " + Settings.ServerAddress
                + ": working servers to be reset: " + string.Join(", ", serversToReset.Values) + (Settings.DryRun ? " [DRY-RUN]" : string.Empty));

            if (Settings.DryRun) return;

            object[] workingServers = GetWorkingServers(cluster);
            try
            {
                foreach (object workingServer in workingServers)
                {
                    try
                    {
                        ResetWorkingServer(cluster, workingServer, serversToReset);
                    }
                    catch (Exception error)
                    {
                        FileLogger.Log("Reset of working server failed." + Environment.NewLine + ExceptionHelper.GetErrorText(error));
                    }
                }
            }
            finally
            {
                Release(workingServers);
            }
        }

        private bool AuthenticateWithCluster(object cluster, string clusterName)
        {
            try
            {
                Call(_serverAgent, "Authenticate", cluster, Settings.UserName, Settings.Password);
                return true;
            }
            catch (Exception error)
            {
                FileLogger.Log("Failed to authenticate with cluster [" + clusterName + "] on " + Settings.ServerAddress
                    + Environment.NewLine + ExceptionHelper.GetErrorText(error));
                return false;
            }
        }

        private bool IsInspected(string hostName)
        {
            return Settings.WorkingServerMemoryLimits.Count == 0
                || Settings.WorkingServerMemoryLimits.ContainsKey(hostName);
        }

        private Dictionary<string, ResetInfo> GetWorkingServersToReset(object cluster)
        {
            Dictionary<string, ResetInfo> servers = new Dictionary<string, ResetInfo>(StringComparer.OrdinalIgnoreCase);

            object[] workingProcesses = ToArray(Call(_serverAgent, "GetWorkingProcesses", cluster));
            try
            {
                foreach (object workingProcess in workingProcesses)
                {
                    string pid = GetString(workingProcess, "PID");
                    bool enabled = GetBool(workingProcess, "IsEnable");
                    long memorySize = GetInt64(workingProcess, "MemorySize"); // Kb
                    string hostName = GetString(workingProcess, "HostName");

                    if (FileLogger.EchoToConsole)
                        FileLogger.Log("  " + hostName + " PID " + pid + " enabled=" + enabled + " memory=" + memorySize + " Kb");

                    if (!enabled) continue; // неактивные (уже выводимые) процессы не учитываем
                    if (!IsInspected(hostName)) continue; // сервер не в allowlist

                    if (!servers.TryGetValue(hostName, out ResetInfo info))
                    {
                        info = new ResetInfo { HostName = hostName };
                        servers.Add(hostName, info);
                    }
                    info.TotalMemory += memorySize * 1024L; // bytes, без переполнения Int32 на rphost > 2 Гб

                    if (IsWorkingProcessExceedsMemoryLimit(hostName, memorySize, out long memoryLimit))
                    {
                        info.Reset = true;
                        FileLogger.Log(hostName + ", PID " + pid + " (" + memorySize + " Kb) exceeds memory limit of " + memoryLimit + " Kb.");
                    }
                }
            }
            finally
            {
                Release(workingProcesses);
            }

            Dictionary<string, ResetInfo> result = new Dictionary<string, ResetInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in servers)
            {
                if (!item.Value.Reset) continue;

                if (_lastReset.TryGetValue(item.Key, out DateTime last)
                    && (DateTime.Now - last).TotalSeconds < Settings.WorkingServerResetCooldown)
                {
                    FileLogger.Log(item.Key + ": reset skipped, cooldown " + Settings.WorkingServerResetCooldown
                        + " s is active (last reset at " + last.ToString("yyyy-MM-dd HH:mm:ss") + ").");
                    continue;
                }
                result.Add(item.Key, item.Value);
            }
            return result;
        }

        private bool IsWorkingProcessExceedsMemoryLimit(string hostName, long memorySize, out long memoryLimit)
        {
            if (!Settings.WorkingServerMemoryLimits.TryGetValue(hostName, out memoryLimit))
            {
                memoryLimit = Settings.WorkingProcessMemoryLimit;
            }
            return memoryLimit > 0 && memorySize > memoryLimit;
        }

        private object[] GetWorkingServers(object cluster)
        {
            try
            {
                return ToArray(Call(_serverAgent, "GetWorkingServers", cluster));
            }
            catch (Exception error)
            {
                FileLogger.Log("GetWorkingServers failed." + Environment.NewLine + ExceptionHelper.GetErrorText(error));
                return Array.Empty<object>();
            }
        }

        private void ResetWorkingServer(object cluster, object workingServer, Dictionary<string, ResetInfo> serversToReset)
        {
            string hostName = GetString(workingServer, "HostName");
            if (!serversToReset.TryGetValue(hostName, out ResetInfo info)) return;

            long currentMemoryLimit = GetInt64(workingServer, "TemporaryAllowedProcessesTotalMemory"); // bytes, 0 = авто (80% RAM)
            long currentTimeLimit = GetInt64(workingServer, "TemporaryAllowedProcessesTotalMemoryTimeLimit"); // seconds

            int percent = Math.Clamp(Settings.ResetMemoryLimitPercent, 10, 95);
            long memoryLimit = info.TotalMemory / 100 * percent;

            FileLogger.Log(hostName + ": current limit " + (currentMemoryLimit / 1024) + " Kb / " + currentTimeLimit
                + " s; temporary limit " + (memoryLimit / 1024) + " Kb / 1 s for " + Settings.WorkingServerResetWaitTime + " s.");

            _lastReset[hostName] = DateTime.Now;

            try
            {
                Set(workingServer, "TemporaryAllowedProcessesTotalMemory", memoryLimit);
                Set(workingServer, "TemporaryAllowedProcessesTotalMemoryTimeLimit", 1L);
                Call(_serverAgent, "UpdateWorkingServer", cluster, workingServer);

                // ожидание не прерывается остановкой службы: восстановление настроек обязательно
                Thread.Sleep(TimeSpan.FromSeconds(Settings.WorkingServerResetWaitTime));
            }
            finally
            {
                RestoreWorkingServer(cluster, workingServer, hostName, currentMemoryLimit, currentTimeLimit);
            }
        }

        // Восстановление исходных лимитов с повторами: оставить на сервере лимит «80% от текущего / 1 с»
        // означает непрерывный перезапуск rphost'ов на проде.
        private void RestoreWorkingServer(object cluster, object workingServer, string hostName, long memoryLimit, long timeLimit)
        {
            for (int attempt = 1; attempt <= RESTORE_ATTEMPTS; attempt++)
            {
                try
                {
                    Set(workingServer, "TemporaryAllowedProcessesTotalMemory", memoryLimit);
                    Set(workingServer, "TemporaryAllowedProcessesTotalMemoryTimeLimit", timeLimit);
                    Call(_serverAgent, "UpdateWorkingServer", cluster, workingServer);
                    FileLogger.Log(hostName + ": limits restored to " + (memoryLimit / 1024) + " Kb / " + timeLimit + " s.");
                    return;
                }
                catch (Exception error)
                {
                    FileLogger.Log(hostName + ": restore attempt " + attempt + "/" + RESTORE_ATTEMPTS + " failed. "
                        + ExceptionHelper.GetErrorText(error));
                    Thread.Sleep(TimeSpan.FromSeconds(2 * attempt));
                }
            }
            FileLogger.Log("CRITICAL: " + hostName + ": limits were NOT restored. Set manually in the cluster console: "
                + "TemporaryAllowedProcessesTotalMemory=" + memoryLimit + " bytes, TimeLimit=" + timeLimit + " s.");
        }
    }
}
