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

# Журнал транзакции переживает падение процесса. Каждая строка: прежний путь и имя резервной копии.
# При следующем запуске прежние имена возвращаются на место: новая копия удаляется, резервная — занимает путь.
function Restore-GargantuaTransaction([string]$journal) {
    if (-not [IO.File]::Exists($journal)) { return }
    $lines = [IO.File]::ReadAllLines($journal)
    [IO.File]::Delete($journal)
    foreach ($line in $lines) {
        $path, $backup = $line.Split("`t")
        if (-not [IO.File]::Exists($backup)) { continue }
        if ([IO.File]::Exists($path)) { [IO.File]::Delete($path) }
        [IO.File]::Move($backup, $path)
    }
}

# Все новые файлы и резервные копии лежат рядом с местом назначения, даже если ярлыки на другом томе.
# При отказе вернём прежние имена в обратном порядке. Не удаляем резервную копию, если откат не удался.
function Set-GargantuaFiles($items, [scriptblock]$after, [string]$journal) {
    if ($journal) { Restore-GargantuaTransaction $journal }
    $moved = @()
    $placed = @()
    try {
        foreach ($item in $items) {
            if ($item.Exists) {
                $item.Backup = $item.Path + '.' + [guid]::NewGuid().ToString('N') + '.bak'
                [IO.File]::Move($item.Path, $item.Backup)
                $moved = @($item) + $moved
                # Строка пишется сразу после переноса: при обрыве восстановления точное имя копии известно на диске.
                if ($journal) { [IO.File]::AppendAllText($journal, "$($item.Path)`t$($item.Backup)`r`n") }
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
        if ($journal) { try { [IO.File]::Delete($journal) } catch { Write-Warning $_.Exception.Message } }
        throw
    }
    foreach ($item in $moved) { [IO.File]::Delete($item.Backup) }
    if ($journal) { [IO.File]::Delete($journal) }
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
        Set-GargantuaFiles $items $null (Join-Path $target '.gargantua-txn.json')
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

# Проверяем тип по тому же дескриптору, который запрещает переименование до конца чтения.
function Open-GargantuaDirectory([string]$path) {
    if (-not ('Gargantua.DeploymentDirectoryChain' -as [type])) {
        Add-Type -ErrorAction Stop -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Gargantua {
    public sealed class DeploymentDirectoryChain : IDisposable {
        readonly Stack<SafeFileHandle> pins = new Stack<SafeFileHandle>();
        public bool Exists { get; private set; }

        public void Dispose() {
            while (pins.Count != 0) pins.Pop().Dispose();
        }

        public static DeploymentDirectoryChain Open(string path) {
            string root = Path.GetPathRoot(path);
            if (root == null || root.Length != 3 || root[1] != ':' || root[2] != '\\' ||
                !String.Equals(path, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Ожидался полный локальный путь.");
            var chain = new DeploymentDirectoryChain();
            try {
                chain.pins.Push(Pin(root, false));
                string current = root;
                foreach (string part in path.Substring(root.Length).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries)) {
                    current = Path.Combine(current, part);
                    var handle = Pin(current, true);
                    if (handle == null) return chain;
                    chain.pins.Push(handle);
                }
                chain.Exists = true;
                return chain;
            } catch { chain.Dispose(); throw; }
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct Info {
            public FileAttributes Attributes;
            public long Created, Accessed, Written;
            public uint Volume, High, Low, Links, IdHigh, IdLow;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string path, uint access, FileShare share,
            IntPtr security, FileMode mode, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle handle, out Info info);

        static SafeFileHandle Pin(string path, bool parentPinned) {
            const uint listAndReadAttributes = 0x81, backupSemantics = 0x02000000, openReparsePoint = 0x00200000;
            var h = CreateFile(path, listAndReadAttributes, FileShare.Read, IntPtr.Zero,
                FileMode.Open, backupSemantics | openReparsePoint, IntPtr.Zero);
            if (h.IsInvalid) {
                int error = Marshal.GetLastWin32Error();
                h.Dispose();
                if (parentPinned && error == 2) return null;
                throw new Win32Exception(error);
            }
            try {
                Info info;
                if (!GetFileInformationByHandle(h, out info)) throw new Win32Exception(Marshal.GetLastWin32Error());
                if ((info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                    throw new IOException("Ожидалась обычная папка без перехода.");
                return h;
            } catch { h.Dispose(); throw; }
        }
    }
}
'@
    }
    return [Gargantua.DeploymentDirectoryChain]::Open($path)
}

function Remove-GargantuaFiles([string]$state, [string]$target, [string[]]$links, $tasks) {
    $statePin = Open-GargantuaDirectory $state
    try {
        if ($statePin.Exists) {
            $records = [IO.Path]::Combine($state, 'quarantine')
            $recordsPin = Open-GargantuaDirectory $records
            try {
                if ($recordsPin.Exists -and [IO.Directory]::GetFileSystemEntries($records).Length) {
                    throw 'В карантине остались описи. Проверьте раздел «Излучение» и верните нужные файлы перед удалением программы.'
                }
                foreach ($journal in 'quasar.json', 'quasar.json.new', 'quasar.json.new.new') {
                    if (Test-InstallPath (Join-Path $state $journal)) { throw 'Остался журнал квазара. Запустите программу и дождитесь возврата настроек.' }
                }
            } finally { $recordsPin.Dispose() }
        }
    } finally { $statePin.Dispose() }
    foreach ($vault in Get-GargantuaVaults) {
        $vaultPin = Open-GargantuaDirectory $vault
        try {
            if ($vaultPin.Exists -and [IO.Directory]::GetFileSystemEntries($vault).Length) {
                throw 'Хранилище карантина не пусто. Сохраните уцелевшие данные и копии описей перед удалением программы.'
            }
        } finally { $vaultPin.Dispose() }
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
    Set-GargantuaFiles $items { Remove-GargantuaTask $tasks $exe } (Join-Path $target '.gargantua-txn.json')
    if ($exists -and -not [IO.Directory]::GetFileSystemEntries($target).Length) { [IO.Directory]::Delete($target) }
}
