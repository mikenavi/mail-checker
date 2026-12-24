<#
.SYNOPSIS
    Installs or updates Mail Checker for the current Windows user.

.DESCRIPTION
    Copies a single-file Mail Checker Windows executable (MailChecker.exe,
    MailChecker-<version>-win-x64-portable.exe, MailChecker-<version>-win-x64-net10.exe, or
    legacy MailChecker-Standalone.exe) to
    %LocalAppData%\Programs\MailChecker\MailChecker.exe.
    Settings and logs in %LocalAppData%\MailChecker and passwords in Windows Credential Manager stay intact.
    The script asks the running instance to exit using --exit.
    This also works for the standalone build and renamed executables.
    If the running version does not support --exit or does not respond, close it from the tray.
    The script never forces a process to stop or overwrites an executable in use.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1 -SourceExe .\MailChecker-1.5.0-win-x64-portable.exe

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
    $procs = [System.Diagnostics.Process[]]@(Get-Process -Name 'MailChecker', 'MailChecker-*' -ErrorAction SilentlyContinue | Where-Object {
        $_.Id -ne $PID -and
        $_.SessionId -eq $currentSessionId -and
        $_.ProcessName -notlike '*setup*'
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
            try { $proc.Kill() } catch {}
            return 1
        }

        return [int]$proc.ExitCode
    }
    catch {
        Write-Warning "Could not run --exit: $($_.Exception.Message)"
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
    Write-Host 'Error: This script only runs on Windows.' -ForegroundColor Red
    exit 1
}

if ([string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) {
    Write-Host 'Error: LOCALAPPDATA is not set.' -ForegroundColor Red
    exit 1
}

$repoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))

if ([string]::IsNullOrWhiteSpace($SourceExe)) {
    $dynamicCandidates = @()
    foreach ($dir in @((Join-Path $repoRoot 'publish\release'), (Join-Path $repoRoot 'publish\windows-release'))) {
        if (Test-Path -LiteralPath $dir -PathType Container) {
            $dynamicCandidates += Get-ChildItem -LiteralPath $dir -Filter 'MailChecker-*-win-x64-portable.exe' -File -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName }
            $dynamicCandidates += Get-ChildItem -LiteralPath $dir -Filter 'MailChecker-*-win-x64-net10.exe' -File -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName }
        }
    }

    $candidates = @(
        (Join-Path $repoRoot 'publish\MailChecker.exe'),
        (Join-Path $repoRoot 'publish\release\MailChecker.exe'),
        (Join-Path $repoRoot 'publish\windows-release\MailChecker.exe'),
        (Join-Path $repoRoot 'publish\framework-dependent\MailChecker.exe'),
        (Join-Path $repoRoot 'src\MailChecker.App\bin\Release\net10.0-windows\win-x64\publish\MailChecker.exe')
    ) + $dynamicCandidates + @(
        (Join-Path $repoRoot 'publish\release\MailChecker-Standalone.exe'),
        (Join-Path $repoRoot 'publish\windows-release\MailChecker-Standalone.exe')
    )

    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            $SourceExe = $candidate
            break
        }
    }

    if ([string]::IsNullOrWhiteSpace($SourceExe)) {
        Write-Host 'Could not find a published Mail Checker executable (MailChecker.exe or MailChecker-<version>-win-x64-{portable,net10}.exe).' -ForegroundColor Red
        Write-Host 'Specify -SourceExe <path> or publish a single-file executable:' -ForegroundColor Yellow
        Write-Host '  dotnet publish src/MailChecker.App/MailChecker.App.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o publish'
        exit 1
    }
}

if (-not (Test-Path -LiteralPath $SourceExe -PathType Leaf)) {
    Write-Host "Source file not found: $SourceExe" -ForegroundColor Red
    exit 1
}

$resolvedSourceExe = (Resolve-Path -LiteralPath $SourceExe).ProviderPath
$sourceInfo = Get-Item -LiteralPath $resolvedSourceExe
if ($sourceInfo.Length -le 0 -or -not [string]::Equals($sourceInfo.Extension, '.exe', [System.StringComparison]::OrdinalIgnoreCase)) {
    Write-Host "Invalid executable: $resolvedSourceExe" -ForegroundColor Red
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
    Write-Host "Choose an installation folder separate from the data folder ($dataDir). For example, use $(Join-Path $env:LOCALAPPDATA 'Programs\MailChecker')." -ForegroundColor Red
    exit 1
}

$targetExe = Join-Path $resolvedInstallDir 'MailChecker.exe'
if ([string]::Equals($resolvedSourceExe, $targetExe, [System.StringComparison]::OrdinalIgnoreCase)) {
    Write-Host "The source and destination are identical ($targetExe). Select an executable from another folder." -ForegroundColor Red
    exit 1
}

