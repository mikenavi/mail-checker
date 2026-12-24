<#
.SYNOPSIS
    Builds the Windows x64 Inno Setup installer for Mail Checker (self-contained .NET 10 + WebView2 check/install).

.DESCRIPTION
    Compiles packaging\windows\MailChecker.iss with Inno Setup 6 (ISCC.exe) using the published
    self-contained single-file Windows portable executable, LICENSE, and THIRD_PARTY_NOTICES.md.
    Produces MailChecker-<version>-win-x64-setup.exe in the output directory and verifies its
    file version metadata and size. Optionally runs an isolated silent install/upgrade/uninstall
    smoke test when -RunInstallSmokeTest is specified (for CI runners).

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\scripts\windows-package.ps1

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\scripts\windows-package.ps1 -RunInstallSmokeTest
#>
[CmdletBinding()]
param(
    [string]$SourceExe,
    [string]$NoticesFile,
    [string]$OutputDir,
    [string]$Version,
    [string]$IsccPath,
    [switch]$RunInstallSmokeTest
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ([System.Environment]::OSVersion.Platform -ne [System.PlatformID]::Win32NT) {
    throw 'scripts/windows-package.ps1 can only run on Windows.'
}

$repoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$issPath = Join-Path $repoRoot 'packaging\windows\MailChecker.iss'
$licensePath = Join-Path $repoRoot 'LICENSE'
$propsPath = Join-Path $repoRoot 'Directory.Build.props'
$webPkgPath = Join-Path $repoRoot 'src\MailChecker.Web\package.json'

if (-not (Test-Path -LiteralPath $issPath -PathType Leaf)) {
    throw "Inno Setup script not found: $issPath"
}
if (-not (Test-Path -LiteralPath $licensePath -PathType Leaf)) {
    throw "LICENSE file not found: $licensePath"
}

# Read and validate project versions from Directory.Build.props and src/MailChecker.Web/package.json.
[xml]$propsXml = Get-Content -LiteralPath $propsPath -Raw -Encoding UTF8
$projectVersion = ($propsXml.Project.PropertyGroup.Version | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1).Trim()
$infoVersion = ($propsXml.Project.PropertyGroup.InformationalVersion | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1).Trim()
$webPkg = Get-Content -LiteralPath $webPkgPath -Raw -Encoding UTF8 | ConvertFrom-Json
$webVersion = ([string]$webPkg.version).Trim()

if ([string]::IsNullOrWhiteSpace($projectVersion) -or [string]::IsNullOrWhiteSpace($infoVersion)) {
    throw 'Directory.Build.props must define <Version> and <InformationalVersion>.'
}
if ($projectVersion -ne $infoVersion) {
    throw "Directory.Build.props mismatch: Version='$projectVersion', InformationalVersion='$infoVersion'."
}
if ($projectVersion -ne $webVersion) {
    throw "Version mismatch: Directory.Build.props='$projectVersion', package.json='$webVersion'."
}

$effectiveVersion = if ([string]::IsNullOrWhiteSpace($Version)) { $projectVersion } else { $Version.Trim() }
$semverRegex = '^(\d+\.\d+\.\d+)(?:-([0-9A-Za-z.-]+))?$'
if ($effectiveVersion -notmatch $semverRegex) {
    throw "Invalid semantic version '$effectiveVersion'. Expected X.Y.Z or X.Y.Z-prerelease."
}
$baseVersion = $Matches[1]
$hasPrerelease = -not [string]::IsNullOrWhiteSpace($Matches[2])
if (-not [string]::IsNullOrWhiteSpace($Version)) {
    if ($hasPrerelease) {
        if ($projectVersion -ne $effectiveVersion -and $projectVersion -ne $baseVersion) {
            throw "Prerelease version '$effectiveVersion' does not match project version '$projectVersion'."
        }
    }
    elseif ($projectVersion -ne $effectiveVersion) {
        throw "Version '$effectiveVersion' does not match Directory.Build.props Version '$projectVersion'."
    }
}
$numericVersion = "$baseVersion.0"

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $repoRoot 'publish\windows-release'
}
[System.IO.Directory]::CreateDirectory($OutputDir) | Out-Null
$resolvedOutputDir = (Resolve-Path -LiteralPath $OutputDir).ProviderPath

