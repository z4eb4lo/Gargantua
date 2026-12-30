<#
  Проверяет установку и откат на временных файлах и настоящих ярлыках.
  Планировщик заменён объектом в памяти. Сначала соберите хост в Debug или передайте -Published.
#>
param([string]$Published = "$PSScriptRoot\..\src\Gargantua\bin\Debug\net10.0-windows\win-x64",
      [switch]$LegacyDirectoryOnly)

$ErrorActionPreference = 'Stop'
if ($LegacyDirectoryOnly) {
    [Console]::OutputEncoding = [Text.Encoding]::UTF8
    # Прежний Open возвращал дескриптор без свойства Exists.
    Add-Type -TypeDefinition @'
using Microsoft.Win32.SafeHandles;
namespace Gargantua {
    public static class DeploymentDirectory {
        public static SafeFileHandle Open(string path) {
            return new SafeFileHandle(System.IntPtr.Zero, false);
        }
    }
}
'@
}
. "$PSScriptRoot\Deployment.ps1"
$names = 'Gargantua.exe', 'WebView2Loader.dll'
foreach ($name in $names) { if (-not [IO.File]::Exists("$Published\$name")) { throw "Нужен файл $Published\$name" } }
$shell = New-Object -ComObject WScript.Shell
$root = Join-Path ([IO.Path]::GetTempPath()) "opencode\gargantua-check-$([guid]::NewGuid().ToString('N'))"
$passed = 0
$problems = @()

function Assert([bool]$ok, [string]$why) { if (-not $ok) { throw $why } }
function Refuses([scriptblock]$action) {
    try { & $action } catch { return }
    throw 'Вместо отказа операция завершилась успешно'
}
function Setup { Install-GargantuaFiles $source $target $links }
function Get-GargantuaVaults { "$base\`$Gargantua" }
function Uninstall { Remove-GargantuaFiles $state $target $links $tasks }
function Fingerprint {
    foreach ($path in @($exe, $loader) + $links) { (Get-FileHash -LiteralPath $path -ErrorAction Stop).Hash }
}
function Unchanged { Assert (((Fingerprint) -join ',') -eq $before) 'Изменилась установленная версия' }
function AnotherBuild {
    foreach ($name in $names) { [IO.File]::AppendAllText("$source\$name", 'second build') }
}

function Check([string]$title, [scriptblock]$action) {
    $base = Join-Path $root ([guid]::NewGuid().ToString('N'))
    $target = "$base\Папка программы"
    $source = "$base\Сборка"
    $state = "$base\Состояние"
    $exe = "$target\Gargantua.exe"
    $loader = "$target\WebView2Loader.dll"
    $links = "$base\Тул· Гаргантюа.lnk", "$base\Гаргантюа.lnk"
    $tasks = [pscustomobject]@{ Current = $null; Refuse = $false; ErrorOnRead = $false }
    $tasks | Add-Member ScriptMethod GetTask {
        param($name)
        if ($this.ErrorOnRead) { throw 'Планировщик недоступен' }
        if ($name -eq 'Gargantua') { return $this.Current }
    }
    $tasks | Add-Member ScriptMethod DeleteTask {
        param($name, $flags)
        if ($this.Refuse) { throw 'Доступ запрещён' }
        if ($name -eq 'Gargantua' -and $flags -eq 0) { $this.Current = $null }
    }
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $ours = [pscustomobject]@{ Xml = "<Task><Triggers><LogonTrigger><UserId>$sid</UserId></LogonTrigger></Triggers><Principals><Principal><UserId>$sid</UserId></Principal></Principals><Actions><Exec><Command>$exe</Command><Arguments>--tray</Arguments></Exec></Actions></Task>" }
    try {
        [void][IO.Directory]::CreateDirectory($source)
        [void][IO.Directory]::CreateDirectory("$state\quarantine")
        foreach ($name in $names) { [IO.File]::Copy("$Published\$name", "$source\$name") }
        [IO.File]::WriteAllText("$state\settings.json", 'settings')
        Setup
        $before = (Fingerprint) -join ','
        & $action
        Assert ([IO.File]::ReadAllText("$state\settings.json") -eq 'settings') 'Потеряны настройки'
        $script:passed++
    } catch { $script:problems += "${title}: $($_.Exception.Message) (строка $($_.InvocationInfo.ScriptLineNumber))" }
    finally { if ([IO.Directory]::Exists($base)) { [IO.Directory]::Delete($base, $true) } }
}

