#Requires -RunAsAdministrator
<#
  Собирает Гаргантюа и ставит в C:\Program Files\Gargantua.

  .\tools\install.ps1            собрать, поставить или обновить
  .\tools\install.ps1 -Remove    убрать программу, ярлыки и автозапуск; записи полётов и настройки остаются
#>
param([switch]$Remove)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\Deployment.ps1"
if (-not [Environment]::Is64BitProcess) { throw 'Запустите установку из 64-разрядного PowerShell.' }
$root = Split-Path $PSScriptRoot
$target = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'Gargantua'
$exe = Join-Path $target 'Gargantua.exe'
$state = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Gargantua'
$links = @(
    Join-Path ([Environment]::GetFolderPath('Desktop')) 'Тул· Гаргантюа.lnk'
    Join-Path ([Environment]::GetFolderPath('Programs')) 'Гаргантюа.lnk'
)

function Stop-Gargantua {
    $running = @(Get-Process Gargantua -ErrorAction SilentlyContinue)
    if (-not $running.Count) { return }
    if (($running | Where-Object { $_.Path -ne $exe -or $_.SessionId -ne (Get-Process -Id $PID).SessionId }) -or
        -not (Test-InstallPath $target -Directory) -or -not (Test-GargantuaFile $exe)) {
        throw 'Открыт другой экземпляр Гаргантюа. Закройте его перед продолжением.'
    }
    & $exe --quit
    # Квазар перед выходом возвращает всё на место, поэтому ждём, а не убиваем.
    for ($i = 0; $i -lt 60; $i++) {
        if (-not (Get-Process Gargantua -ErrorAction SilentlyContinue)) { return }
        Start-Sleep -Milliseconds 250
    }
    throw 'Гаргантюа ещё работает. Закройте её через значок у часов и повторите.'
}

function Enter-GargantuaMaintenance {
    Stop-Gargantua
    $created = $false
    $handle = [System.Threading.EventWaitHandle]::new($false, [System.Threading.EventResetMode]::ManualReset,
        'Global\Gargantua-Owner', [ref]$created)
    if (-not $created) {
        $handle.Dispose()
        throw 'Гаргантюа снова запущена или уже идёт установка.'
    }
    return $handle
}

if ($Remove) {
    $owner = Enter-GargantuaMaintenance
    try {
        $scheduler = New-Object -ComObject 'Schedule.Service'
        $scheduler.Connect()
        Remove-GargantuaFiles $state $target $links ($scheduler.GetFolder('\'))
    } finally { $owner.Dispose() }
    Write-Host "Удалено. Записи полётов и настройки остались в $state"
    return
}

Push-Location (Join-Path $root 'ui')
try {
    Install-UiPackages
    Invoke-Step 'Собираю интерфейс' { cmd /d /c 'npm run build' }
}
finally { Pop-Location }

$out = Join-Path (Join-Path $root 'src\Gargantua\bin') "publish-$([guid]::NewGuid().ToString('N'))"
try {
    Invoke-Step 'Собираю программу' { dotnet publish (Join-Path $root 'src\Gargantua') -c Release -o $out --nologo }
    $owner = Enter-GargantuaMaintenance
    try { Install-GargantuaFiles $out $target $links }
    finally { $owner.Dispose() }
} finally {
    if (Test-InstallPath $out -Directory) { Remove-Item -LiteralPath $out -Recurse }
}
Write-Host "Готово: $exe"
