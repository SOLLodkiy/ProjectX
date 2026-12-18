# Собирает установщик: artifacts\installer\ADHDWindows-Setup.exe.
# Запуск: powershell -ExecutionPolicy Bypass -File tools\build-installer.ps1
param([string]$Output = '')

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not $Output) { $Output = Join-Path $root 'artifacts\installer' }
$work = Join-Path $root 'artifacts\installer-work'
$app = Join-Path $work 'app'
$appBin = Join-Path $root 'src\ADHDWindows.App\bin\Release\net10.0-windows'

function Invoke-Dotnet {
    & dotnet @args --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args -join ' '): код $LASTEXITCODE" }
}

# Папки сборки создаёт только этот скрипт.
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory -Force $app, $Output | Out-Null

# Модули раскладывает обычная сборка. Старая раскладка могла остаться от переименованных модулей.
foreach ($name in 'modules', 'watchdog', 'browser-host') {
    $old = Join-Path $appBin $name
    if (Test-Path $old) { Remove-Item $old -Recurse -Force }
}
Invoke-Dotnet build (Join-Path $root 'src\ADHDWindows.App') -c Release
Invoke-Dotnet publish (Join-Path $root 'src\ADHDWindows.App') -c Release --no-build -o $app
Invoke-Dotnet publish (Join-Path $root 'src\ADHDWindows.Watchdog') -c Release --no-build -o (Join-Path $app 'watchdog')
Invoke-Dotnet publish (Join-Path $root 'src\ADHDWindows.BrowserHost') -c Release --no-build -o (Join-Path $app 'browser-host')

# Тестовый модуль нужен только разработчику.
$modules = New-Item -ItemType Directory -Force (Join-Path $app 'modules')
Get-ChildItem (Join-Path $appBin 'modules') -Directory |
    Where-Object { $_.Name -ne 'ADHDWindows.Modules.Sample' } |
    ForEach-Object { Copy-Item $_.FullName $modules.FullName -Recurse }

# Своя среда .NET: программе не нужна установленная. Её находят все три exe через AppHostRelativeDotNet.
$dotnet = Split-Path (Get-Command dotnet).Source -Parent
$version = Get-ChildItem (Join-Path $dotnet 'shared\Microsoft.WindowsDesktop.App') -Directory |
    Where-Object { $_.Name -match '^10\.0\.\d+$' -and (Test-Path (Join-Path $dotnet "shared\Microsoft.NETCore.App\$($_.Name)")) } |
    Sort-Object { [version]$_.Name } | Select-Object -Last 1 -ExpandProperty Name
if (-not $version) { throw 'Не найдена среда .NET 10 для рабочего стола.' }
foreach ($part in "host\fxr\$version", "shared\Microsoft.NETCore.App\$version", "shared\Microsoft.WindowsDesktop.App\$version") {
    $target = Join-Path $app "dotnet\$part"
    New-Item -ItemType Directory -Force (Split-Path $target -Parent) | Out-Null
    Copy-Item (Join-Path $dotnet $part) $target -Recurse
}
Copy-Item (Join-Path $dotnet 'LICENSE.txt'), (Join-Path $dotnet 'ThirdPartyNotices.txt') (Join-Path $app 'dotnet')
Get-ChildItem $app -Recurse -Filter *.pdb | Remove-Item

# Установщик без архива программы — это файл удаления, он кладётся внутрь архива.
$setup = Join-Path $root 'src\ADHDWindows.Setup'
$stub = Join-Path $work 'stub'
Invoke-Dotnet build $setup -c Release -o $stub
Copy-Item (Join-Path $stub 'ADHDWindows.Setup.exe') (Join-Path $app 'Uninstall.exe')

Add-Type -AssemblyName System.IO.Compression.FileSystem
$payload = Join-Path $work 'payload.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($app, $payload, 'Optimal', $false, [Text.Encoding]::UTF8)

$full = Join-Path $work 'full'
Invoke-Dotnet build $setup -c Release -o $full "-p:SetupPayload=$payload"
$result = Join-Path $Output 'ADHDWindows-Setup.exe'
Copy-Item (Join-Path $full 'ADHDWindows.Setup.exe') $result -Force

$size = [math]::Round((Get-Item $result).Length / 1MB, 1)
$unpacked = [math]::Round((Get-ChildItem $app -Recurse -File | Measure-Object Length -Sum).Sum / 1MB, 1)
Write-Output "Готово: $result, $size МБ, после установки $unpacked МБ, среда .NET $version"
