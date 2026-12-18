# Сквозная проверка установщика: установка, запуск, обновление, сбой и удаление.
# Запуск: powershell -ExecutionPolicy Bypass -File tools\check-installer.ps1
# Обычно ярлыки, данные и записи реестра идут в отдельное место. С -Real проверяются настоящие места Windows;
# сохранение игрока не задевается, а записи моста браузеров после проверки возвращаются.
param([switch]$Real)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$setup = Join-Path $repo 'artifacts\installer\ADHDWindows-Setup.exe'
$root = Join-Path ([IO.Path]::GetTempPath()) "adhdwindows-setup-check-$PID"
$dir = Join-Path $root 'Моя программа'
$user = Join-Path $root 'user'
$probe = 'HKCU:\Software\ADHDWindowsRecoveryProbe'
$hive = if ($Real) { 'HKCU:' } else { 'HKCU:\Software\ADHDWindowsSetupCheck' }
$startMenu = if ($Real) { [Environment]::GetFolderPath('Programs') } else { Join-Path $root 'start-menu' }
$desktop = if ($Real) { [Environment]::GetFolderPath('DesktopDirectory') } else { Join-Path $root 'desktop' }
$uninstallKey = "$hive\Software\Microsoft\Windows\CurrentVersion\Uninstall\ADHDWindows"
$runKey = "$hive\Software\Microsoft\Windows\CurrentVersion\Run"
$hostParents = 'Google\Chrome', 'Chromium', 'Microsoft\Edge', 'Yandex\YandexBrowser', 'Mozilla'
$extra = if ($Real) { @() } else { @("--check-root=$root") }
$script:failed = 0

