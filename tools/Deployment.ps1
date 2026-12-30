# Операции над готовой сборкой. Отдельно от запуска с повышенными правами и поиска папок пользователя.
function Invoke-Step([string]$name, [scriptblock]$work) {
    Write-Host $name
    $ErrorActionPreference = 'Continue' # Сообщения npm и dotnet могут прийти в stderr при успешной сборке.
    $output = & $work 2>&1
    if (-not $? -or $LASTEXITCODE -ne 0) { $output | Out-Host; throw "$name не удалось" }
}

function Install-UiPackages {
    $stamp = Join-Path (Get-Location) 'node_modules\.gargantua-lock'
    $hash = ((Get-FileHash -LiteralPath 'package.json', 'package-lock.json' -ErrorAction Stop).Hash -join ':')
    if ([IO.File]::Exists($stamp) -and [IO.File]::ReadAllText($stamp) -eq $hash -and (Test-Path -LiteralPath 'node_modules\.bin\vite.cmd')) { return }
    Invoke-Step 'Ставлю пакеты интерфейса' { cmd /d /c 'npm ci --include=dev --prefer-offline --no-fund --no-audit' }
    [void][IO.Directory]::CreateDirectory((Split-Path $stamp))
    [IO.File]::WriteAllText($stamp, $hash)
}

# Отсутствие допустимо. Ошибка чтения, подмена папки файлом и переход по ссылке — нет.
function Test-InstallPath([string]$path, [switch]$Directory) {
    try { $a = [IO.File]::GetAttributes($path) }
    catch [IO.FileNotFoundException] { return $false }
    catch [IO.DirectoryNotFoundException] { return $false }
    if (($a -band [IO.FileAttributes]::ReparsePoint) -or [bool]($a -band [IO.FileAttributes]::Directory) -ne [bool]$Directory) {
        throw "Неожиданный тип файла или папки: $path"
    }
    return $true
}

function Test-GargantuaFile([string]$path) {
    if (-not (Test-InstallPath $path)) { return $false }
    $v = [Diagnostics.FileVersionInfo]::GetVersionInfo($path)
    if ([IO.Path]::GetFileName($path) -eq 'Gargantua.exe') {
        if ($v.OriginalFilename -eq 'Gargantua.dll' -and $v.ProductName -eq 'Гаргантюа') { return $true }
    } elseif ($v.OriginalFilename -eq 'WebView2Loader.dll' -and $v.CompanyName -eq 'Microsoft Corporation') { return $true }
    throw "Не могу подтвердить, что файл относится к программе: $path"
}

function Test-GargantuaLink($shell, [string]$link, [string]$exe) {
    $s = $shell.CreateShortcut($link)
    return $s.TargetPath -eq $exe -and -not $s.Arguments
}

# Все новые файлы и резервные копии лежат рядом с местом назначения, даже если ярлыки на другом томе.
# При отказе вернём прежние имена в обратном порядке. Не удаляем резервную копию, если откат не удался.
function Set-GargantuaFiles($items, [scriptblock]$after) {
    $moved = @()
    $placed = @()
    try {
        foreach ($item in $items) {
            if ($item.Exists) {
                $item.Backup = $item.Path + '.' + [guid]::NewGuid().ToString('N') + '.bak'
                [IO.File]::Move($item.Path, $item.Backup)
                $moved = @($item) + $moved
            }
        }
        foreach ($item in $items) {
            if ($item.New) {
                [IO.File]::Move($item.New, $item.Path)
                $placed = @($item) + $placed
            }
        }
        if ($after) { & $after }
    } catch {
        foreach ($item in $placed) {
            try { [IO.File]::Delete($item.Path) } catch { Write-Warning $_.Exception.Message }
        }
        foreach ($item in $moved) {
            try { [IO.File]::Move($item.Backup, $item.Path) }
            catch { Write-Warning "Не удалось восстановить $($item.Path). Сохранена копия: $($item.Backup)" }
        }
        throw
    }
    foreach ($item in $moved) { [IO.File]::Delete($item.Backup) }
}

