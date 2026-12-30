#Requires -RunAsAdministrator
<#
  Собирает Гаргантюа и ставит в C:\Program Files\Gargantua.

  .\tools\install.ps1            собрать, поставить или обновить
  .\tools\install.ps1 -Remove    убрать программу, ярлыки и автозапуск; записи полётов и настройки остаются
#>
param([switch]$Remove)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$target = Join-Path $env:ProgramFiles 'Gargantua'
$exe = Join-Path $target 'Gargantua.exe'
$state = Join-Path $env:LOCALAPPDATA 'Gargantua'
$links = @(
    Join-Path ([Environment]::GetFolderPath('Desktop')) 'Тул· Гаргантюа.lnk'
    Join-Path ([Environment]::GetFolderPath('Programs')) 'Гаргантюа.lnk'
)

function Stop-Gargantua {
    if (-not (Get-Process Gargantua -ErrorAction SilentlyContinue)) { return }
    if (Test-Path $exe) { & $exe --quit }
    # Квазар перед выходом возвращает всё на место, поэтому ждём, а не убиваем.
    for ($i = 0; $i -lt 60; $i++) {
        if (-not (Get-Process Gargantua -ErrorAction SilentlyContinue)) { return }
        Start-Sleep -Milliseconds 250
    }
    throw 'Гаргантюа ещё работает. Закройте её через значок у часов и повторите.'
}

function Invoke-Step([string]$name, [scriptblock]$work) {
    Write-Host $name
    $output = & $work 2>&1
    if ($LASTEXITCODE) { $output | Out-Host; throw "$name не удалось" }
}

if ($Remove) {
    $held = @(Get-ChildItem (Join-Path $state 'quarantine') -ErrorAction SilentlyContinue).Count
    if ($held) { throw "В карантине ещё лежит находок: $held. Верните или распылите их в разделе «Излучение», потом удаляйте." }
    Stop-Gargantua
    $ErrorActionPreference = 'Continue'
    schtasks.exe /Delete /TN Gargantua /F 2>&1 | Out-Null
    $ErrorActionPreference = 'Stop'
    $links | Where-Object { Test-Path -LiteralPath $_ } | ForEach-Object { Remove-Item -LiteralPath $_ }
    if (Test-Path $target) { Remove-Item -LiteralPath $target -Recurse }
    Write-Host "Удалено. Записи полётов и настройки остались в $state"
    return
}

$ErrorActionPreference = 'Continue' # npm и dotnet пишут в поток ошибок и обычные сообщения
$out = Join-Path ([IO.Path]::GetTempPath()) 'gargantua-publish'
if (Test-Path $out) { Remove-Item -LiteralPath $out -Recurse }
Push-Location (Join-Path $root 'ui')
try {
    if (-not (Test-Path node_modules)) { Invoke-Step 'Ставлю пакеты интерфейса' { cmd /c 'npm ci --no-fund --no-audit' } }
    Invoke-Step 'Собираю интерфейс' { cmd /c 'npm run build' }
}
finally { Pop-Location }
Invoke-Step 'Собираю программу' { dotnet publish (Join-Path $root 'src\Gargantua') -c Release -o $out --nologo }
$ErrorActionPreference = 'Stop'

Stop-Gargantua
New-Item -ItemType Directory -Force $target | Out-Null
# Программа это ровно два файла. Рядом с ними publish кладёт документацию и второй экземпляр загрузчика.
'Gargantua.exe', 'WebView2Loader.dll' | ForEach-Object { Copy-Item (Join-Path $out $_) $target -Force }
Remove-Item -LiteralPath $out -Recurse

$shell = New-Object -ComObject WScript.Shell
foreach ($link in $links) {
    $s = $shell.CreateShortcut($link)
    $s.TargetPath = $exe
    $s.WorkingDirectory = $target
    $s.Description = 'Чёрная дыра для мусора, квазар для игр'
    $s.Save()
}
Write-Host "Готово: $exe"