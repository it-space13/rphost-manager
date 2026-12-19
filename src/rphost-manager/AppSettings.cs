using System.Collections.Generic;

namespace rphost_manager
{
    public sealed class AppSettings
    {
        public int LogSize { get; set; } = 1024 * 1024; // bytes, после превышения лог ротируется в *.log.1

        // ProgID COM-коннектора. Для платформы 8.5 — V85.COMConnector, для 8.3 — V83.COMConnector.
        public string ComProgId { get; set; } = "V85.COMConnector";
        // CLSID COM-коннектора. Если задан, используется вместо ProgID.
        // 8.5: BBAB44B3-6C80-43B1-AFEC-3094B12122BE, 8.3: 181E893D-73A4-4722-B61D-D604B3D67D47
        public string CLSID { get; set; } = string.Empty;

        // Маршалинг COM-объектов (кластер, рабочий сервер), передаваемых аргументами в методы агента:
        // "Dispatch" (по умолчанию) — как VT_DISPATCH через DispatchWrapper, обязательно для .NET 8 + 8.5;
        // "Raw" — как в v2.0.0 (только для диагностики).
        public string ComArgumentMarshaling { get; set; } = "Dispatch";

        public string ServerAddress { get; set; } = string.Empty; // tcp://srv1c:1540
        public string UserName { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;

        public int InspectionPeriodicity { get; set; } = 300; // seconds
        public int WorkingServerResetWaitTime { get; set; } = 10; // seconds
        // Минимальный интервал между двумя сбросами одного рабочего сервера (защита от циклических перезапусков).
        public int WorkingServerResetCooldown { get; set; } = 900; // seconds
        // Доля (в процентах) от текущего суммарного объёма памяти, которая выставляется временным лимитом.
        public int ResetMemoryLimitPercent { get; set; } = 80;

        // Режим наблюдения: превышения логируются, но настройки рабочих серверов не меняются.
        public bool DryRun { get; set; } = true;

        public long WorkingProcessMemoryLimit { get; set; } = 4194304; // kilobytes = 4 Gb
        // Allowlist рабочих серверов и индивидуальные лимиты rphost (KB). Пусто — все серверы с общим лимитом.
        public Dictionary<string, long> WorkingServerMemoryLimits { get; set; } = new Dictionary<string, long>();
    }
}
