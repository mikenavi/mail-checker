using System.Diagnostics;
using System.Text;
using Xunit;

namespace MailChecker.Tests;

public sealed class PackagingAndReleaseNotesTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "MailChecker.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root containing MailChecker.sln.");
    }

    private static string? TryFindNodeExecutable()
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var names = OperatingSystem.IsWindows() ? new[] { "node.exe", "node.cmd" } : new[] { "node" };
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in names)
            {
                var candidate = Path.Combine(dir, name);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home))
        {
            var miseShim = Path.Combine(home, ".local", "share", "mise", "shims", OperatingSystem.IsWindows() ? "node.exe" : "node");
            if (File.Exists(miseShim))
            {
                return miseShim;
            }
        }

        return null;
    }

    private static (int ExitCode, string StdOut, string StdErr) RunNodeScript(string nodePath, string repoRoot, params string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = nodePath,
            WorkingDirectory = repoRoot,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start node.");
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(15000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException("Node script timed out.");
        }

        return (proc.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
    }

    [Fact]
    public void WindowsInstallerDefinition_ContainsRequiredWebView2UpgradeAndEncodingContracts()
    {
        var repoRoot = FindRepoRoot();
        var issPath = Path.Combine(repoRoot, "packaging", "windows", "MailChecker.iss");
        var ps1Path = Path.Combine(repoRoot, "scripts", "windows-package.ps1");

        Assert.True(File.Exists(issPath), "Expected packaging/windows/MailChecker.iss to exist.");
        Assert.True(File.Exists(ps1Path), "Expected scripts/windows-package.ps1 to exist.");

        var rawBytes = File.ReadAllBytes(issPath);
        Assert.True(
            rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF,
            "MailChecker.iss must include a UTF-8 BOM so Inno Setup decodes Russian custom messages reliably.");

        var iss = Encoding.UTF8.GetString(rawBytes, 3, rawBytes.Length - 3);
        Assert.Contains(@"DefaultDirName={localappdata}\Programs\MailChecker", iss, StringComparison.Ordinal);
        Assert.Contains("PrivilegesRequired=lowest", iss, StringComparison.Ordinal);
        Assert.Contains("-win-x64-portable.exe", iss, StringComparison.Ordinal);
        Assert.Contains("-win-x64-setup", iss, StringComparison.Ordinal);
        Assert.Contains("{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}", iss, StringComparison.Ordinal);
        Assert.Contains("https://go.microsoft.com/fwlink/p/?LinkId=2124703", iss, StringComparison.Ordinal);
        Assert.Contains("/silent /install", iss, StringComparison.Ordinal);
        Assert.Contains("'--exit'", iss, StringComparison.Ordinal);
        Assert.Contains("Name: \"english\"", iss, StringComparison.Ordinal);
        Assert.Contains("Name: \"russian\"", iss, StringComparison.Ordinal);

        var ps1 = File.ReadAllText(ps1Path);
        Assert.Contains("-win-x64-setup", ps1, StringComparison.Ordinal);
        Assert.Contains("-RunInstallSmokeTest", ps1, StringComparison.Ordinal);
        Assert.Contains("Get-FileHash", ps1, StringComparison.Ordinal);
    }

    [Fact]
    public void LinuxPackagingScript_DeclaresCompleteDebDeps_AndUnstrippedRpmBuildWithByteVerification()
    {
        var repoRoot = FindRepoRoot();
        var script = File.ReadAllText(Path.Combine(repoRoot, "scripts", "linux-package.sh"));

        // Complete .deb dependencies including explicit GLib and GdkPixbuf.
        Assert.Contains("libglib2.0-0t64 | libglib2.0-0", script, StringComparison.Ordinal);
        Assert.Contains("libgdk-pixbuf-2.0-0 | libgdk-pixbuf2.0-0", script, StringComparison.Ordinal);
        Assert.Contains("libgtk-3-0t64 | libgtk-3-0", script, StringComparison.Ordinal);
        Assert.Contains("libwebkit2gtk-4.1-0 | libwebkit2gtk-4.0-37", script, StringComparison.Ordinal);
        Assert.Contains("libsecret-1-0", script, StringComparison.Ordinal);
        Assert.Contains("ca-certificates", script, StringComparison.Ordinal);
        Assert.Contains("xdg-utils", script, StringComparison.Ordinal);

        // RPM spec disables debuginfo and ALL strip/brp hooks so .NET PublishSingleFile is never truncated.
        Assert.Contains("%global debug_package %{nil}", script, StringComparison.Ordinal);
        Assert.Contains("%global __os_install_post %{nil}", script, StringComparison.Ordinal);
        Assert.Contains("%global __strip /bin/true", script, StringComparison.Ordinal);
        Assert.Contains("AutoReqProv: no", script, StringComparison.Ordinal);
        Assert.Contains("Requires: libgtk-3.so.0()(64bit)", script, StringComparison.Ordinal);
        Assert.Contains("Requires: (libwebkit2gtk-4.1.so.0()(64bit) or libwebkit2gtk-4.0.so.37()(64bit))", script, StringComparison.Ordinal);
        Assert.Contains("Requires: libsecret-1.so.0()(64bit)", script, StringComparison.Ordinal);

        // Byte-for-byte SHA-256 verification and extracted --exit smoke test for RPM.
        Assert.Contains("RPM_BIN_SHA256", script, StringComparison.Ordinal);
        Assert.Contains("rpm2cpio", script, StringComparison.Ordinal);
        Assert.Contains("run_smoke_test \"${RPM_VERIFY_DIR}/usr/bin/mailchecker\" \"rpm-extracted\"", script, StringComparison.Ordinal);
    }

    [Fact]
    public void WorkflowsAndChangelog_UseExtractReleaseNotesAndIncludeAllReleaseArtifacts()
    {
        var repoRoot = FindRepoRoot();
        var releaseYml = File.ReadAllText(Path.Combine(repoRoot, ".github", "workflows", "release.yml"));
        var macosYml = File.ReadAllText(Path.Combine(repoRoot, ".github", "workflows", "macos.yml"));
        var ciYml = File.ReadAllText(Path.Combine(repoRoot, ".github", "workflows", "ci.yml"));
        var changelog = File.ReadAllText(Path.Combine(repoRoot, "CHANGELOG.md"));

        // Release workflow includes canonical versioned Windows & Linux assets, unified title, and CHANGELOG extraction.
        Assert.Contains("scripts/windows-package.ps1", releaseYml, StringComparison.Ordinal);
        Assert.Contains("MailChecker-${APP_VERSION}-win-x64-setup.exe", releaseYml, StringComparison.Ordinal);
        Assert.Contains("MailChecker-${APP_VERSION}-win-x64-portable.exe", releaseYml, StringComparison.Ordinal);
        Assert.Contains("MailChecker-${APP_VERSION}-win-x64-net10.exe", releaseYml, StringComparison.Ordinal);
        Assert.Contains("mailchecker-${RPM_VERSION}-1.x86_64.rpm", releaseYml, StringComparison.Ordinal);
        Assert.Contains("--title \"Mail Checker ${RELEASE_TAG}\"", releaseYml, StringComparison.Ordinal);
        Assert.Contains("scripts/extract-release-notes.mjs", releaseYml, StringComparison.Ordinal);
        Assert.DoesNotContain("## Release Assets", releaseYml, StringComparison.Ordinal);

        // macOS workflow extracts notes from CHANGELOG.md, uses unified title, and forwards --arm64-cross-on-intel.
        Assert.Contains("scripts/extract-release-notes.mjs", macosYml, StringComparison.Ordinal);
        Assert.Contains("--arm64-cross-on-intel", macosYml, StringComparison.Ordinal);
        Assert.Contains("--title \"Mail Checker ${TARGET_TAG} (macOS Experimental)\"", macosYml, StringComparison.Ordinal);
        Assert.DoesNotContain("### Important Experimental Limitations", macosYml, StringComparison.Ordinal);

        // CI workflow verifies release notes extraction and Windows packaging scripts.
        Assert.Contains("scripts/extract-release-notes.mjs", ciYml, StringComparison.Ordinal);
        Assert.Contains("scripts/windows-package.ps1", ciYml, StringComparison.Ordinal);

        // CHANGELOG.md contains all release sections without installation boilerplate.
        foreach (var heading in new[] { "## [Unreleased]", "## [v1.5.0]", "## [v1.4.0]", "## [macos-v1.3.0-exp.1]", "## [v1.3.0]", "## [v1.2.0]", "## [v1.1.0]" })
        {
            Assert.Contains(heading, changelog, StringComparison.Ordinal);
        }
        Assert.DoesNotContain("sudo apt install", changelog, StringComparison.Ordinal);
        Assert.DoesNotContain("Get-FileHash", changelog, StringComparison.Ordinal);
    }

    [Fact]
    public void ExtractReleaseNotesScript_ExtractsTaggedSectionsAndRejectsMissingOrEmptySections()
    {
        var repoRoot = FindRepoRoot();
        var scriptPath = Path.Combine(repoRoot, "scripts", "extract-release-notes.mjs");
        Assert.True(File.Exists(scriptPath), "Expected scripts/extract-release-notes.mjs to exist.");

        var nodePath = TryFindNodeExecutable();
        if (nodePath is null)
        {
            // Pure .NET environments without Node on PATH still verify script presence above.
            return;
        }

        // Valid v1.1.0 extraction does not link to docs/LINUX.md (which did not exist at v1.1.0) or brittle heading anchors.
        var v110 = RunNodeScript(nodePath, repoRoot, scriptPath, "--tag", "v1.1.0");
        Assert.Equal(0, v110.ExitCode);
        Assert.Contains("blob/v1.1.0/README.md)", v110.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("docs/LINUX.md", v110.StdOut, StringComparison.Ordinal);

        // Valid v1.5.0 extraction includes changelog content + short docs/compare footer against v1.4.0.
        var v150 = RunNodeScript(nodePath, repoRoot, scriptPath, "--tag", "v1.5.0");
        Assert.Equal(0, v150.ExitCode);
        Assert.Contains("regional time format", v150.StdOut, StringComparison.Ordinal);
        Assert.Contains("blob/v1.5.0/README.md)", v150.StdOut, StringComparison.Ordinal);
        Assert.Contains("compare/v1.4.0...v1.5.0", v150.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("## [v1.4.0]", v150.StdOut, StringComparison.Ordinal);

        // Valid v1.4.0 extraction includes changelog content + short docs/compare footer against v1.3.0.
        var v140 = RunNodeScript(nodePath, repoRoot, scriptPath, "--tag", "v1.4.0");
        Assert.Equal(0, v140.ExitCode);
        Assert.Contains("MailChecker-Setup-1.4.0-win-x64.exe", v140.StdOut, StringComparison.Ordinal);
        Assert.Contains("blob/v1.4.0/README.md)", v140.StdOut, StringComparison.Ordinal);
        Assert.Contains("compare/v1.3.0...v1.4.0", v140.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("## [v1.3.0]", v140.StdOut, StringComparison.Ordinal);

        // Valid v1.3.0 extraction includes changelog content + short docs/compare footer, no install boilerplate.
        var v130 = RunNodeScript(nodePath, repoRoot, scriptPath, "--tag", "v1.3.0");
        Assert.Equal(0, v130.ExitCode);
        Assert.Contains("### Added", v130.StdOut, StringComparison.Ordinal);
        Assert.Contains("Per-mailbox connection history", v130.StdOut, StringComparison.Ordinal);
        Assert.Contains("blob/v1.3.0/README.md)", v130.StdOut, StringComparison.Ordinal);
        Assert.Contains("blob/v1.3.0/docs/LINUX.md)", v130.StdOut, StringComparison.Ordinal);
        Assert.Contains("compare/v1.2.0...v1.3.0", v130.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("sudo apt install", v130.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("## [v1.2.0]", v130.StdOut, StringComparison.Ordinal);

        // Valid macos-v1.3.0-exp.1 extraction does not duplicate cross-build caveat or docs/MACOS.md link.
        var macos = RunNodeScript(nodePath, repoRoot, scriptPath, "--tag", "macos-v1.3.0-exp.1", "--arm64-cross-on-intel");
        Assert.Equal(0, macos.ExitCode);
        Assert.Contains("Experimental native macOS 14+ menu bar app", macos.StdOut, StringComparison.Ordinal);
        Assert.Equal(1, macos.StdOut.Split("cross-built on Intel").Length - 1);

        // Synthetic changelog without cross-build note gets concise cross-build caveat when --arm64-cross-on-intel is passed.
        var tempChangelog = Path.Combine(Path.GetTempPath(), $"mc_changelog_{Guid.NewGuid():N}.md");
        try
        {
            File.WriteAllText(tempChangelog, """
                # Changelog

                ## [macos-v1.4.0-exp.1] - 2026-12-30

                ### Added
                - Synthetic macOS test entry.

                ## [v1.4.0-empty] - 2026-12-30

                ### Added
                """);

            var crossAdded = RunNodeScript(nodePath, repoRoot, scriptPath,
                "--changelog", tempChangelog, "--tag", "macos-v1.4.0-exp.1", "--arm64-cross-on-intel");
            Assert.Equal(0, crossAdded.ExitCode);
            Assert.Contains("### Notes", crossAdded.StdOut, StringComparison.Ordinal);
            Assert.Contains("cross-built on Intel", crossAdded.StdOut, StringComparison.Ordinal);
            Assert.Contains("docs/MACOS.md", crossAdded.StdOut, StringComparison.Ordinal);

            // Empty section must fail.
            var emptyRes = RunNodeScript(nodePath, repoRoot, scriptPath,
                "--changelog", tempChangelog, "--tag", "v1.4.0-empty");
            Assert.NotEqual(0, emptyRes.ExitCode);
        }
        finally
        {
            if (File.Exists(tempChangelog))
            {
                File.Delete(tempChangelog);
            }
        }

        // Missing tag and Unreleased must fail cleanly.
        var missingRes = RunNodeScript(nodePath, repoRoot, scriptPath, "--tag", "v99.99.99");
        Assert.NotEqual(0, missingRes.ExitCode);

        var unreleasedRes = RunNodeScript(nodePath, repoRoot, scriptPath, "--tag", "Unreleased");
        Assert.NotEqual(0, unreleasedRes.ExitCode);
    }
}
