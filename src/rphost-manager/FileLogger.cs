using System;
using System.IO;
using System.Text;

namespace rphost_manager
{
    public static class FileLogger
    {
        private static string _filePath;
        private static readonly object _syncLog = new object();
        private static string GetFilePath()
        {
            if (_filePath != null)
            {
                return _filePath;
            }
            // AppContext.BaseDirectory корректно работает и для single-file публикации
            _filePath = Path.Combine(AppContext.BaseDirectory, "rphost-manager.log");
            return _filePath;
        }
        public static int LogSize { get; set; } = 1024 * 1024;
        public static bool EchoToConsole { get; set; } = false;
        public static void Log(string text)
        {
            lock (_syncLog)
            {
                try
                {
                    LogSynchronized(text);
                }
                catch
                {
                    // логгер не должен ронять службу
                }
            }
        }
        private static void LogSynchronized(string text)
        {
            string filePath = GetFilePath();
            FileInfo file = new FileInfo(filePath);

            try
            {
                if (file.Exists && file.Length > LogSize)
                {
                    // ротация вместо удаления: предыдущий лог остаётся в *.log.1
                    File.Copy(filePath, filePath + ".1", true);
                    file.Delete();
                }
            }
            catch (Exception ex)
            {
                text += Environment.NewLine + ExceptionHelper.GetErrorText(ex);
            }

            string line = string.Format("[{0}] {1}{2}", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), text, Environment.NewLine);
            if (EchoToConsole) Console.Write(line);
            byte[] bytes = new UTF8Encoding(false).GetBytes(line);

            // WriteThrough + Flush(true): при аварийном завершении службы/сервера
            // в файле не остаётся «хвоста» из нулевых байтов
            using (FileStream stream = new FileStream(filePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, 4096, FileOptions.WriteThrough))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
        }
    }
}