# 1. Ask the running instance to exit, including standalone or renamed builds.
$running = Get-CurrentSessionMailCheckerProcesses
$mutexActive = Test-MailCheckerMutexExists
if ($running.Count -gt 0 -or $mutexActive) {
    Write-Host 'Mail Checker is running. Requesting a clean shutdown (--exit)...' -ForegroundColor Cyan
    $exitCode = Invoke-GracefulExit -ExePath $resolvedSourceExe -TimeoutSeconds $ExitTimeoutSeconds

    if ($exitCode -eq 0) {
        [void](Wait-UntilNoMailCheckerProcesses -TimeoutMilliseconds 5000)
    }

    $running = Get-CurrentSessionMailCheckerProcesses
    $mutexActive = Test-MailCheckerMutexExists
    if ($running.Count -gt 0 -or $mutexActive) {
        Write-Host ''
        if ($exitCode -eq 2) {
            Write-Host 'The running version of Mail Checker does not support --exit.' -ForegroundColor Yellow
        }
        elseif ($exitCode -eq 1) {
            Write-Host 'Mail Checker did not exit within the timeout.' -ForegroundColor Yellow
        }
        else {
            Write-Host "Could not close Mail Checker automatically (--exit returned $exitCode)." -ForegroundColor Yellow
        }

        if ($running.Count -gt 0) {
            Write-Host 'Running processes:' -ForegroundColor Yellow
            Write-Host (Format-ProcessSummary -Processes $running)
        }
        else {
            Write-Host 'Mail Checker still holds the single-instance mutex. It may be running under another filename.' -ForegroundColor Yellow
        }
        Write-Host 'The script will not force the process to stop or overwrite a running executable.' -ForegroundColor Yellow
        Write-Host 'Right-click the Mail Checker tray icon and select Exit.' -ForegroundColor Yellow

        if (-not (Test-CanPromptInteractively)) {
            Write-Host 'Update canceled. No files changed. Run the script again after closing Mail Checker.' -ForegroundColor Red
            exit 1
        }

        while ($true) {
            $answer = Read-Host 'After closing Mail Checker, press Enter to continue or type Q to cancel'
            if ($null -eq $answer -or $answer.Trim().Equals('q', [System.StringComparison]::OrdinalIgnoreCase)) {
                Write-Host 'Installation canceled. The existing executable and data are unchanged.' -ForegroundColor Yellow
                exit 1
            }

            $running = Get-CurrentSessionMailCheckerProcesses
            $mutexActive = Test-MailCheckerMutexExists
            if ($running.Count -eq 0 -and -not $mutexActive) {
                break
            }

            if ($running.Count -gt 0) {
                Write-Host 'Mail Checker is still running:' -ForegroundColor Yellow
                Write-Host (Format-ProcessSummary -Processes $running)
            }
            else {
                Write-Host 'Mail Checker still holds the single-instance mutex.' -ForegroundColor Yellow
            }
        }
    }
    else {
        Write-Host 'Mail Checker closed successfully.' -ForegroundColor Green
    }
}

# 2. Prepare the installation folder and check whether the target file is in use.
[System.IO.Directory]::CreateDirectory($resolvedInstallDir) | Out-Null

$runningBeforeCopy = Get-CurrentSessionMailCheckerProcesses
if ($runningBeforeCopy.Count -gt 0 -or (Test-MailCheckerMutexExists)) {
    Write-Host 'Mail Checker started before the copy could begin. Update canceled.' -ForegroundColor Red
    if ($runningBeforeCopy.Count -gt 0) {
        Write-Host (Format-ProcessSummary -Processes $runningBeforeCopy)
    }
    exit 1
}

if (Test-Path -LiteralPath $targetExe -PathType Leaf) {
    if (-not (Test-FileExclusiveWriteAccess -Path $targetExe)) {
        Write-Host "Another process is using $targetExe. Update canceled without replacing the file." -ForegroundColor Red
        exit 1
    }
}

# 3. Replace the executable using a temporary file and roll back on failure.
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

    Write-Host "Could not update ${targetExe}: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
finally {
    if (Test-Path -LiteralPath $tempExe -PathType Leaf) {
        Remove-Item -LiteralPath $tempExe -Force -ErrorAction SilentlyContinue
    }
}

# 4. Update the HKCU Run path only if launch at login is already enabled.
$autoStartUpdated = Sync-AutoStartIfAlreadyEnabled -TargetExePath $targetExe

$versionInfo = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($targetExe)
$versionText = $versionInfo.ProductVersion
if ([string]::IsNullOrWhiteSpace($versionText)) {
    $versionText = $versionInfo.FileVersion
}

Write-Host ''
Write-Host 'Mail Checker installation complete.' -ForegroundColor Green
Write-Host "  Program:   $targetExe"
if (-not [string]::IsNullOrWhiteSpace($versionText)) {
    Write-Host "  Version:   $versionText"
}
Write-Host "  Data:      $dataDir (settings.json, logs and WebView2 unchanged)"
Write-Host '  Passwords: Windows Credential Manager (MailChecker:mailbox:* unchanged)'
if ($autoStartUpdated) {
    Write-Host "  Updated HKCU Run entry: `"$targetExe`" --minimized" -ForegroundColor Cyan
}

$legacyExeInDataDir = Join-Path $dataDir 'MailChecker.exe'
if (Test-Path -LiteralPath $legacyExeInDataDir -PathType Leaf) {
    Write-Host ''
    Write-Host "An older executable remains in the data folder ($legacyExeInDataDir)." -ForegroundColor Yellow
    Write-Host 'You can remove it manually after verifying that the new version works.' -ForegroundColor Yellow
}

if (-not $NoLaunch) {
    Write-Host ''
    Write-Host 'Starting Mail Checker...' -ForegroundColor Cyan
    Start-Process -FilePath $targetExe -WorkingDirectory $resolvedInstallDir
}