if ([string]::IsNullOrWhiteSpace($SourceExe)) {
    $candidates = @(
        (Join-Path $resolvedOutputDir "MailChecker-$effectiveVersion-win-x64-portable.exe"),
        (Join-Path $repoRoot "publish\windows-release\MailChecker-$effectiveVersion-win-x64-portable.exe"),
        (Join-Path $resolvedOutputDir 'MailChecker-Standalone.exe'),
        (Join-Path $repoRoot 'publish\windows-release\MailChecker-Standalone.exe'),
        (Join-Path $repoRoot 'publish\self-contained\MailChecker.exe')
    )
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            $SourceExe = $candidate
            break
        }
    }
    if ([string]::IsNullOrWhiteSpace($SourceExe)) {
        throw "Could not find self-contained MailChecker-$effectiveVersion-win-x64-portable.exe (or legacy MailChecker-Standalone.exe). Publish it first or pass -SourceExe <path>."
    }
}
if (-not (Test-Path -LiteralPath $SourceExe -PathType Leaf)) {
    throw "Self-contained executable not found: $SourceExe"
}
$resolvedSourceExe = (Resolve-Path -LiteralPath $SourceExe).ProviderPath
$sourceExeInfo = Get-Item -LiteralPath $resolvedSourceExe
if ($sourceExeInfo.Length -lt 10MB) {
    throw "Expected a self-contained single-file Windows executable (>10 MB), got $($sourceExeInfo.Length) bytes at $resolvedSourceExe."
}

if ([string]::IsNullOrWhiteSpace($NoticesFile)) {
    $noticeCandidates = @(
        (Join-Path $resolvedOutputDir 'THIRD_PARTY_NOTICES.md'),
        (Join-Path $repoRoot 'publish\windows-release\THIRD_PARTY_NOTICES.md')
    )
    foreach ($candidate in $noticeCandidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            $NoticesFile = $candidate
            break
        }
    }
    if ([string]::IsNullOrWhiteSpace($NoticesFile)) {
        throw 'Could not find generated Windows THIRD_PARTY_NOTICES.md. Run scripts/generate-third-party-notices.mjs first or pass -NoticesFile <path>.'
    }
}
if (-not (Test-Path -LiteralPath $NoticesFile -PathType Leaf)) {
    throw "THIRD_PARTY_NOTICES.md not found: $NoticesFile"
}
$resolvedNoticesFile = (Resolve-Path -LiteralPath $NoticesFile).ProviderPath
if ((Get-Item -LiteralPath $resolvedNoticesFile).Length -lt 10000) {
    throw "Generated THIRD_PARTY_NOTICES.md is unexpectedly small at $resolvedNoticesFile."
}

function Resolve-IsccExecutable {
    param([string]$ExplicitPath)

    if (-not [string]::IsNullOrWhiteSpace($ExplicitPath)) {
        if (-not (Test-Path -LiteralPath $ExplicitPath -PathType Leaf)) {
            throw "Specified ISCC.exe not found: $ExplicitPath"
        }
        return (Resolve-Path -LiteralPath $ExplicitPath).ProviderPath
    }

    $cmd = Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue
    if ($null -ne $cmd) {
        return $cmd.Source
    }

    $defaultPaths = @(
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    )
    foreach ($candidate in $defaultPaths) {
        if (-not [string]::IsNullOrWhiteSpace($candidate) -and (Test-Path -LiteralPath $candidate -PathType Leaf)) {
            return $candidate
        }
    }

    throw 'Inno Setup 6 compiler (ISCC.exe) was not found. Install Inno Setup 6 or pass -IsccPath <path>.'
}

$iscc = Resolve-IsccExecutable -ExplicitPath $IsccPath
$outputBaseName = "MailChecker-$effectiveVersion-win-x64-setup"
$expectedSetupPath = Join-Path $resolvedOutputDir "$outputBaseName.exe"

Write-Host "==> Compiling Windows installer ($outputBaseName.exe) with $iscc..."
$isccArgs = @(
    "/DMyAppVersion=$effectiveVersion",
    "/DMyAppNumericVersion=$numericVersion",
    "/DMySourceExe=$resolvedSourceExe",
    "/DMyLicenseFile=$licensePath",
    "/DMyNoticesFile=$resolvedNoticesFile",
    "/DMyOutputDir=$resolvedOutputDir",
    "/DMyOutputBaseFilename=$outputBaseName",
    $issPath
)

& $iscc @isccArgs
if ($LASTEXITCODE -ne 0) {
    throw "ISCC.exe failed with exit code $LASTEXITCODE."
}

if (-not (Test-Path -LiteralPath $expectedSetupPath -PathType Leaf)) {
    throw "Expected installer was not produced: $expectedSetupPath"
}

$setupInfo = Get-Item -LiteralPath $expectedSetupPath
if ($setupInfo.Length -lt 10MB) {
    throw "Generated installer is unexpectedly small ($($setupInfo.Length) bytes): $expectedSetupPath"
}