function Install-GargantuaFiles([string]$source, [string]$target, [string[]]$links) {
    $exe = Join-Path $target 'Gargantua.exe'
    $exists = Test-InstallPath $target -Directory
    $shell = New-Object -ComObject WScript.Shell
    $items = @()
    $id = [guid]::NewGuid().ToString('N')
    try {
        if (-not $exists) { [void][IO.Directory]::CreateDirectory($target) }
        foreach ($name in 'Gargantua.exe', 'WebView2Loader.dll') {
            $from = Join-Path $source $name
            $path = Join-Path $target $name
            if (-not (Test-GargantuaFile $from)) { throw "Неполная сборка: нет $name" }
            $item = @{ Path = $path; Exists = Test-GargantuaFile $path; New = "$path.$id.new" }
            $items += $item
            [IO.File]::Copy($from, $item.New)
            if ((Get-FileHash -LiteralPath $from).Hash -ne (Get-FileHash -LiteralPath $item.New).Hash) { throw "Ошибка копирования $name" }
        }
        foreach ($link in $links) {
            $old = Test-InstallPath $link
            if ($old -and -not (Test-GargantuaLink $shell $link $exe)) { throw "Это ярлык другой программы: $link" }
            $item = @{ Path = $link; Exists = $old; New = "$link.$id.lnk" }
            $items += $item
            $s = $shell.CreateShortcut($item.New)
            $s.TargetPath = $exe
            $s.WorkingDirectory = $target
            $s.Description = 'Чёрная дыра для мусора, квазар для игр'
            $s.Save()
            if (-not (Test-GargantuaLink $shell $item.New $exe)) { throw "Не удалось создать ярлык: $link" }
        }
        Set-GargantuaFiles $items
    } finally {
        foreach ($item in $items) { [IO.File]::Delete($item.New) }
        if (-not $exists -and [IO.Directory]::Exists($target) -and -not [IO.Directory]::GetFileSystemEntries($target).Length) {
            [IO.Directory]::Delete($target)
        }
    }
}

function Remove-GargantuaTask($tasks, [string]$exe) {
    try { $task = $tasks.GetTask('Gargantua') }
    catch [IO.FileNotFoundException] { return }
    if (-not $task) { return }
    $xml = ([xml]$task.Xml).Task
    $user = [Security.Principal.WindowsIdentity]::GetCurrent()
    $ids = $user.User.Value, $user.Name
    if ($xml.Actions.ChildNodes.Count -ne 1 -or $xml.Actions.Exec.Command -ne $exe -or $xml.Actions.Exec.Arguments -ne '--tray' -or
        $xml.Triggers.ChildNodes.Count -ne 1 -or $xml.Triggers.LogonTrigger.UserId -notin $ids -or $xml.Principals.Principal.UserId -notin $ids) {
        Write-Warning 'Одноимённая задача планировщика принадлежит другой программе или пользователю. Оставляю её на месте.'
        return
    }
    $tasks.DeleteTask('Gargantua', 0)
}

function Get-GargantuaVaults {
    foreach ($drive in [IO.DriveInfo]::GetDrives()) {
        if ($drive.DriveType -eq 'Fixed' -and $drive.IsReady -and $drive.DriveFormat -eq 'NTFS') {
            [IO.Path]::Combine($drive.Name, '$Gargantua')
        }
    }
}

function Remove-GargantuaFiles([string]$state, [string]$target, [string[]]$links, $tasks) {
    if (Test-InstallPath $state -Directory) {
        $records = Join-Path $state 'quarantine'
        if ((Test-InstallPath $records -Directory) -and [IO.Directory]::GetFileSystemEntries($records).Length) {
            throw 'В карантине остались описи. Проверьте раздел «Излучение» и верните нужные файлы перед удалением программы.'
        }
        foreach ($journal in 'quasar.json', 'quasar.json.new', 'quasar.json.new.new') {
            if (Test-InstallPath (Join-Path $state $journal)) { throw 'Остался журнал квазара. Запустите программу и дождитесь возврата настроек.' }
        }
    }
    foreach ($vault in Get-GargantuaVaults) {
        if ((Test-InstallPath $vault -Directory) -and [IO.Directory]::GetFileSystemEntries($vault).Length) {
            throw 'Хранилище карантина не пусто. Сохраните уцелевшие данные и копии описей перед удалением программы.'
        }
    }
    $exe = Join-Path $target 'Gargantua.exe'
    $items = @()
    $exists = Test-InstallPath $target -Directory
    if ($exists) {
        foreach ($name in 'Gargantua.exe', 'WebView2Loader.dll') {
            $path = Join-Path $target $name
            if (Test-GargantuaFile $path) { $items += @{ Path = $path; Exists = $true } }
        }
    }
    $shell = New-Object -ComObject WScript.Shell
    foreach ($link in $links) {
        if ((Test-InstallPath $link) -and (Test-GargantuaLink $shell $link $exe)) {
            $items += @{ Path = $link; Exists = $true }
        }
    }
    Set-GargantuaFiles $items { Remove-GargantuaTask $tasks $exe }
    if ($exists -and -not [IO.Directory]::GetFileSystemEntries($target).Length) { [IO.Directory]::Delete($target) }
}
