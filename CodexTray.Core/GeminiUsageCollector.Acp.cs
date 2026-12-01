using System.ComponentModel;
using System.Text.Json;

namespace CodexTray.Core;

public sealed partial class GeminiUsageCollector
{
    private static async Task<string?> TryReadAcpTierAsync(string executable, CancellationToken cancellationToken)
    {
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(6));
        try
        {
            var result = await RunCliAsync(executable, "acp --stdio --disable-telemetry --include-default-customizations=false --log-file NUL", ReadTierAsync, deadline.Token).ConfigureAwait(false);
            // A verified reply survives a slow CLI exit. CollectDashboardAsync still propagates caller cancellation.
            return result.Reply;
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or Win32Exception or JsonException or InvalidOperationException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async Task<string?> ReadTierAsync(StreamWriter input, StreamReader output, StreamReader error)
    {
        Task drainError = error.BaseStream.CopyToAsync(Stream.Null);
        try
        {
            return await ReadAcpTierAsync(input, output).ConfigureAwait(false);
        }
        finally
        {
            input.Close();
            await drainError.ConfigureAwait(false);
        }
    }

    private static async Task<string?> ReadAcpTierAsync(StreamWriter input, StreamReader output)
    {
        var capabilities = new { _meta = new { antigravity = new { tier = true } } };
        JsonElement init = await RequestAcpAsync(input, output, 1, "initialize", new { protocolVersion = 1, clientCapabilities = capabilities }).ConfigureAwait(false);
        JsonElement methods = Property(init, "authMethods");
        JsonElement version = Property(init, "protocolVersion");
        if (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int protocolVersion) || protocolVersion != 1
            || Property(AntigravityMetadata(Property(init, "agentCapabilities")), "tier").ValueKind != JsonValueKind.True
            || methods.ValueKind != JsonValueKind.Array || !methods.EnumerateArray().Any(IsPersonalAgentAuth))
        {
            return null;
        }

        JsonElement result = await RequestAcpAsync(input, output, 2, "authenticate", new { methodId = "oauth-personal" }).ConfigureAwait(false);
        JsonElement tier = Property(AntigravityMetadata(result), "tier");
        string name = StringProperty(tier, "name").Trim();
        return name.Length is > 0 and <= 64 && !name.Any(char.IsControl) && !name.Contains('@') && !name.Contains("://", StringComparison.Ordinal) ? name : null;
    }

    private static JsonElement AntigravityMetadata(JsonElement item) => Property(Property(item, "_meta"), "antigravity");

    private static bool IsPersonalAgentAuth(JsonElement method)
    {
        JsonElement type = Property(method, "type");
        return StringProperty(method, "id") == "oauth-personal" && (type.ValueKind == JsonValueKind.Undefined || (type.ValueKind == JsonValueKind.String && type.ValueEquals("agent")));
    }

    private static async Task<JsonElement> RequestAcpAsync(StreamWriter input, StreamReader output, int id, string method, object parameters)
    {
        string request = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters });
        await input.WriteLineAsync(request).ConfigureAwait(false);
        while (await output.ReadLineAsync().ConfigureAwait(false) is string line)
        {
            using JsonDocument document = JsonDocument.Parse(line);
            JsonElement message = document.RootElement;
            if (StringProperty(message, "jsonrpc") != "2.0")
            {
                return default;
            }

            JsonElement responseId = Property(message, "id");
            if (Property(message, "method").ValueKind != JsonValueKind.Undefined)
            {
                if (responseId.ValueKind == JsonValueKind.Undefined)
                {
                    continue;
                }
                // The tray never services agent requests (terminal, browser or file access).
                return default;
            }

            JsonElement result = Property(message, "result");
            return responseId.ValueKind == JsonValueKind.Number && responseId.TryGetInt32(out int received) && received == id
                && result.ValueKind == JsonValueKind.Object && Property(message, "error").ValueKind == JsonValueKind.Undefined ? result.Clone() : default;
        }
        return default;
    }
}
