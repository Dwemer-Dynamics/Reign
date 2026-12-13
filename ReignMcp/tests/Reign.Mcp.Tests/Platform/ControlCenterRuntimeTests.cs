using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Reign.Mcp.Tests;

public sealed class ControlCenterRuntimeTests
{
    [Fact]
    public async Task WslReceivesExactInstallerInputArgumentsAndExitStatus()
    {
        const string body = """
            [ "$#" -eq 3 ] && [ "$1" = '--begin' ] || exit 37
            [ "$2" = 'path with "quotes"/café' ] && [ -z "$3" ] || exit 38
            """;
        string fixture = Path.GetTempFileName();
        try
        {
            File.WriteAllText(fixture, body.ReplaceLineEndings("\r\n"), new UTF8Encoding(false));
            var start = new ProcessStartInfo("pwsh")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            start.Environment["REIGN_INPUT_FIXTURE"] = fixture;
            start.Environment["REIGN_INPUT_HELPER"] = Path.Combine(TestOptions.FindWorkspace(), "ReignServer/scripts/ReignDistroShell.ps1");
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-NonInteractive");
            start.ArgumentList.Add("-Command");
            start.ArgumentList.Add("""
                $ErrorActionPreference = 'Stop'
                . $env:REIGN_INPUT_HELPER
                $Distro = $env:REIGN_WSL_DISTRO ?? 'ReignServer'
                $program = Get-ReignDistroShellProgram $env:REIGN_INPUT_FIXTURE
                $capture = Invoke-ReignWslWithInput $program @('/usr/bin/base64', '-w0') 'nobody'
                if ($capture -ne 0) { throw "WSL byte capture exited $capture" }
                $utf8 = [Text.UTF8Encoding]::new($false)
                $digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($utf8.GetBytes($program))).ToLowerInvariant()
                # PowerShell appends CRLF here, as it did in the failing deployment.
                $program | & wsl.exe -d $Distro -u nobody --exec /usr/bin/python3 -I -c $script:ReignDistroInputReceiver $digest /bin/sh -c 'echo unexpected; exit 37'
                if ($LASTEXITCODE -ne 65) { throw "Altered input was not rejected before execution." }
                $start = [Diagnostics.ProcessStartInfo]::new((Join-Path $env:SystemRoot 'System32/cmd.exe'), '/d /c exit 37')
                $start.UseShellExecute = $false
                $start.CreateNoWindow = $true
                $start.RedirectStandardInput = $true
                $child = [Diagnostics.Process]::Start($start)
                try {
                    $child.WaitForExit()
                    $closed = Complete-ReignInputProcess $child ($utf8.GetBytes('short input'))
                    if ($closed -ne 37) { throw "Buffered close masked child exit 37." }
                } finally { $child.Dispose() }
                $rejected = Invoke-ReignDistroShell $program @('--restore', 'unused', '')
                if ($rejected -ne 37) { throw "Expected shell exit 37, received $rejected" }
                $accepted = Invoke-ReignDistroShell $program @('--begin', 'path with "quotes"/café', '')
                if ($accepted -ne 0) { throw "Argument round trip exited $accepted" }
                """);
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { process.Kill(true); throw new TimeoutException("WSL installer input fixture timed out."); }
            Assert.True(process.ExitCode == 0, await stderr);
            string expected = "{\n" + body.ReplaceLineEndings("\n") + "\n}\n";
            Assert.Equal(Convert.ToBase64String(Encoding.UTF8.GetBytes(expected)), await stdout);
        }
        finally { File.Delete(fixture); }
    }

