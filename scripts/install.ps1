<#
.SYNOPSIS
    Устанавливает или обновляет однофайловый EXE MailChecker (MailChecker.exe или MailChecker-Standalone.exe) для текущего пользователя Windows.

.DESCRIPTION
    Копирует выбранный однофайловый EXE (framework-dependent MailChecker.exe или self-contained MailChecker-Standalone.exe)
    в %LocalAppData%\Programs\MailChecker\MailChecker.exe,
    оставляя пользовательские данные в %LocalAppData%\MailChecker и пароли в Windows Credential Manager без изменений.
    Перед заменой файла безопасно завершает работающий экземпляр (включая запущенный MailChecker-Standalone.exe
    или переименованную копию) через --exit.
    Если запущена старая версия без --exit или процесс не завершился, скрипт не убивает процесс
    и не перезаписывает работающий EXE — вместо этого просит закрыть приложение вручную через трей.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1 -SourceExe .\MailChecker-Standalone.exe

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1 -SourceExe .\publish\MailChecker.exe -NoLaunch
#>
[CmdletBinding()]
param(
    [string]$SourceExe,
    [string]$InstallDir,
    [switch]$NoLaunch,
    [switch]$NonInteractive,
    [ValidateRange(3, 120)]
    [int]$ExitTimeoutSeconds = 15
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$AutoStartSubKeyPath = 'Software\Microsoft\Windows\CurrentVersion\Run'
$AutoStartValueName = 'MailChecker'
$SingleInstanceMutexName = 'Local\MailChecker_WinForms_SingleInstance_Mutex'

function Get-CurrentSessionMailCheckerProcesses {
    $currentSessionId = (Get-Process -Id $PID).SessionId
    $procs = [System.Diagnostics.Process[]]@(Get-Process -Name 'MailChecker', 'MailChecker-Standalone' -ErrorAction SilentlyContinue | Where-Object {
        $_.Id -ne $PID -and $_.SessionId -eq $currentSessionId
    })
    return , $procs
}

function Test-MailCheckerMutexExists {
    $mutex = $null
    try {
        if ([System.Threading.Mutex]::TryOpenExisting($SingleInstanceMutexName, [ref]$mutex)) {
            return $true
        }
        return $false
    }
    catch [System.UnauthorizedAccessException] {
        return $true
    }
    catch {
        return $false
    }
    finally {
        if ($null -ne $mutex) {
            $mutex.Dispose()
        }
    }
}

function Format-ProcessSummary {
    param([Parameter(Mandatory = $true)][System.Diagnostics.Process[]]$Processes)

    $lines = New-Object System.Collections.Generic.List[string]
    foreach ($proc in $Processes) {
        $procPath = $null
        try {
            $procPath = $proc.Path
        }
        catch {
            $procPath = $null
        }

        if (-not [string]::IsNullOrWhiteSpace($procPath)) {
            $lines.Add("  PID $($proc.Id): $procPath")
        }
        else {
            $lines.Add("  PID $($proc.Id)")
        }
    }

    return ($lines -join [Environment]::NewLine)
}

function Invoke-GracefulExit {
    param(
        [Parameter(Mandatory = $true)][string]$ExePath,
        [Parameter(Mandatory = $true)][int]$TimeoutSeconds
    )

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $ExePath
    $psi.Arguments = '--exit'
    $psi.UseShellExecute = $false
    $psi.WorkingDirectory = [System.IO.Path]::GetDirectoryName($ExePath)

    $proc = $null
    try {
        $proc = [System.Diagnostics.Process]::Start($psi)
        if ($null -eq $proc) {
            return -1
        }

        if (-not $proc.WaitForExit($TimeoutSeconds * 1000)) {
            return 1
        }

        return [int]$proc.ExitCode
    }
    catch {
        Write-Warning "Не удалось запустить команду --exit: $($_.Exception.Message)"
        return -1
    }
    finally {
        if ($null -ne $proc) {
            $proc.Dispose()
        }
    }
}

function Wait-UntilNoMailCheckerProcesses {
    param([int]$TimeoutMilliseconds = 5000)

    $deadline = [DateTime]::UtcNow.AddMilliseconds($TimeoutMilliseconds)
    while ([DateTime]::UtcNow -lt $deadline) {
        $running = Get-CurrentSessionMailCheckerProcesses
        if ($running.Count -eq 0 -and -not (Test-MailCheckerMutexExists)) {
            return $true
        }

        Start-Sleep -Milliseconds 200
    }

    return ((Get-CurrentSessionMailCheckerProcesses).Count -eq 0 -and -not (Test-MailCheckerMutexExists))
}

function Test-CanPromptInteractively {
    if ($NonInteractive) {
        return $false
    }

    if (-not [System.Environment]::UserInteractive) {
        return $false
    }

    try {
        return (-not [System.Console]::IsInputRedirected)
    }
    catch {
        return $false
    }
}

function Test-FileExclusiveWriteAccess {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [int]$Retries = 5
    )

    for ($attempt = 0; $attempt -lt $Retries; $attempt++) {
        $stream = $null
        try {
            $stream = [System.IO.File]::Open(
                $Path,
                [System.IO.FileMode]::Open,
                [System.IO.FileAccess]::ReadWrite,
                [System.IO.FileShare]::None
            )
            return $true
        }
        catch {
            if ($attempt -lt ($Retries - 1)) {
                Start-Sleep -Milliseconds 200
            }
        }
        finally {
            if ($null -ne $stream) {
                $stream.Dispose()
            }
        }
    }

    return $false
}

