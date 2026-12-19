# 1C rphost manager (адаптация под 1С:Предприятие 8.5)

Форк [zhichkin/rphost-manager](https://github.com/zhichkin/rphost-manager), адаптированный под платформу **8.5.1.1621** (работает и с 8.3.15+ при `ComProgId = V83.COMConnector`).

[Подробное описание идеи и решаемой задачи](https://rarus.ru/publications/20200518-ot-ekspertov-1c-rarus-optimizatsiya-perezapuska-rabochikh-protsessov-na-platforme-1c-8-3-15-i-vyshe-424479/#povyshennyi-raskhod-pamyati-i-vozmozhnye-prichiny)

Служба Windows следит за объёмом памяти каждого rphost'а. Если какой-либо rphost превысил свой лимит, служба на `WorkingServerResetWaitTime` секунд выставляет рабочему серверу **TemporaryAllowedProcessesTotalMemory** = `ResetMemoryLimitPercent`% от текущего суммарного объёма и **TemporaryAllowedProcessesTotalMemoryTimeLimit** = 1 с. Менеджер кластера начинает мягкий перезапуск процессов, начиная с самого «тяжёлого». Затем служба возвращает исходные значения.

## Что изменено относительно оригинала (v1.0 → v2.0)

| Область | Было | Стало |
|---|---|---|
| COM-коннектор | жёстко `V83.COMConnector` | `ComProgId` в настройках, по умолчанию `V85.COMConnector`; в лог пишется путь и версия зарегистрированной `comcntr.dll` |
| Runtime | .NET Core 3.1 (EOL), AnyCPU/x86 | .NET 8, сборки win-x64 и win-x86 (разрядность = разрядности сервера 1С) |
| Восстановление лимитов | без `finally`: при исключении сервер оставался с лимитом «80% / 1 с» и непрерывно перезапускал rphost | `try/finally` + 5 повторов, при неудаче — запись `CRITICAL` с исходными значениями |
| Память > 2 Гб | `int memorySize * 1024` переполнялся на rphost больше 2 Гб, суммарный объём считался неверно | расчёт в `long` |
| Типы COM | прямые приведения `(int)`/`(long)` | `Convert.ToInt64/ToBoolean` — устойчиво к смене типов в 8.5 |
| Безопасный запуск | — | `DryRun` (по умолчанию `true`): только логирование превышений |
| Аргументы COM-вызовов | позднее связывание .NET Framework | в .NET 8 COM-объекты явно передаются как `VT_DISPATCH` (`DispatchWrapper`), иначе 1С не аутентифицирует администратора кластера (v2.0.1) |
| Защита от циклов | — | `WorkingServerResetCooldown`: не чаще одного сброса сервера за N секунд |
| Соединение | при ошибке объекты COM не освобождались | соединение пересоздаётся и освобождается на каждой инспекции |
| Остановка службы | всегда ждала полный `ShutdownTimeout` | ждёт только завершения текущей инспекции |
| Лог | удалялся при переполнении, писался без сброса на диск (при аварийной остановке — файл из нулевых байтов) | ротация в `*.log.1`, запись `WriteThrough`; «превышений нет» больше не пишется каждые N секунд |

## Установка

1. Установить [.NET 8 Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) той же разрядности, что и сервер 1С (x64 или x86).
2. Распаковать сборку нужной разрядности (`win-x64` для 64-битного сервера 1С, `win-x86` для 32-битного), например, в `D:\RphostManager`.
3. От имени администратора:
   ```powershell
   D:\RphostManager\scripts\install.ps1 -PlatformVersion 8.5.1.1621 -InstallDir D:\RphostManager -Arch x64
   ```
   Скрипт регистрирует `C:\Program Files\1cv8\8.5.1.1621\bin\comcntr.dll`, проверяет создание `V85.COMConnector`, создаёт службу с автоперезапуском при сбое.
4. Заполнить `appsettings.json` и проверить без службы, от того же пользователя, под которым будет работать служба:
   ```powershell
   D:\RphostManager\rphost-manager.exe --check
   ```
   `--check` выполняет одну инспекцию в режиме DryRun и печатает в консоль аутентификацию, список rphost и их память.
5. Запустить службу, проверить `rphost-manager.log` в режиме `DryRun`, затем выставить `"DryRun": false` и перезапустить службу.

Важно для 8.5:
- `V83.COMConnector` к кластеру 8.5 не подключится («Несоответствие версий клиента и сервера»).
- Версия `comcntr.dll` должна совпадать с версией агента кластера (`ragent`). После обновления платформы повторно зарегистрируйте `comcntr.dll` новой версии.
- В одном процессе не должны создаваться коннекторы 8.3 и 8.5 одновременно.
- У «Интервала превышения допустимого объёма памяти» значение по умолчанию 0 (перезапуск выключен). Служба временно выставляет 1 с и затем возвращает исходное значение.

## Настройки

| Параметр | По умолчанию | Описание |
|---|---|---|
| `LogSize` | 1048576 | размер лога в байтах, затем ротация в `rphost-manager.log.1` |
| `ComProgId` | `V85.COMConnector` | ProgID коннектора (`V83.COMConnector` для 8.3) |
| `CLSID` | пусто | если задан, используется вместо ProgID. 8.5: `BBAB44B3-6C80-43B1-AFEC-3094B12122BE`, 8.3: `181E893D-73A4-4722-B61D-D604B3D67D47` |
| `ComArgumentMarshaling` | `Dispatch` | как передавать COM-объекты (кластер, рабочий сервер) в методы агента: `Dispatch` — как `VT_DISPATCH` (нужно для .NET 8, иначе `Authenticate` отвечает «Администратор кластера не аутентифицирован»); `Raw` — поведение v2.0.0, только для диагностики |
| `ServerAddress` | `tcp://localhost:1540` | адрес агента центрального сервера |
| `UserName` / `Password` | пусто | администратор кластера |
| `InspectionPeriodicity` | 300 | период инспекции, секунд (минимум 10) |
| `DryRun` | `true` | только логировать превышения, не менять настройки серверов |
| `WorkingServerResetWaitTime` | 10 | сколько секунд держать временный лимит |
| `WorkingServerResetCooldown` | 900 | минимальный интервал между сбросами одного сервера, секунд |
| `ResetMemoryLimitPercent` | 80 | временный лимит в % от текущего суммарного объёма процессов сервера (10–95) |
| `WorkingProcessMemoryLimit` | 4194304 | общий лимит памяти одного rphost, Кб |
| `WorkingServerMemoryLimits` | `{}` | allowlist рабочих серверов с индивидуальными лимитами, Кб. Пусто — все серверы с общим лимитом |
| `HostOptions.ShutdownTimeout` | `00:01:30` | максимум ожидания завершения инспекции при остановке; должен быть больше `WorkingServerResetWaitTime` + ~30 с |

Пример:
```json
{
  "ComProgId": "V85.COMConnector",
  "ServerAddress": "tcp://srv1c-03:1540",
  "UserName": "cluster-admin",
  "Password": "***",
  "DryRun": false,
  "InspectionPeriodicity": 300,
  "WorkingServerResetWaitTime": 10,
  "WorkingServerResetCooldown": 900,
  "WorkingProcessMemoryLimit": 8388608,
  "WorkingServerMemoryLimits": {
    "srv1c-03": 8388608
  },
  "HostOptions": { "ShutdownTimeout": "00:01:30" }
}
```

Имя рабочего сервера в `WorkingServerMemoryLimits` должно совпадать с `HostName` из консоли кластера (регистр не важен).

## Сборка

```powershell
dotnet publish src/rphost-manager/rphost-manager.csproj -c Release -r win-x64 -o publish-x64
dotnet publish src/rphost-manager/rphost-manager.csproj -c Release -r win-x86 -o publish-x86
Copy-Item scripts publish-x64\scripts -Recurse; Copy-Item scripts publish-x86\scripts -Recurse
```
