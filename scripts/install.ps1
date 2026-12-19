<#
.SYNOPSIS
  Установка / обновление службы "1C RpHost Manager" для платформы 1С 8.5.
.EXAMPLE
  .\install.ps1 -PlatformVersion 8.5.1.1621 -InstallDir D:\RphostManager
#>
param(
    [string]$PlatformVersion = "8.5.1.1621",
    [string]$InstallDir      = "D:\RphostManager",
    [string]$ServiceName     = "1C RpHost Manager",
    [ValidateSet("x64","x86")][string]$Arch = "x64",
    [switch]$SkipComRegistration
)

$ErrorActionPreference = "Stop"

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Запустите скрипт от имени администратора."
}

# 1. .NET 8 Runtime
$dotnetExe = if ($Arch -eq "x86") { "${env:ProgramFiles(x86)}\dotnet\dotnet.exe" } else { "$env:ProgramFiles\dotnet\dotnet.exe" }
$runtimes = if (Test-Path $dotnetExe) { & $dotnetExe --list-runtimes 2>$null } else { @() }
if (-not ($runtimes -match "Microsoft.NETCore.App 8\.")) {
    throw "Не найден .NET 8 Runtime ($Arch). Установите runtime разрядности $Arch: https://dotnet.microsoft.com/download/dotnet/8.0"
}

# 2. COM-коннектор 8.5 той же разрядности, что сервер 1С и сборка службы
if ($Arch -eq "x64") {
    $comcntr  = "$env:ProgramFiles\1cv8\$PlatformVersion\bin\comcntr.dll"
    $regsvr32 = "$env:windir\System32\regsvr32.exe"
} else {
    $comcntr  = "${env:ProgramFiles(x86)}\1cv8\$PlatformVersion\bin\comcntr.dll"
    $regsvr32 = "$env:windir\SysWOW64\regsvr32.exe"
}
if (-not $SkipComRegistration) {
    if (-not (Test-Path $comcntr)) { throw "Не найден $comcntr" }
    $p = Start-Process -FilePath $regsvr32 -ArgumentList "/s `"$comcntr`"" -Wait -PassThru
    if ($p.ExitCode -ne 0) { throw "regsvr32 вернул $($p.ExitCode)" }
}
if ($Arch -eq "x86") {
    Write-Host "x86: проверка V85.COMConnector в 32-битном PowerShell"
    & "$env:windir\SysWOW64\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -Command '$ErrorActionPreference = [Management.Automation.ActionPreference]::Stop; try { $c = New-Object -ComObject V85.COMConnector; Write-Output OK; exit 0 } catch { Write-Output $_.Exception.Message; exit 1 }'
    if ($LASTEXITCODE -ne 0) { throw "V85.COMConnector (x86) не создаётся" }
} else { try {
    $c = New-Object -ComObject "V85.COMConnector"
    [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($c)
    Write-Host "V85.COMConnector создаётся - OK"
} catch {
    throw "V85.COMConnector не создаётся: $($_.Exception.Message)"
} }

# 3. Файлы службы (appsettings.json не перезаписывается, если уже есть)
$src = Split-Path -Parent $PSScriptRoot
if (-not (Test-Path $InstallDir)) { New-Item -ItemType Directory -Path $InstallDir | Out-Null }

$svc = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($svc -and $svc.Status -eq "Running") { Stop-Service -Name $ServiceName -Force; Start-Sleep 3 }

if ((Resolve-Path $src).Path.TrimEnd('\') -ne (Resolve-Path $InstallDir).Path.TrimEnd('\')) {
    Get-ChildItem $src -File | Where-Object { $_.Name -ne "appsettings.json" -or -not (Test-Path (Join-Path $InstallDir "appsettings.json")) } |
        Copy-Item -Destination $InstallDir -Force
}

# 4. Служба + автоперезапуск при сбое
$exe = Join-Path $InstallDir "rphost-manager.exe"
if (-not $svc) {
    & sc.exe create "$ServiceName" binPath= "`"$exe`"" start= delayed-auto DisplayName= "$ServiceName" | Out-Null
    & sc.exe description "$ServiceName" "Перезапуск rphost 1С при превышении лимита памяти (платформа 8.5)" | Out-Null
}
& sc.exe failure "$ServiceName" reset= 86400 actions= restart/60000/restart/60000/restart/300000 | Out-Null

Write-Host "Проверьте $InstallDir\appsettings.json (ServerAddress, UserName/Password, лимиты), затем:"
Write-Host "  Start-Service '$ServiceName'"
Write-Host "Первый запуск идёт в DryRun=true: смотрите rphost-manager.log и только потом ставьте DryRun=false."