function Check([string]$what, [bool]$ok) {
    if ($ok) { Write-Output "  ок   $what" } else { $script:failed++; Write-Output "  СБОЙ $what" }
}
function Wait-Until([scriptblock]$condition, [int]$seconds = 20) {
    $until = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $until) { if (& $condition) { return $true }; Start-Sleep -Milliseconds 200 }
    return [bool](& $condition)
}
function Invoke-Exe([string]$path, [string[]]$arguments) {
    $line = ($arguments | ForEach-Object { "`"$_`"" }) -join ' '
    $process = Start-Process $path -ArgumentList $line -PassThru -Wait
    return $process.ExitCode
}
function Get-Own { Get-Process ADHDWindows* -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($dir) } }
function Start-App([string]$token) {
    Start-Process (Join-Path $dir 'ADHDWindows.exe') -ArgumentList '--dev', "`"--user-dir=$user`"", "--recovery-probe=$token"
    Check 'программа запустилась, тестовое изменение Windows сделано' (Wait-Until { (Test-Path $probe) -and ((Get-Item $probe).Property -contains $token) })
    Start-Sleep -Seconds 2
}
function Get-HostValues {
    foreach ($parent in $hostParents) {
        $path = "HKCU:\Software\$parent\NativeMessagingHosts\com.adhdwindows.bridge"
        if (Test-Path $path) { [pscustomobject]@{ Path = $path; Value = (Get-Item $path).GetValue('') } }
    }
}

if (-not (Test-Path $setup)) { throw 'Сначала соберите установщик: tools\build-installer.ps1' }
if ($Real -and (Test-Path $uninstallKey)) { throw 'Программа уже установлена. Проверка -Real удалила бы её.' }

# Окна открываются на втором мониторе, а мост браузеров не пересекается с настоящим.
Add-Type -AssemblyName System.Windows.Forms
$second = [Windows.Forms.Screen]::AllScreens | Where-Object { -not $_.Primary } | Select-Object -First 1
if ($second) { $env:ADHDWINDOWS_TEST_SCREEN = "$($second.Bounds.X + 200),$($second.Bounds.Y + 200)" }
$env:ADHDWINDOWS_BRIDGE = "ADHDWindows.SetupCheck.$PID"
$hosts = @(Get-HostValues)

try {
    Write-Output 'Установка'
    Check 'установщик завершился без ошибок' ((Invoke-Exe $setup (@('--silent', "--dir=$dir") + $extra)) -eq 0)
    Check 'файлы на месте' ((Test-Path "$dir\ADHDWindows.exe") -and (Test-Path "$dir\dotnet\shared") -and (Test-Path "$dir\Uninstall.exe"))
    Check 'тестового модуля нет' (-not (Test-Path "$dir\modules\ADHDWindows.Modules.Sample"))
    Check 'есть запись в списке приложений' ((Get-ItemProperty $uninstallKey).InstallLocation -eq $dir)
    Check 'есть автозапуск' ((Get-ItemProperty $runKey).ADHDWindows -eq "`"$dir\ADHDWindows.exe`"")
    Check 'есть ярлыки' ((Test-Path "$startMenu\ADHDWindows.lnk") -and (Test-Path "$desktop\ADHDWindows.lnk"))

    Write-Output 'Работа установленной программы'
    # Модуль добавлен человеком: установщик о нём не знает. Он же делает тестовое изменение Windows.
    Copy-Item (Join-Path $repo 'src\ADHDWindows.App\bin\Release\net10.0-windows\modules\ADHDWindows.Modules.Sample') "$dir\modules" -Recurse
    # В режиме разработчика блокировка и мост включаются, только если ограничить их папкой.
    New-Item -ItemType Directory -Force $user | Out-Null
    $settings = @{ schemaVersion = 1; values = @{ 'modules/locks/onlyUnder' = (Join-Path $root 'programs'); 'safety/hotkey' = 'Ctrl+Alt+Shift+F8' } }
    [IO.File]::WriteAllText("$user\settings.json", ($settings | ConvertTo-Json))
    Start-App 'first'
    $runtime = (Get-Own | Where-Object Name -eq 'ADHDWindows').Modules | Where-Object ModuleName -eq 'coreclr.dll'
    Check 'используется своя среда .NET' ($runtime.FileName.StartsWith($dir))
    Check 'сторож работает' (@(Get-Own | Where-Object Name -eq 'ADHDWindows.Watchdog').Count -eq 1)
    Check 'мост зарегистрирован' (@(Get-HostValues | Where-Object { $_.Value.StartsWith($dir) }).Count -eq 5)

    Write-Output 'Обновление поверх запущенной программы'
    Set-Content "$dir\old-file.txt" 'x'
    Add-Content "$dir\installed-files.txt" 'old-file.txt' -Encoding UTF8
    Check 'обновление прошло' ((Invoke-Exe $setup (@('--silent') + $extra + $(if ($Real) { @() } else { @("--dir=$dir") }))) -eq 0)
    Check 'программа закрыта' (@(Get-Own).Count -eq 0)
    $log = Get-ChildItem "$user\logs" -Filter *.log | Where-Object Name -notlike 'watchdog*' | Get-Content -Encoding UTF8
    Check 'закрылась сама, без принудительного завершения' ([bool]($log -match 'Ядро остановлено'))
    Check 'тестовое изменение снято' (-not (Test-Path $probe) -or (Get-Item $probe).Property -notcontains 'first')
    Check 'лишний файл прошлой версии удалён' (-not (Test-Path "$dir\old-file.txt"))
    Check 'модуль пользователя остался' (Test-Path "$dir\modules\ADHDWindows.Modules.Sample")

    Write-Output 'Удаление после сбоя'
    Start-App 'second'
    # Сторож завершается первым, но программа тут же запускает нового: поэтому оба завершаются до отката.
    Get-Own | Stop-Process -Force
    Start-Sleep -Milliseconds 500
    Get-Own | Stop-Process -Force
    $pending = (Test-Path $probe) -and (Get-Item $probe).Property -contains 'second'
    Write-Output "  после сбоя изменение Windows осталось: $pending"
    Check 'удаление запустилось' ((Invoke-Exe "$dir\Uninstall.exe" (@('--silent') + $extra)) -eq 0)
    Check 'запись в списке приложений удалена' (Wait-Until { -not (Test-Path $uninstallKey) -and -not (Test-Path "$dir\Uninstall.exe") } 40)
    if (-not $Real) { Check 'тестовое изменение откачено' (-not (Test-Path $probe) -or (Get-Item $probe).Property -notcontains 'second') }
    Check 'автозапуска нет' (-not (Get-ItemProperty $runKey -ErrorAction SilentlyContinue).ADHDWindows)
    Check 'ярлыков нет' (-not (Test-Path "$startMenu\ADHDWindows.lnk") -and -not (Test-Path "$desktop\ADHDWindows.lnk"))
    if ($Real) { Check 'записей моста нет' (@(Get-HostValues | Where-Object { $_.Value.StartsWith($dir) }).Count -eq 0) }
    Start-Sleep -Seconds 1
    $left = @(Get-ChildItem $dir -Recurse -File -ErrorAction SilentlyContinue | Where-Object FullName -notlike '*\ADHDWindows.Modules.Sample\*')
    Check 'из файлов остался только модуль пользователя' ($left.Count -eq 0 -and (Test-Path "$dir\modules\ADHDWindows.Modules.Sample"))
    Check 'сохранение осталось' (Test-Path "$user\save.json")
    Check 'временная копия удаления стёрта' (Wait-Until { -not (Get-ChildItem ([IO.Path]::GetTempPath()) -Directory -Filter 'ADHDWindows-uninstall-*') } 15)
}
finally {
    Get-Own | Stop-Process -Force -ErrorAction SilentlyContinue
    foreach ($entry in Get-HostValues) { if ($entry.Value.StartsWith($dir)) { Remove-Item $entry.Path } }
    foreach ($entry in $hosts) { New-Item $entry.Path -Force | Out-Null; Set-Item $entry.Path $entry.Value }
    if (Test-Path $probe) { foreach ($token in 'first', 'second') { Remove-ItemProperty $probe $token -ErrorAction SilentlyContinue } }
    if (Test-Path 'HKCU:\Software\ADHDWindowsSetupCheck') { Remove-Item 'HKCU:\Software\ADHDWindowsSetupCheck' -Recurse }
    if (Test-Path $root) { Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue }
}

Write-Output $(if ($script:failed) { "Не прошло проверок: $script:failed" } else { 'Все проверки прошли' })
exit $script:failed
