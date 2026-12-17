using System.Diagnostics;

namespace Reign.Mcp.Tests;

public sealed class ReignClientTransportTests
{
    [Fact]
    public async Task SharedClientTransportPreservesMutationAuthorityAndReadFallback()
    {
        string workspace = TestOptions.FindWorkspace();
        string portraitClient = File.ReadAllText(Path.Combine(workspace,
            "Reign/src/Modules/Platform/Integration/ReignServerClient.Characters.cs"));
        // Bind the fake wire recovery to the shipped client's exception and ID handoff.
        Assert.Matches(@"(?s)bool unknownOutcome = ex is ReignHttpTransport\.UnknownMutationOutcomeException;\s*"
            + @"if \(portraitProduct && \(ex is OperationCanceledException \|\| unknownOutcome\)\s*"
            + @"&& !string\.IsNullOrWhiteSpace\(generationOperationId\)\)\s*\{\s*"
            + @"ReignPortraitGenerationResult recovered = await RecoverPortraitGenerationAsync\(\s*cacheKey, heroStringId, generationOperationId,",
            portraitClient);

        Assert.Contains("unknownOutcome && string.Equals(recovered.GenerationStatus, \"not_found\", StringComparison.OrdinalIgnoreCase)",
            portraitClient, StringComparison.Ordinal);
        string individual = File.ReadAllText(Path.Combine(workspace,
            "Reign/src/Modules/Dialogue/UI/ViewModels/ReignIndividualChatScreenVM.cs"));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(individual, @"Speech\.Say\(").Cast<System.Text.RegularExpressions.Match>());
        Assert.Matches(@"(?s)InsertAcceptedDialogueLine\(owner, reply\.Text, viewExchange\);.{0,900}Speech\.Say\(_hero, reply\.Text,", individual);

        var start = new ProcessStartInfo("pwsh")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-File",
            Path.Combine(workspace, "ReignMcp/tests/Reign.Mcp.Tests/Platform/ReignClientTransportProbe.ps1"),
            "-Workspace", workspace })
            start.ArgumentList.Add(arg);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start transport fixture.");
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            process.Kill(true);
            await process.WaitForExitAsync();
            throw new TimeoutException("The fake-HTTP transport fixture exceeded 60 seconds.");
        }
        string report = await output;
        Assert.True(process.ExitCode == 0, report + await error);
        Assert.Contains("PASS stalled POST after headers has unknown outcome and only one dispatch", report, StringComparison.Ordinal);
        Assert.Contains("PASS speech accepts only new public spoken text", report, StringComparison.Ordinal);
        Assert.Contains("PASS gameplay preferences control speech and independent streaming", report, StringComparison.Ordinal);
        Assert.Contains("PASS dialogue preview arrives before a fragmented final and commits once", report, StringComparison.Ordinal);
        Assert.Contains("PASS dialogue incomplete duplicate and corrupted frames never acknowledge", report, StringComparison.Ordinal);
        Assert.Contains("PASS dialogue streaming deadline cancels pending delivery and keeps one dispatch", report, StringComparison.Ordinal);
        Assert.Contains("PASS dialogue old peers and party chat use one ordinary response", report, StringComparison.Ordinal);
        Assert.Contains("PASS dialogue final HTTP refusal never acknowledges an incomplete turn", report, StringComparison.Ordinal);
        Assert.Contains("PASS dialogue view replaces one provisional line and suppresses stale presentation", report, StringComparison.Ordinal);
        Assert.Equal(25, report.Split('\n').Count(line => line.StartsWith("PASS ", StringComparison.Ordinal)));
        Assert.Contains("PASS closed game scope sends no portrait request", report, StringComparison.Ordinal);
    }
}