    [Fact]
    public async Task LauncherReusesHealthyServerAndRecoversUnhealthyServer()
    {
        if (!OperatingSystem.IsWindows()) return;
        string root = TestOptions.FindWorkspace();
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "System32/WindowsPowerShell/v1.0/powershell.exe"))
        { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        start.Environment["REIGN_TEST_STARTUP_SCRIPT"] = Path.Combine(root, "ReignServer/scripts/Test-LauncherStartup.ps1");
        start.Environment["REIGN_TEST_LAUNCHER_SCRIPT"] = Path.Combine(root, "ReignServer/scripts/Start-ReignServer-Wsl.ps1");
        // The host need not register ReignServer: the child-only wsl.exe mock checks the
        // production wslpath invocation and answers both path conversions.
        const string command = """
            $ErrorActionPreference = 'Stop'
            $global:wslCalls = 0
            $global:wslExpected = @(
                @('C:/Users/speed/.reign/setup/reign-recover.py', '/mnt/c/Users/speed/.reign/setup/reign-recover.py'),
                @('C:/reign launcher fixture/helper.py', '/mnt/c/reign launcher fixture/helper.py'))
            function global:wsl.exe {
                $i = $global:wslCalls++
                if ($i -ge $global:wslExpected.Count -or $args.Count -ne 6 -or
                    ($args -join '|') -cne ('-d|ReignServer|--exec|/usr/bin/wslpath|-u|' + $global:wslExpected[$i][0])) {
                    throw "Unexpected wsl.exe call: $($args -join '|')"
                }
                $global:LASTEXITCODE = 0
                $global:wslExpected[$i][1]
            }
            try {
                & $env:REIGN_TEST_STARTUP_SCRIPT -Launcher $env:REIGN_TEST_LAUNCHER_SCRIPT
                if ($global:wslCalls -ne 2) { throw "Expected 2 wsl.exe path conversions, saw $global:wslCalls." }
            } catch { [Console]::Error.WriteLine($_); exit 1 }
            """;
        foreach (string arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-EncodedCommand",
            Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(command)) })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { process.Kill(true); throw new TimeoutException("Isolated launcher contracts exceeded 20 seconds."); }
        string output = (await stdout) + (await stderr);
        Assert.True(process.ExitCode == 0, output);
        Assert.Contains("reign-launcher-startup-contract-v1", output);
    }

    [Theory]
    [InlineData("pwsh")]
    [InlineData("powershell.exe")]
    public async Task GlobalGrantUpgradeUsesOnlyExistingOptIn(string shell)
    {
        if (!OperatingSystem.IsWindows()) return;
        var start = new ProcessStartInfo(shell)
        { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        string root = TestOptions.FindWorkspace();
        string script = Path.Combine(root, "ReignServer/scripts/test-global-keys.ps1");
        string fixtures = Path.Combine(root, ".codex-build");
        foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-File", script, "-FixtureParent", fixtures })
            start.ArgumentList.Add(arg);
        await CheckControlContract(start, "reign-global-grants-ps-v1");
    }

    [Fact]
    public Task ManagedServerControlUsesIsolatedServiceAndSecurityContracts() =>
        RunControlContract("test-reign-control.py", "reign-control-contracts-v1");

    [Fact]
    public Task GlobalGrantControllerUsesAuthenticatedMetadataAndSafeStaging() =>
        RunControlContract("test-global-keys.py", "reign-global-grants-python-v1");

    private static Task RunControlContract(string file, string marker)
    {
        string script = Path.Combine(TestOptions.FindWorkspace(), "ReignServer/scripts", file).Replace('\\', '/');
        var start = new ProcessStartInfo("wsl.exe") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string arg in new[] { "-d", Environment.GetEnvironmentVariable("REIGN_WSL_DISTRO") ?? "ReignServer", "-u", "root", "--", "python3", "-c",
            "import subprocess,sys; p=subprocess.check_output(['wslpath','-u',sys.argv[1]],text=True).strip(); sys.exit(subprocess.call(['python3','-B',p]))", script })
            start.ArgumentList.Add(arg);
        return CheckControlContract(start, marker);
    }

    private static async Task CheckControlContract(ProcessStartInfo start, string marker)
    {
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { process.Kill(true); throw new TimeoutException("Isolated server control contracts exceeded 30 seconds."); }
        string output = (await stdout) + (await stderr);
        Assert.True(process.ExitCode == 0, output);
        Assert.Contains(marker, output);
    }

    [Fact]
    public void ControlCenterCatalogDocumentsBehaviorIsolationAndInstallBoundary()
    {
        string root = TestOptions.FindWorkspace();
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "reign.testing.json")));
        var entry = catalog.RootElement.GetProperty("controlCenterSavePower");
        var grants = entry.GetProperty("globalKeysRefresh");
        foreach (string field in new[] { "implementation", "manifest", "powershellContract", "controllerContract", "procedure" })
            Assert.True(File.Exists(Path.Combine(root, grants.GetProperty(field).GetString()!)));
        foreach (string field in new[] { "browserContract", "runtimeContract", "procedure", "securityDocumentation" })
            Assert.True(File.Exists(Path.Combine(root, entry.GetProperty(field).GetString()!)));
        string installer = File.ReadAllText(Path.Combine(root, "ReignServer/scripts/install-reign-control.sh")).Replace("\r\n", "\n");
        Assert.Contains("visudo -cf", installer);
        Assert.Contains("systemctl --no-block start reignserver.service", installer);
        Assert.Contains("systemctl --no-block stop reignserver.service", installer);
        Assert.DoesNotContain("NOPASSWD: ALL", installer);
        Assert.Contains("/usr/local/bin/reignctl configure-web", installer);
        Assert.Contains("/usr/local/lib/reign/prepare-systemd-sessions.sh", installer);
        int prerequisiteRun = installer.IndexOf("\nsh \"$prep\"\n", StringComparison.Ordinal);
        int controlReplacement = installer.IndexOf("\ninstall -m 0755 \"$1\" /usr/local/bin/reignctl.next\n", StringComparison.Ordinal);
        Assert.True(prerequisiteRun >= 0, "Installer must run the staged session prerequisite script.");
        Assert.True(controlReplacement >= 0, "Installer must stage the replacement reignctl.");
        Assert.True(prerequisiteRun < controlReplacement, "Session prerequisites must finish before reignctl is replaced.");
        string control = File.ReadAllText(Path.Combine(root, "ReignServer/scripts/reignctl"));
        Assert.Contains("/usr/local/lib/reign/prepare-systemd-sessions.sh", control);
        // First enabling mod_cgid needs a new daemon; graceful reload left live
        // requests returning AH01257 even though Apache configtest succeeded.
        Assert.Contains("service apache2 restart", control);
        Assert.DoesNotContain("service apache2 reload", control);
    }
}
