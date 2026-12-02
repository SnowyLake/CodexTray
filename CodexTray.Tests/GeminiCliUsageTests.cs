using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using CodexTray.Core;

namespace CodexTray.Tests;

internal static class GeminiCliUsageTests
{
    private const string k_FixtureDirectory = "CODEXTRAY_TEST_AGY_DIRECTORY";
    private const string k_Usage = """
        {"status":"SUCCESS","command":{"name":"usage","data":{"groups":[
          {"name":"Gemini Models","buckets":[
            {"id":"gemini-argon-wtu-weekly","remaining_fraction":0.99},
            {"id":"gemini-5h","remaining_fraction":0.725,"reset_time":"2030-05-03T05:30:00Z"},
            {"id":"gemini-weekly","remaining_fraction":0.6,"reset_time":"2030-05-07T02:30:00Z"}]},
          {"name":"Claude and GPT models","buckets":[
            {"id":"3p-weekly","disabled":true,"remaining_fraction":0.9},
            {"id":"3p-weekly","remaining_fraction":0,"reset_time":"2030-05-06T08:00:00Z"},
            {"id":"3p-5h","remaining_fraction":1,"reset_time":"1970-01-01T00:00:00Z"}]}]}}}
        """;

    // The test apphost stands in for agy so pipe handling, argument quoting, cancellation and exit codes are exercised offline.
    internal static int RunFixture(string[] args)
    {
        string? directory = Environment.GetEnvironmentVariable(k_FixtureDirectory);
        if (directory == null)
        {
            return 2;
        }
        if (args is ["--version"])
        {
            File.AppendAllText(Path.Combine(directory, "version-calls"), "v");
            string version = File.ReadAllText(Path.Combine(directory, "version"));
            if (version == "hang")
            {
                File.WriteAllText(Path.Combine(directory, "version-pid"), Environment.ProcessId.ToString());
                Thread.Sleep(Timeout.Infinite);
            }
            Console.WriteLine(version);
            return 0;
        }
        if (args is ["acp", "--stdio", "--disable-telemetry", "--include-default-customizations=false", "--log-file", "NUL"])
        {
            return RunAcpFixture(directory);
        }
        // /usage can try to open a browser before its first read from stdin.
        CheckChildCreationBlocked();
        if (!args.SequenceEqual(["-p", "/usage", "--output-format", "json", "--settings", """{"disableSlashCommands":false}""", "--log-file", "NUL"])
            || !Console.IsInputRedirected || Console.In.Read() != -1 || Environment.GetEnvironmentVariable("AGY_CLI_DISABLE_AUTO_UPDATE") != "true")
        {
            return 2;
        }

        File.WriteAllText(Path.Combine(directory, "usage-pid"), Environment.ProcessId.ToString());
        string response = File.ReadAllText(Path.Combine(directory, "response"));
        if (response == "hang")
        {
            Thread.Sleep(Timeout.Infinite);
        }
        if (response == "auth-error")
        {
            Console.Error.Write("authentication required: private-account@example.test");
            return 1;
        }
        if (response.StartsWith("exit-2 ", StringComparison.Ordinal))
        {
            Console.Error.Write(response[7..]);
            return 2;
        }
        if (response == "signed-out-wait")
        {
            Console.Error.WriteLine("Not logged in. Waiting for browser sign in.");
            Thread.Sleep(Timeout.Infinite);
        }
        Console.Write(response);
        return 0;
    }