function Sync-AutoStartIfAlreadyEnabled {
    param([Parameter(Mandatory = $true)][string]$TargetExePath)

    $currentValue = $null
    $readKey = $null
    try {
        $readKey = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($AutoStartSubKeyPath, $false)
        if ($null -ne $readKey) {
            $rawValue = $readKey.GetValue($AutoStartValueName)
            if ($rawValue -is [string]) {
                $currentValue = $rawValue
            }
        }
    }
    finally {
        if ($null -ne $readKey) {
            $readKey.Dispose()
        }
    }

    if ([string]::IsNullOrWhiteSpace($currentValue)) {
        return $false
    }

    $expectedCommand = "`"$TargetExePath`" --minimized"
    if ([string]::Equals($currentValue.Trim(), $expectedCommand, [System.StringComparison]::OrdinalIgnoreCase)) {
        return $false
    }

    $writeKey = $null
    try {
        $writeKey = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($AutoStartSubKeyPath, $true)
        if ($null -eq $writeKey) {
            $writeKey = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($AutoStartSubKeyPath)
        }

        if ($null -ne $writeKey) {
            $writeKey.SetValue($AutoStartValueName, $expectedCommand, [Microsoft.Win32.RegistryValueKind]::String)
            return $true
        }
    }
    finally {
        if ($null -ne $writeKey) {
            $writeKey.Dispose()
        }
    }

    return $false
}

if ([System.Environment]::OSVersion.Platform -ne [System.PlatformID]::Win32NT) {
    Write-Host 'Ошибка: этот скрипт предназначен только для Windows.' -ForegroundColor Red
    exit 1
}

if ([string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) {
    Write-Host 'Ошибка: переменная окружения LOCALAPPDATA не задана.' -ForegroundColor Red
    exit 1
}

$repoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))

if ([string]::IsNullOrWhiteSpace($SourceExe)) {
    $candidates = @(
        (Join-Path $repoRoot 'publish\MailChecker.exe'),
        (Join-Path $repoRoot 'publish\release\MailChecker.exe'),
        (Join-Path $repoRoot 'publish\framework-dependent\MailChecker.exe'),
        (Join-Path $repoRoot 'src\MailChecker.App\bin\Release\net10.0-windows\win-x64\publish\MailChecker.exe'),
        (Join-Path $repoRoot 'publish\release\MailChecker-Standalone.exe')
    )

    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            $SourceExe = $candidate
            break
        }
    }

    if ([string]::IsNullOrWhiteSpace($SourceExe)) {
        Write-Host 'Не найден собранный MailChecker.exe или MailChecker-Standalone.exe.' -ForegroundColor Red
        Write-Host 'Укажите файл через -SourceExe <путь> или опубликуйте однофайловый EXE:' -ForegroundColor Yellow
        Write-Host '  dotnet publish src/MailChecker.App/MailChecker.App.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o publish'
        exit 1
    }
}

if (-not (Test-Path -LiteralPath $SourceExe -PathType Leaf)) {
    Write-Host "Ошибка: исходный файл не найден: $SourceExe" -ForegroundColor Red
    exit 1
}

$resolvedSourceExe = (Resolve-Path -LiteralPath $SourceExe).ProviderPath
$sourceInfo = Get-Item -LiteralPath $resolvedSourceExe
if ($sourceInfo.Length -le 0 -or -not [string]::Equals($sourceInfo.Extension, '.exe', [System.StringComparison]::OrdinalIgnoreCase)) {
    Write-Host "Ошибка: указанный файл не похож на корректный EXE: $resolvedSourceExe" -ForegroundColor Red
    exit 1
}

if ([string]::IsNullOrWhiteSpace($InstallDir)) {
    $InstallDir = Join-Path $env:LOCALAPPDATA 'Programs\MailChecker'
}

$resolvedInstallDir = [System.IO.Path]::GetFullPath(
    $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($InstallDir)
)
$dataDir = [System.IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'MailChecker'))

if ([string]::Equals($resolvedInstallDir.TrimEnd('\', '/'), $dataDir.TrimEnd('\', '/'), [System.StringComparison]::OrdinalIgnoreCase)) {
    Write-Host "Ошибка: каталог программы не должен совпадать с каталогом данных ($dataDir). Используйте, например: $(Join-Path $env:LOCALAPPDATA 'Programs\MailChecker')." -ForegroundColor Red
    exit 1
}

$targetExe = Join-Path $resolvedInstallDir 'MailChecker.exe'
if ([string]::Equals($resolvedSourceExe, $targetExe, [System.StringComparison]::OrdinalIgnoreCase)) {
    Write-Host "Ошибка: исходный и целевой пути совпадают ($targetExe). Укажите собранный EXE из другой папки." -ForegroundColor Red
    exit 1
}

# 1. Безопасная остановка работающего экземпляра MailChecker (включая MailChecker-Standalone или переименованный EXE)
$running = Get-CurrentSessionMailCheckerProcesses
$mutexActive = Test-MailCheckerMutexExists
if ($running.Count -gt 0 -or $mutexActive) {
    Write-Host 'Обнаружен работающий экземпляр MailChecker. Отправка команды штатного завершения (--exit)...' -ForegroundColor Cyan
    $exitCode = Invoke-GracefulExit -ExePath $resolvedSourceExe -TimeoutSeconds $ExitTimeoutSeconds

    if ($exitCode -eq 0) {
        [void](Wait-UntilNoMailCheckerProcesses -TimeoutMilliseconds 5000)
    }

    $running = Get-CurrentSessionMailCheckerProcesses
    $mutexActive = Test-MailCheckerMutexExists
    if ($running.Count -gt 0 -or $mutexActive) {
        Write-Host ''
        if ($exitCode -eq 2) {
            Write-Host 'Запущенный экземпляр MailChecker не поддерживает --exit (вероятно, старая версия).' -ForegroundColor Yellow
        }
        elseif ($exitCode -eq 1) {
            Write-Host 'Запущенный экземпляр MailChecker не успел завершиться по команде --exit.' -ForegroundColor Yellow
        }
        else {
            Write-Host "Не удалось автоматически завершить MailChecker (код возврата --exit: $exitCode)." -ForegroundColor Yellow
        }

        if ($running.Count -gt 0) {
            Write-Host 'Работающие процессы:' -ForegroundColor Yellow
            Write-Host (Format-ProcessSummary -Processes $running)
        }
        else {
            Write-Host 'Активен одноэкземплярный мьютекс MailChecker (возможно, приложение запущено под другим именем файла).' -ForegroundColor Yellow
        }
        Write-Host 'Скрипт не завершает процесс принудительно и не перезаписывает работающий EXE.' -ForegroundColor Yellow
        Write-Host 'Закройте MailChecker вручную через значок в системном трее: правый клик -> «Выход» / «Exit».' -ForegroundColor Yellow

        if (-not (Test-CanPromptInteractively)) {
            Write-Host 'Обновление отменено без изменений. Повторите запуск скрипта после закрытия MailChecker.' -ForegroundColor Red
            exit 1
        }

        while ($true) {
            $answer = Read-Host 'После закрытия MailChecker нажмите Enter для продолжения (или введите Q для отмены)'
            if ($null -eq $answer -or $answer.Trim().Equals('q', [System.StringComparison]::OrdinalIgnoreCase)) {
                Write-Host 'Установка отменена пользователем. Существующий EXE и данные не изменены.' -ForegroundColor Yellow
                exit 1
            }

            $running = Get-CurrentSessionMailCheckerProcesses
            $mutexActive = Test-MailCheckerMutexExists
            if ($running.Count -eq 0 -and -not $mutexActive) {
                break
            }

            if ($running.Count -gt 0) {
                Write-Host 'Процесс MailChecker всё ещё работает:' -ForegroundColor Yellow
                Write-Host (Format-ProcessSummary -Processes $running)
            }
            else {
                Write-Host 'Экземпляр MailChecker всё ещё активен (мьютекс занят).' -ForegroundColor Yellow
            }
        }
    }
    else {
        Write-Host 'Работающий экземпляр MailChecker штатно завершён.' -ForegroundColor Green
    }
}

# 2. Подготовка каталога программы и проверка, что целевой EXE не занят
[System.IO.Directory]::CreateDirectory($resolvedInstallDir) | Out-Null

$runningBeforeCopy = Get-CurrentSessionMailCheckerProcesses
if ($runningBeforeCopy.Count -gt 0 -or (Test-MailCheckerMutexExists)) {
    Write-Host 'Обнаружен работающий процесс MailChecker перед копированием. Замена отменена.' -ForegroundColor Red
    if ($runningBeforeCopy.Count -gt 0) {
        Write-Host (Format-ProcessSummary -Processes $runningBeforeCopy)
    }
    exit 1
}

if (Test-Path -LiteralPath $targetExe -PathType Leaf) {
    if (-not (Test-FileExclusiveWriteAccess -Path $targetExe)) {
        Write-Host "Файл $targetExe занят другим процессом. Обновление отменено без перезаписи." -ForegroundColor Red
        exit 1
    }
}

# 3. Безопасная замена одного EXE через временный файл с откатом при сбое
$tempExe = Join-Path $resolvedInstallDir ('MailChecker.exe.new.' + [Guid]::NewGuid().ToString('N'))
$backupExe = Join-Path $resolvedInstallDir ('MailChecker.exe.bak.' + [Guid]::NewGuid().ToString('N'))
$movedExistingToBackup = $false

try {
    Copy-Item -LiteralPath $resolvedSourceExe -Destination $tempExe -Force

    if (Test-Path -LiteralPath $targetExe -PathType Leaf) {
        Move-Item -LiteralPath $targetExe -Destination $backupExe -Force
        $movedExistingToBackup = $true
    }

    Move-Item -LiteralPath $tempExe -Destination $targetExe -Force

    if ($movedExistingToBackup -and (Test-Path -LiteralPath $backupExe -PathType Leaf)) {
        Remove-Item -LiteralPath $backupExe -Force -ErrorAction SilentlyContinue
    }
}
catch {
    if ($movedExistingToBackup -and
        -not (Test-Path -LiteralPath $targetExe -PathType Leaf) -and
        (Test-Path -LiteralPath $backupExe -PathType Leaf)) {
        Move-Item -LiteralPath $backupExe -Destination $targetExe -Force -ErrorAction SilentlyContinue
    }

    Write-Host "Ошибка: не удалось обновить ${targetExe}: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
finally {
    if (Test-Path -LiteralPath $tempExe -PathType Leaf) {
        Remove-Item -LiteralPath $tempExe -Force -ErrorAction SilentlyContinue
    }
}

# 4. Если автозапуск уже был включён в HKCU Run, обновляем путь на новый EXE с --minimized (выключенный не включаем)
$autoStartUpdated = Sync-AutoStartIfAlreadyEnabled -TargetExePath $targetExe

$versionInfo = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($targetExe)
$versionText = $versionInfo.ProductVersion
if ([string]::IsNullOrWhiteSpace($versionText)) {
    $versionText = $versionInfo.FileVersion
}

Write-Host ''
Write-Host 'MailChecker успешно установлен/обновлён.' -ForegroundColor Green
Write-Host "  Программа: $targetExe"
if (-not [string]::IsNullOrWhiteSpace($versionText)) {
    Write-Host "  Версия:    $versionText"
}
Write-Host "  Данные:    $dataDir (settings.json, logs, WebView2 — без изменений)"
Write-Host '  Пароли:    Windows Credential Manager (MailChecker:mailbox:* — без изменений)'
if ($autoStartUpdated) {
    Write-Host "  Автозапуск HKCU Run обновлён на: `"$targetExe`" --minimized" -ForegroundColor Cyan
}

$legacyExeInDataDir = Join-Path $dataDir 'MailChecker.exe'
if (Test-Path -LiteralPath $legacyExeInDataDir -PathType Leaf) {
    Write-Host ''
    Write-Host "Примечание: в каталоге данных осталась старая копия EXE ($legacyExeInDataDir)." -ForegroundColor Yellow
    Write-Host 'Она не удалялась автоматически — при желании удалите её вручную после проверки работы новой версии.' -ForegroundColor Yellow
}

if (-not $NoLaunch) {
    Write-Host ''
    Write-Host 'Запуск установленного MailChecker...' -ForegroundColor Cyan
    Start-Process -FilePath $targetExe -WorkingDirectory $resolvedInstallDir
}