try {
    if ($LegacyDirectoryOnly -or ('Gargantua.DeploymentDirectory' -as [type])) {
        foreach ($case in @(
            @{ Name = 'опись'; File = 'Состояние\quarantine\record.json'; Reason = 'В карантине остались описи.*' }
            @{ Name = 'журнал'; File = 'Состояние\quasar.json'; Reason = 'Остался журнал квазара.*' }
            @{ Name = 'хранилище'; File = '$Gargantua\item'; Reason = 'Хранилище карантина не пусто.*' }
        )) {
            Check "Старый тип: $($case.Name)" {
                [void][IO.Directory]::CreateDirectory((Get-GargantuaVaults))
                $sample = Join-Path $base $case.File
                [IO.File]::WriteAllText($sample, 'keep')
                $tasks.Current = $ours
                $reason = $null
                try { Uninstall } catch { $reason = $_.Exception.Message }
                Assert ($null -ne $reason) 'Удаление разрешено'
                Assert ($reason -like $case.Reason) "Неожиданный отказ: $reason"
                Unchanged
                Assert ($tasks.Current -eq $ours) 'Изменена задача'
                Assert ([IO.File]::ReadAllText($sample) -eq 'keep') 'Изменён образец'
            }
        }
        if ($LegacyDirectoryOnly) {
            "Старый тип: успешно $passed, ошибок $($problems.Count)"
            if ($problems.Count) { $problems; throw 'Ошибка после обновления' }
            return
        }
    } else {
        & "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -File $PSCommandPath -Published $Published -LegacyDirectoryOnly
        if ($LASTEXITCODE) { throw 'Ошибка проверки со старым типом' }
    }
    Check 'Установка и удаление' {
        Assert (@(Get-ChildItem -LiteralPath $target -Force).Count -eq 2) 'В папке программы лишние файлы'
        foreach ($link in $links) {
            $s = $shell.CreateShortcut($link)
            Assert ($s.TargetPath -eq $exe -and $s.WorkingDirectory -eq $target -and -not $s.Arguments) 'Неверный ярлык'
        }
        $tasks.Current = $ours
        Uninstall
        Assert (-not $tasks.Current -and -not (Test-Path -LiteralPath $target)) 'Остались программа или задача'
        foreach ($link in $links) { Assert (-not (Test-Path -LiteralPath $link)) 'Остался ярлык' }
    }
    Check 'Обновление двух файлов' {
        AnotherBuild
        Setup
        foreach ($name in $names) { Assert ((Get-FileHash "$target\$name").Hash -eq (Get-FileHash "$source\$name").Hash) 'Старая сборка' }
        Assert (@(Get-ChildItem -LiteralPath $target -Force).Count -eq 2) 'Осталась временная копия'
    }
    foreach ($what in 'loader', 'link') {
        Check "Занят $what" {
            AnotherBuild
            $busy = if ($what -eq 'loader') { $loader } else { $links[1] }
            $lock = [IO.File]::Open($busy, 'Open', 'Read', 'Read')
            try { Refuses { Setup } } finally { $lock.Dispose() }
            Unchanged
            Assert (@(Get-ChildItem -LiteralPath $target -Force).Count -eq 2) 'После отката остались файлы'
        }
    }
    Check 'Неполная сборка' {
        AnotherBuild
        [IO.File]::Delete("$source\WebView2Loader.dll")
        Refuses { Setup }
        Unchanged
    }
    Check 'Карантин с незавершённой описью' {
        $path = "$state\quarantine\batch.json.new"
        [IO.File]::WriteAllText($path, 'pending')
        [IO.File]::SetAttributes($path, 'Hidden')
        Refuses { Uninstall }
        Unchanged
    }
    Check 'Не читается каталог описей' {
        [IO.Directory]::Delete("$state\quarantine")
        [IO.File]::WriteAllText("$state\quarantine", 'wrong type')
        Refuses { Uninstall }
        Unchanged
    }
    Check 'Остался журнал отката' {
        [IO.File]::WriteAllText("$state\quasar.json", 'pending')
        Refuses { Uninstall }
        Unchanged
    }
    Check 'Прервано уточнение журнала отката второй ступени' {
        [IO.File]::WriteAllText("$state\quasar.json.new.new", 'pending')
        Refuses { Uninstall }
        Unchanged
    }
    Check 'Папка карантина заменена переходом' {
        $jump = "$state\quarantine"
        [IO.Directory]::Delete($jump)
        [void][IO.Directory]::CreateDirectory("$state\другая")
        [void](New-Item -ItemType Junction -Path $jump -Target "$state\другая")
        try {
            Refuses { Uninstall }
            Unchanged
        } finally { [IO.Directory]::Delete($jump) }
    }
    foreach ($where in 'state', 'vault') {
        foreach ($kind in 'junction', 'file') {
            Check "Недоступный предок $where ($kind)" {
                $tasks.Current = $ours
                $parent = "$base\prefix"
                $part = "$parent\part"
                [void][IO.Directory]::CreateDirectory($parent)
                [void][IO.Directory]::CreateDirectory("$base\empty")
                if ($where -eq 'state') { $state = "$part\state" }
                else { function Get-GargantuaVaults { "$part\vault" } }
                if ($kind -eq 'junction') {
                    [void](New-Item -ItemType Junction -Path $part -Target "$base\empty")
                } else { [IO.File]::WriteAllText($part, 'keep') }
                try {
                    Refuses { Uninstall }
                    Unchanged
                    Assert ($tasks.Current -eq $ours) 'Изменилась задача'
                    Assert (-not [IO.Directory]::GetFileSystemEntries("$base\empty").Length) 'Изменилась цель перехода'
                    if ($kind -eq 'file') { Assert ([IO.File]::ReadAllText($part) -eq 'keep') 'Изменился файл' }
                } finally {
                    if ($kind -eq 'junction') { [IO.Directory]::Delete($part) }
                    else { [IO.File]::Delete($part) }
                }
                [IO.Directory]::Move($parent, "$base\released")
                Uninstall
                Assert (-not $tasks.Current -and -not [IO.Directory]::Exists($target)) 'Отказ без предка'
                foreach ($link in $links) { Assert (-not [IO.File]::Exists($link)) 'Остался ярлык' }
                Assert (-not [IO.Directory]::Exists($parent)) 'Создан отсутствующий предок'
            }
        }
    }
    Check 'Без папки карантина' {
        [IO.Directory]::Delete("$state\quarantine")
        Uninstall
        Assert (-not (Test-Path -LiteralPath $target)) 'Нельзя удалить без карантина'
    }
    Check 'Без папки состояния и с пустым хранилищем' {
        [void][IO.Directory]::CreateDirectory((Get-GargantuaVaults))
        [IO.Directory]::Move($state, "$base\saved")
        try {
            Uninstall
            Assert (-not (Test-Path -LiteralPath $target)) 'Нельзя удалить без состояния'
        } finally { [IO.Directory]::Move("$base\saved", $state) }
    }
    foreach ($missing in 'state', 'quarantine') {
        Check "Скрытые остатки без $missing" {
            $vault = Get-GargantuaVaults
            [void][IO.Directory]::CreateDirectory("$vault\batch\000")
            [IO.File]::SetAttributes("$vault\batch", 'Hidden')
            [IO.File]::WriteAllText("$vault\batch\000\000", 'saved')
            $tasks.Current = $ours
            $folder = if ($missing -eq 'state') { $state } else { "$state\quarantine" }
            [IO.Directory]::Move($folder, "$base\saved")
            try {
                Refuses { Uninstall }
                Unchanged
                Assert ($tasks.Current -eq $ours) 'Изменилась задача'
                Assert ([IO.File]::ReadAllText("$vault\batch\000\000") -eq 'saved') 'Потеряны данные'
            } finally { [IO.Directory]::Move("$base\saved", $folder) }
        }
    }
    Check 'Корень закреплён при перечислении и освобождён после отказа' {
        $vault = Get-GargantuaVaults
        [void][IO.Directory]::CreateDirectory($vault)
        [IO.File]::WriteAllText("$vault\saved", 'saved')
        $tasks.Current = $ours
        $probe = @{ Blocked = $false; Moved = $false }
        function Try-Rename([string]$folder) {
            try {
                [IO.Directory]::Move($folder, "$base\moved")
                $probe.Moved = $true
                [IO.Directory]::Move("$base\moved", $folder)
            } catch [IO.IOException], [UnauthorizedAccessException] { $probe.Blocked = $true }
            return $folder
        }
        # Попытка переименования в момент вычисления аргумента настоящего перечисления.
        $body = ${function:Remove-GargantuaFiles}.ToString().Replace('GetFileSystemEntries($vault)', 'GetFileSystemEntries((Try-Rename $vault))')
        $instrumented = [scriptblock]::Create($body)
        Refuses { & $instrumented $state $target $links $tasks }
        Assert (-not $probe.Moved) 'Корень удалось переименовать перед чтением'
        Assert $probe.Blocked 'Проверка переименования не сработала'
        [IO.Directory]::Move($vault, "$base\moved")
        Assert ([IO.File]::ReadAllText("$base\moved\saved") -eq 'saved') 'Потеряны данные'
        Assert ($tasks.Current -eq $ours) 'Изменилась задача'
        Unchanged
    }
    Check 'Запрет чтения хранилища не равен отсутствию' {
        $folder = [IO.Directory]::CreateDirectory((Get-GargantuaVaults))
        $rights = $folder.GetAccessControl()
        $user = [Security.Principal.WindowsIdentity]::GetCurrent().User
        $deny = [Security.AccessControl.FileSystemAccessRule]::new($user, 'ListDirectory', 'Deny')
        $rights.AddAccessRule($deny)
        $tasks.Current = $ours
        try {
            $folder.SetAccessControl($rights)
            Refuses { Uninstall }
            Unchanged
            Assert ($tasks.Current -eq $ours) 'Изменилась задача'
        } finally {
            $rights.RemoveAccessRuleSpecific($deny)
            $folder.SetAccessControl($rights)
        }
        Uninstall
        Assert (-not $tasks.Current) 'После возврата прав удаление не завершилось'
    }
    Check 'Переход вместо хранилища' {
        $vault = Get-GargantuaVaults
        [void][IO.Directory]::CreateDirectory("$base\empty")
        [void](New-Item -ItemType Junction -Path $vault -Target "$base\empty")
        try {
            Refuses { Uninstall }
            Unchanged
            Assert ([IO.Directory]::Exists("$base\empty")) 'Потеряна цель перехода'
        } finally { [IO.Directory]::Delete($vault) }
    }
    Check 'Планировщик не отвечает' {
        $tasks.ErrorOnRead = $true
        Refuses { Uninstall }
        Unchanged
    }
    Check 'Планировщик отказал в удалении' {
        $tasks.Current = $ours
        $tasks.Refuse = $true
        Refuses { Uninstall }
        Unchanged
    }
    Check 'Чужая задача' {
        $tasks.Current = [pscustomobject]@{ Xml = $ours.Xml.Replace('--tray', '--other') }
        Uninstall
        Assert ($null -ne $tasks.Current) 'Чужая задача удалена'
    }
    Check 'Другие файлы в папке установки' {
        [IO.File]::WriteAllText("$target\чужой.txt", 'mine')
        Uninstall
        Assert ([IO.File]::ReadAllText("$target\чужой.txt") -eq 'mine') 'Чужой файл удалён'
        Assert (-not (Test-Path -LiteralPath $exe) -and -not (Test-Path -LiteralPath $loader)) 'Сама программа не удалена'
    }
    Check 'Другой ярлык с тем же именем' {
        $s = $shell.CreateShortcut($links[1])
        $s.TargetPath = "$source\Gargantua.exe"
        $s.Save()
        $hash = (Get-FileHash -LiteralPath $links[1]).Hash
        Refuses { Setup }
        Uninstall
        Assert ((Get-FileHash -LiteralPath $links[1]).Hash -eq $hash) 'Чужой ярлык изменён'
    }
    Check 'Подменённый исполняемый файл' {
        [IO.File]::WriteAllText($exe, 'other')
        Refuses { Setup }
        Refuses { Uninstall }
        Assert ([IO.File]::ReadAllText($exe) -eq 'other') 'Чужая программа изменена'
    }
    Check 'Занятый файл при удалении' {
        $tasks.Current = $ours
        $lock = [IO.File]::Open($loader, 'Open', 'Read', 'Read')
        try { Refuses { Uninstall } } finally { $lock.Dispose() }
        Unchanged
        Assert ($null -ne $tasks.Current) 'Задача удалена до готовности файлов'
    }
    Check 'Зависимости в существующем node_modules' {
        $ui = "$base\ui"
        [void][IO.Directory]::CreateDirectory("$ui\node_modules\old")
        [IO.File]::WriteAllText("$ui\package.json", '{"name":"example","version":"1.0.0","private":true}')
        [IO.File]::WriteAllText("$ui\package-lock.json", '{"name":"example","version":"1.0.0","lockfileVersion":3,"packages":{"":{"name":"example","version":"1.0.0"}}}')
        Push-Location $ui
        try {
            Install-UiPackages
            Assert (-not (Test-Path -LiteralPath "$ui\node_modules\old")) 'Остались пакеты из старого lockfile'
            [void][IO.Directory]::CreateDirectory("$ui\node_modules\.bin")
            [IO.File]::WriteAllText("$ui\node_modules\.bin\vite.cmd", '')
            [IO.File]::WriteAllText("$ui\node_modules\marker", 'current')
            Install-UiPackages
            Assert (Test-Path -LiteralPath "$ui\node_modules\marker") 'Пакеты заменены без изменения входных файлов'
            [IO.File]::AppendAllText("$ui\package-lock.json", "`n")
            Install-UiPackages
            Assert (-not (Test-Path -LiteralPath "$ui\node_modules\marker")) 'Изменение lockfile не замечено'
        } finally { Pop-Location }
    }
    Check 'Коды возврата команд сборки' {
        Invoke-Step 'Успешная команда' { cmd /d /c 'exit /b 0' }
        Refuses { Invoke-Step 'Отказ команды' { cmd /d /c 'exit /b 7' } }
    }
} finally {
    if ([IO.Directory]::Exists($root)) { [IO.Directory]::Delete($root) }
}
"Установка: успешно $passed, ошибок $($problems.Count)"
if ($problems.Count) { $problems; throw 'Установка не прошла проверку' }