$verInfo = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($expectedSetupPath)
if ([string]::IsNullOrWhiteSpace($verInfo.ProductVersion) -or -not $verInfo.ProductVersion.StartsWith($baseVersion)) {
    throw "Unexpected installer ProductVersion '$($verInfo.ProductVersion)' (expected prefix '$baseVersion')."
}

Write-Host ("Built Windows installer: {0} ({1:N2} MB, version {2})" -f $expectedSetupPath, ($setupInfo.Length / 1MB), $verInfo.ProductVersion)

if ($RunInstallSmokeTest) {
    Write-Host '==> Running isolated silent install, upgrade, --exit, and uninstall smoke test...'
    $smokeRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('mailchecker-setup-smoke-' + [Guid]::NewGuid().ToString('N'))
    $installDir = Join-Path $smokeRoot 'install'
    New-Item -ItemType Directory -Path $smokeRoot -Force | Out-Null

    function Invoke-WaitProcess {
        param(
            [Parameter(Mandatory = $true)][string]$FilePath,
            [Parameter(Mandatory = $true)][string]$Arguments,
            [int]$TimeoutMs = 120000
        )

        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = $FilePath
        $psi.Arguments = $Arguments
        $psi.UseShellExecute = $false
        $psi.WorkingDirectory = [System.IO.Path]::GetDirectoryName($FilePath)

        $proc = [System.Diagnostics.Process]::Start($psi)
        if ($null -eq $proc) {
            throw "Failed to launch process: $FilePath"
        }
        try {
            if (-not $proc.WaitForExit($TimeoutMs)) {
                try { $proc.Kill() } catch {}
                throw "Process timed out: $FilePath $Arguments"
            }
            return [int]$proc.ExitCode
        }
        finally {
            $proc.Dispose()
        }
    }

    $uninstallerPath = $null
    try {
        $installArgs = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOICONS /SKIPWEBVIEW2 /DIR=`"$installDir`""
        $rc = Invoke-WaitProcess -FilePath $expectedSetupPath -Arguments $installArgs
        if ($rc -ne 0) {
            throw "Silent install failed with exit code $rc."
        }

        $installedExe = Join-Path $installDir 'MailChecker.exe'
        $installedLicense = Join-Path $installDir 'LICENSE'
        $installedNotices = Join-Path $installDir 'THIRD_PARTY_NOTICES.md'
        $uninstallerPath = Join-Path $installDir 'unins000.exe'

        foreach ($required in @($installedExe, $installedLicense, $installedNotices, $uninstallerPath)) {
            if (-not (Test-Path -LiteralPath $required -PathType Leaf)) {
                throw "Expected installed file missing after silent install: $required"
            }
        }

        $sourceHash = (Get-FileHash -LiteralPath $resolvedSourceExe -Algorithm SHA256).Hash
        $installedHash = (Get-FileHash -LiteralPath $installedExe -Algorithm SHA256).Hash
        if ($sourceHash -ne $installedHash) {
            throw "Installed MailChecker.exe SHA-256 ($installedHash) does not match source self-contained binary ($sourceHash)."
        }

        $exitRc = Invoke-WaitProcess -FilePath $installedExe -Arguments '--exit' -TimeoutMs 30000
        if ($exitRc -ne 0) {
            throw "Installed MailChecker.exe --exit returned $exitRc (expected 0)."
        }

        # Verify clean in-place upgrade over an existing installation.
        $upgradeRc = Invoke-WaitProcess -FilePath $expectedSetupPath -Arguments $installArgs
        if ($upgradeRc -ne 0) {
            throw "Silent in-place upgrade failed with exit code $upgradeRc."
        }

        $postUpgradeHash = (Get-FileHash -LiteralPath $installedExe -Algorithm SHA256).Hash
        if ($sourceHash -ne $postUpgradeHash) {
            throw "Post-upgrade MailChecker.exe SHA-256 mismatch ($postUpgradeHash != $sourceHash)."
        }

        Write-Host 'Silent install, byte-for-byte binary verification, --exit check, and in-place upgrade passed.'
    }
    finally {
        if ($null -ne $uninstallerPath -and (Test-Path -LiteralPath $uninstallerPath -PathType Leaf)) {
            $uninstRc = Invoke-WaitProcess -FilePath $uninstallerPath -Arguments '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART'
            if ($uninstRc -ne 0) {
                throw "Silent uninstall failed with exit code $uninstRc."
            }
        }
        Remove-Item -LiteralPath $smokeRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