    private static int RunAcpFixture(string directory)
    {
        using JsonDocument init = JsonDocument.Parse(Console.ReadLine()!);
        JsonElement parameters = init.RootElement.GetProperty("params");
        Check(init.RootElement.GetProperty("method").GetString() == "initialize" && parameters.GetProperty("protocolVersion").GetInt32() == 1
            && parameters.GetProperty("clientCapabilities").GetProperty("_meta").GetProperty("antigravity").GetProperty("tier").GetBoolean(), "ACP handshake requests tier metadata");
        string response = File.ReadAllText(Path.Combine(directory, "acp-response"));
        Console.WriteLine("""{"jsonrpc":"2.0","method":"notice","params":{}}""");
        Console.WriteLine(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, result = new
        {
            protocolVersion = 1, agentCapabilities = new { _meta = new { antigravity = new { tier = response != "no-capability" } } }, authMethods = new[] { new { id = "oauth-personal" } },
        } }));
        string? line = Console.ReadLine();
        if (line == null)
        {
            return 0;
        }

        using JsonDocument auth = JsonDocument.Parse(line);
        Check(auth.RootElement.GetProperty("method").GetString() == "authenticate" && auth.RootElement.GetProperty("params").GetProperty("methodId").GetString() == "oauth-personal",
              "ACP uses personal OAuth");
        File.WriteAllText(Path.Combine(directory, "auth-pid"), Environment.ProcessId.ToString());
        if (response == "hang")
        {
            Thread.Sleep(Timeout.Infinite);
        }
        if (response == "check-browser-guard")
        {
            CheckChildCreationBlocked();
            response = "Google AI Pro";
        }
        if (response == "delayed-tier")
        {
            Thread.Sleep(TimeSpan.FromSeconds(7));
            response = "Google AI Pro";
        }
        bool slowExit = response == "hang-after-reply";
        if (slowExit)
        {
            response = "Google AI Pro";
        }
        Console.WriteLine(response.StartsWith("Google AI ", StringComparison.Ordinal)
            ? JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 2, result = new { _meta = new { antigravity = new { tier = new { name = response } } } } })
            : response);
        if (slowExit)
        {
            Thread.Sleep(Timeout.Infinite);
        }
        return Console.ReadLine() == null ? 0 : 4;
    }

    private static void CheckChildCreationBlocked()
    {
        try
        {
            using Process launcher = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c exit 0") { UseShellExecute = false, CreateNoWindow = true })!;
            launcher.WaitForExit();
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1816)
        {
            return;
        }
        throw new InvalidOperationException("the CLI must be unable to start a browser helper");
    }

    internal static async Task RunAsync()
    {
        using TempDirectory temp = new();
        string? previous = Environment.GetEnvironmentVariable(k_FixtureDirectory);
        Environment.SetEnvironmentVariable(k_FixtureDirectory, temp.Path);
        try
        {
            string appHost = Path.Combine(AppContext.BaseDirectory, "CodexTray.Tests.exe");
            string executable = Path.Combine(temp.Path, "agy.exe");
            foreach (string file in Directory.EnumerateFiles(AppContext.BaseDirectory).Where(file => Path.GetExtension(file) is ".dll" or ".json"))
            {
                File.Copy(file, Path.Combine(temp.Path, Path.GetFileName(file)));
            }
            string version = Path.Combine(temp.Path, "version");
            string versionCalls = Path.Combine(temp.Path, "version-calls");
            void InstallVersion(string value)
            {
                File.WriteAllText(version, value);
                // An atomic upgrade can preserve both file size and modification time.
                File.Copy(appHost, executable + ".new");
                File.Move(executable + ".new", executable, overwrite: true);
            }
            string response = Path.Combine(temp.Path, "response");
            string pidFile = Path.Combine(temp.Path, "usage-pid");
            string acpResponse = Path.Combine(temp.Path, "acp-response");
            string authPid = Path.Combine(temp.Path, "auth-pid");
            DateTimeOffset now = new(2030, 5, 3, 3, 0, 0, TimeSpan.Zero);
            GeminiUsageCollector collector = new(executable, TimeSpan.FromSeconds(10), () => now);
            InstallVersion("1.4.9");
            File.WriteAllText(acpResponse, "check-browser-guard");
            File.WriteAllText(response, k_Usage);
            GeminiUsageDashboard old = await collector.CollectDashboardAsync();
            Check(!old.Snapshot.IsAvailable && UsageDiagnostics.Category(old.StatusMessage) == "Configuration / pending" && !File.Exists(pidFile), "an old CLI never receives a model prompt");
            InstallVersion("1.5.20");
            Check(ReferenceEquals(old, await collector.CollectDashboardAsync()), "timer respects failure backoff");
            GeminiUsageDashboard result = await collector.CollectDashboardAsync(forceRefresh: true);
            GeminiUsageSnapshot snapshot = result.Snapshot;
            Check(snapshot.IsAvailable && snapshot.GeminiFiveHour is { RemainingPercent: 73, UsedPercent: 27 } && snapshot.GeminiWeekly?.RemainingPercent == 60, "Gemini windows and rounding");
            Check(snapshot.PartnerFiveHour is { RemainingPercent: 100, ResetsAt: 0, ResetLabel: "unknown" } && snapshot.PartnerWeekly?.RemainingPercent == 0, "zero, disabled and unset resets");
            Check(GeminiUsageCollector.BuildPluginUsage(result).Display == "73%", "plugin publishes only the Gemini five-hour window");
            Check(GeminiUsageCollector.FormatResetLabel(snapshot.GeminiFiveHour!, false, now) == "2h30m"
                && GeminiUsageCollector.FormatResetLabel(snapshot.GeminiWeekly!, true, now) == "05-07", "relative and absolute reset labels");
            Check(snapshot.SubscriptionTier == new GeminiSubscriptionTier("Google AI Pro", now), "restricted ACP child returns the explicit named tier");
            File.Delete(authPid);
            File.WriteAllText(acpResponse, "Google AI Ultra (20×)");
            now = now.AddMinutes(1);
            Check((await collector.CollectDashboardAsync()).Snapshot.SubscriptionTier == snapshot.SubscriptionTier && !File.Exists(authPid), "an ordinary timer tick reuses the dated tier");
            Check(File.ReadAllText(versionCalls) == "vv", "a timer refresh uses the checked version of the same executable");
            File.Delete(pidFile);
            Check((await collector.CollectDashboardAsync(forceRefresh: true)).Snapshot.SubscriptionTier?.Name == "Google AI Ultra (20×)" && File.Exists(pidFile)
                && File.ReadAllText(versionCalls) == "vv", "manual refresh rechecks quota and tier without another version process");
            now = now.AddMinutes(30);
            Check((await collector.CollectDashboardAsync()).Snapshot.SubscriptionTier == new GeminiSubscriptionTier("Google AI Ultra (20×)", now), "an expired tier is checked again");

            foreach (string invalidTier in new[] { """{"jsonrpc":"2.0","id":2,"error":{"code":-32603,"message":"private-account@example.test"}}""",
                """{"jsonrpc":"2.0","id":9,"result":{"_meta":{"antigravity":{"tier":{"name":"Google AI Pro"}}}}}""",
                """{"jsonrpc":"2.0","id":2,"result":{"_meta":{"antigravity":{"tier":true}}}}""",
                """{"jsonrpc":"2.0","id":2,"result":{"_meta":{"antigravity":{"tier":{"name":"private-account@example.test"}}}}}""", "not-json" })
            {
                File.WriteAllText(acpResponse, invalidTier);
                GeminiUsageDashboard quotaOnly = await collector.CollectDashboardAsync(forceRefresh: true);
                Check(quotaOnly.Snapshot.SubscriptionTier == null && GeminiUsageCollector.BuildPluginUsage(quotaOnly).Display == "73%" && quotaOnly.StatusMessage == "",
                      "failed tier clears only the badge");
            }

            File.Delete(authPid);
            File.WriteAllText(acpResponse, "no-capability");
            Check((await collector.CollectDashboardAsync(forceRefresh: true)).Snapshot.IsAvailable && !File.Exists(authPid), "unsupported tier capability prevents authentication");
            InstallVersion("1.4.10");
            File.WriteAllText(acpResponse, "Google AI Plus");
            Check((await collector.CollectDashboardAsync(forceRefresh: true)).Snapshot is { IsAvailable: true, SubscriptionTier: null } && !File.Exists(authPid),
                  "the minimum CLI supports quota without ACP");
            File.WriteAllText(response, """{"status":"SUCCESS","command":{"name":"usage","data":{"groups":[]}}}""");
            GeminiUsageDashboard emptyGroups = await collector.CollectDashboardAsync(forceRefresh: true);
            Check(emptyGroups.StatusMessage == "Check subscription account in agy" && UsageDiagnostics.Category(emptyGroups.StatusMessage) == "Configuration / pending",
                  "empty quota directs older CLI users to check their account");
            File.WriteAllText(response, k_Usage);
            File.Delete(pidFile);
            File.WriteAllText(version, "1.4.9");
            File.SetLastWriteTimeUtc(executable, File.GetLastWriteTimeUtc(executable).AddMinutes(1));
            Check((await collector.CollectDashboardAsync(forceRefresh: true)).StatusMessage == "Update Antigravity CLI" && !File.Exists(pidFile),
                  "an in-place downgrade invalidates the cached version before /usage");
            InstallVersion("1.5.20");
            Check((await collector.CollectDashboardAsync(forceRefresh: true)).Snapshot.SubscriptionTier?.Name == "Google AI Plus", "upgraded CLI can provide its tier without restarting");

            const string unsupported = """
                {"status":"SUCCESS","command":{"name":"usage","data":{"groups":[{"buckets":[
                  {"id":"gemini-argon-wtu-weekly","remaining_fraction":0.9},
                  {"id":"gemini-weekly","remaining_amount":100},
                  {"id":"gemini-5h","remaining_fraction":1,"disabled":true}]}]}}}
                """;
            foreach (string invalid in new[] { "not-json", """{"status":"SUCCESS","response":"99%"}""", unsupported })
            {
                File.Delete(authPid);
                File.WriteAllText(response, invalid);
                GeminiUsageDashboard unavailable = await collector.CollectDashboardAsync(forceRefresh: true);
                Check(!unavailable.Snapshot.IsAvailable && GeminiUsageCollector.BuildPluginUsage(unavailable).Display == "N/A", "unrecognized or model output never becomes fresh plugin usage");
                Check(unavailable.Snapshot.SubscriptionTier == null && !File.Exists(authPid), "no login attempt after a failed usage query");
            }

            File.WriteAllText(response, "auth-error");
            collector.ResetState();
            GeminiUsageDashboard failure = await collector.CollectDashboardAsync();
            Check(failure.StatusMessage == "Sign in to Antigravity CLI" && UsageDiagnostics.Category(failure.StatusMessage) == "Authentication", "CLI errors are actionable and redacted");
            foreach (var (error, expected) in new[]
            {
                ("This command is not available with a Gemini API key. See AI Studio.", "Sign in with a subscription account"),
                ("flags provided but not defined: -settings", "Update Antigravity CLI"),
                ("another command error", "Antigravity CLI query failed"),
            })
            {
                File.WriteAllText(response, "exit-2 " + error);
                Check((await collector.CollectDashboardAsync(forceRefresh: true)).StatusMessage == expected, "exit code 2 is classified by the CLI error");
            }
            GeminiUsageCollector missing = new(Path.Combine(temp.Path, "missing.exe"), TimeSpan.FromSeconds(1));
            Check((await missing.CollectDashboardAsync()).StatusMessage == "Install Antigravity CLI", "missing executable is reported separately");

            File.Delete(pidFile);
            InstallVersion("hang");
            await CheckCancellationAsync(collector, Path.Combine(temp.Path, "version-pid"));
            Check(!File.Exists(pidFile), "a cancelled version check never starts a live usage query");

            InstallVersion("1.5.20");
            File.WriteAllText(response, "hang");
            await CheckCancellationAsync(collector, pidFile);

            File.Delete(pidFile);
            GeminiUsageCollector slow = new(executable, TimeSpan.FromSeconds(2), acpTimeout: TimeSpan.FromSeconds(2));
            Check((await slow.CollectDashboardAsync()).StatusMessage == "Usage timed out", "internal timeout is a sanitized failure");
            CheckChildExited(pidFile);
            File.WriteAllText(response, "signed-out-wait");
            Check((await slow.CollectDashboardAsync(forceRefresh: true)).StatusMessage == "Sign in to Antigravity CLI",
                  "a blocked login reports the sign-in needed even if the CLI waits for a browser");
            CheckChildExited(pidFile);

            File.WriteAllText(response, k_Usage);
            File.WriteAllText(acpResponse, "hang");
            await CheckCancellationAsync(collector, authPid);
            File.Delete(authPid);
            GeminiUsageDashboard tierTimeout = await slow.CollectDashboardAsync(forceRefresh: true);
            Check(tierTimeout.Snapshot.SubscriptionTier == null && tierTimeout.Snapshot.IsAvailable, "tier timeout preserves valid quota from the same refresh");
            CheckChildExited(authPid);
            File.WriteAllText(acpResponse, "hang-after-reply");
            Check((await slow.CollectDashboardAsync()).Snapshot.SubscriptionTier?.Name == "Google AI Pro", "the next ordinary refresh retries the timed-out tier and retains the reply despite a slow exit");
            CheckChildExited(authPid);

            File.WriteAllText(acpResponse, "delayed-tier");
            GeminiUsageCollector shortQuota = new(executable, TimeSpan.FromSeconds(2));
            Check((await shortQuota.CollectDashboardAsync()).Snapshot.SubscriptionTier?.Name == "Google AI Pro", "a seven-second ACP reply succeeds independently of the two-second quota timeout");
        }
        finally
        {
            Environment.SetEnvironmentVariable(k_FixtureDirectory, previous);
        }
    }

    private static async Task CheckCancellationAsync(GeminiUsageCollector collector, string pidFile)
    {
        using CancellationTokenSource stop = new();
        Task<GeminiUsageDashboard> pending = collector.CollectDashboardAsync(cancellationToken: stop.Token, forceRefresh: true);
        using CancellationTokenSource startup = new(TimeSpan.FromSeconds(5));
        try
        {
            while (!File.Exists(pidFile) && !pending.IsCompleted)
            {
                await Task.Delay(20, startup.Token);
            }
        }
        finally
        {
            stop.Cancel();
        }

        try
        {
            await pending;
            throw new InvalidOperationException("caller cancellation must propagate");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            CheckChildExited(pidFile);
        }
    }

    private static void CheckChildExited(string path)
    {
        int pid = int.Parse(File.ReadAllText(path));
        try
        {
            using Process process = Process.GetProcessById(pid);
            Check(process.HasExited, "the CLI process must exit before collection completes");
        }
        catch (ArgumentException)
        {
            // The OS has already released the process.
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
