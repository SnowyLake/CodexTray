using System.Buffers;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using ZstdSharp;

namespace CodexTray.Core;

public sealed partial class TokenCostCollector
{
    private const int k_CodexCacheVersion = 14;
    private enum CodexServiceTier { Standard, Fast, Ultrafast }
    private enum CodexKind { Metadata, Start, Stop, Context, Settings, Input, Output, Request, Snapshot }

    private sealed record CodexRow(CodexKind Kind, DateTimeOffset? Time, string? Model = null, string? TurnId = null, string? ResponseId = null, string? Parent = null,
                                   TokenCounterSignature? Last = null, TokenCounterSignature? Total = null, CodexServiceTier Tier = CodexServiceTier.Standard);
    private sealed record CodexFile(FileFingerprint File, long Offset, string Guard, DateTimeOffset? LastTime, List<CodexRow> Rows, CodexRow? Tail);
    private sealed record CodexDiskCache(int Version, Dictionary<string, CodexFile> Files);

    private readonly Lock m_CodexCacheLock = new();
    private readonly string? m_CodexCachePath;
    private readonly Dictionary<string, CodexFile> m_CodexFiles = new(StringComparer.OrdinalIgnoreCase);
    private bool m_CodexCacheLoaded;
    private bool m_CodexCacheDirty;
    private long m_NextCodexSave;

    private static readonly JsonSerializerOptions s_CacheJson = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        RespectNullableAnnotations = true,
    };

    private void RefreshCodexFiles(List<string[]> groups, CancellationToken cancellationToken)
    {
        if (!m_CodexCacheLoaded && m_CodexCachePath != null)
        {
            m_CodexCacheLoaded = true;
            try
            {
                using FileStream file = File.OpenRead(m_CodexCachePath);
                using GZipStream gzip = new(file, CompressionMode.Decompress);
                if (JsonSerializer.Deserialize<CodexDiskCache>(gzip, s_CacheJson) is { Version: k_CodexCacheVersion, Files: not null } disk)
                {
                    foreach (var (key, entry) in disk.Files)
                    {
                        if (entry?.Rows?.TrueForAll(row => row != null) == true)
                        {
                            m_CodexFiles[key] = entry;
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            {
                // The source logs can rebuild a missing or obsolete cache.
            }
        }

        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (string path in groups.SelectMany(paths => paths))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string key = LogicalCodexSessionPath(path);
            seen.Add(key);
            m_CodexFiles.TryGetValue(key, out CodexFile? previous);
            if (!TryGetFileFingerprint(path, out long length, out DateTime modified))
            {
                continue;
            }

            FileFingerprint file = new(path, length, modified);
            if (previous?.File == file)
            {
                continue;
            }

            try
            {
                m_CodexFiles[key] = ReadCodexFile(file, previous, cancellationToken);
                m_CodexCacheDirty = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ZstdException)
            {
                // Keep the last complete read until the source can be opened and decoded again.
            }
        }

        foreach (string key in m_CodexFiles.Keys.Where(key => !seen.Contains(key)).ToArray())
        {
            m_CodexFiles.Remove(key);
            m_CodexCacheDirty = true;
        }

        if (m_CodexCacheDirty && m_CodexCachePath != null && Environment.TickCount64 >= m_NextCodexSave)
        {
            m_NextCodexSave = Environment.TickCount64 + 300_000;
            try
            {
                AtomicFile.WriteStream(m_CodexCachePath, stream =>
                {
                    using GZipStream gzip = new(stream, CompressionLevel.Fastest, leaveOpen: true);
                    JsonSerializer.Serialize(gzip, new CodexDiskCache(k_CodexCacheVersion, m_CodexFiles), s_CacheJson);
                });
                m_CodexCacheDirty = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A read-only installation can still use its in-memory cache.
            }
        }
    }

    private static CodexFile ReadCodexFile(FileFingerprint file, CodexFile? previous, CancellationToken cancellationToken)
    {
        using FileStream stream = new(file.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        bool compressed = IsCompressedCodexSession(file.Path);
        if (compressed && file.Length == 0)
        {
            throw new InvalidDataException("Empty zstd frame.");
        }

        long offset = 0;
        List<CodexRow> rows = [];
        DateTimeOffset? lastTime = null;
        if (!compressed && previous != null && previous.File.Path == file.Path && file.Length > previous.File.Length &&
            previous.Offset > 0 && previous.Offset <= previous.File.Length && ReadGuard(stream, previous.Offset) == previous.Guard)
        {
            offset = previous.Offset;
            lastTime = previous.LastTime;
            rows.AddRange(previous.Rows);
        }

        stream.Position = offset;
        using DecompressionStream? zstd = compressed ? new DecompressionStream(stream) : null;
        Stream content = zstd ?? (Stream)stream;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        var partial = new ArrayBufferWriter<byte>();
        CodexRow? tail;
        try
        {
            int count;
            while ((count = content.Read(buffer)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ReadOnlySpan<byte> remaining = buffer.AsSpan(0, count);
                int end;
                while ((end = remaining.IndexOf((byte)'\n')) >= 0)
                {
                    ReadOnlySpan<byte> line = remaining[..end];
                    if (partial.WrittenCount != 0)
                    {
                        partial.Write(line);
                        line = partial.WrittenSpan;
                    }

                    if (ProjectCodexLine(line, ref lastTime) is { } row)
                    {
                        rows.Add(row);
                    }
                    offset += line.Length + 1;
                    partial.ResetWrittenCount();
                    remaining = remaining[(end + 1)..];
                }
                partial.Write(remaining);
            }

            // WHY: A valid unterminated row is visible now, but the writer can still extend or replace it.
            DateTimeOffset? tailTime = lastTime;
            tail = ProjectCodexLine(partial.WrittenSpan, ref tailTime);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return new CodexFile(file, offset, compressed ? "" : ReadGuard(stream, offset), lastTime, rows, tail);
    }

    private static string ReadGuard(FileStream stream, long offset)
    {
        Span<byte> bytes = stackalloc byte[(int)Math.Min(64, offset)];
        stream.Position = offset - bytes.Length;
        stream.ReadExactly(bytes);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private sealed record LogLine(DateTimeOffset? Timestamp, string? Type, LogPayload? Payload);
    private sealed record LogPayload(string? Type, string? Role, string? Model, string? TurnId, string? ResponseId, JsonElement Usage, JsonElement Info, JsonElement ThreadSettings,
                                     string? Id, string? SessionId, string? ForkedFromId, JsonElement Source);
    private static readonly JsonSerializerOptions s_CodexLogJson = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private static CodexRow? ProjectCodexLine(ReadOnlySpan<byte> line, ref DateTimeOffset? lastTime)
    {
        if (line.StartsWith("\uFEFF"u8))
        {
            line = line[3..];
        }
        if (line.IsEmpty)
        {
            return null;
        }

        try
        {
            // The UTF-8 serializer skips unbound fields, including tool output, images and message content.
            if (JsonSerializer.Deserialize<LogLine>(line, s_CodexLogJson) is not { Payload: { } p } row)
            {
                return null;
            }
            DateTimeOffset? time = row.Timestamp;
            if (lastTime == null || time > lastTime)
            {
                lastTime = time;
            }

            switch (row.Type)
            {
                case "session_meta":
                    string parent = p.ForkedFromId ?? GetString(GetObject(GetObject(p.Source, "subagent"), "thread_spawn"), "parent_thread_id");
                    if (parent.Length == 0 && p.SessionId != p.Id)
                    {
                        parent = p.SessionId ?? "";
                    }
                    return new(CodexKind.Metadata, time, Parent: parent);
                case "turn_context":
                    return new(CodexKind.Context, time, p.Model, p.TurnId);
                case "token_usage_record" when ReadCounterSignature(p.Usage) is { } usage:
                    return new(CodexKind.Request, time, p.Model, p.TurnId, p.ResponseId, Last: usage);
                case "compacted":
                    return new(CodexKind.Stop, time);
                case "response_item" when p.Type == "reasoning" || p.Type == "message" && p.Role == "assistant" || p.Type?.EndsWith("_call", StringComparison.Ordinal) == true:
                    return new(CodexKind.Output, time);
                case "response_item" when p.Type is "function_call_output" or "custom_tool_call_output" || p.Type == "message" && p.Role is "user" or "developer" or "system":
                case "event_msg" when p.Type == "user_message":
                    return new(CodexKind.Input, time);
                case "event_msg" when p.Type == "task_started":
                    return new(CodexKind.Start, time, TurnId: p.TurnId);
                case "event_msg" when p.Type is "task_complete" or "turn_aborted" or "context_compacted" or "error":
                    return new(CodexKind.Stop, time);
                case "event_msg" when p.Type == "thread_settings_applied" && p.ThreadSettings.ValueKind == JsonValueKind.Object:
                    var tier = GetString(p.ThreadSettings, "service_tier") switch
                    {
                        "priority" or "fast" => CodexServiceTier.Fast,
                        "ultrafast" => CodexServiceTier.Ultrafast,
                        _ => CodexServiceTier.Standard,
                    };
                    return new(CodexKind.Settings, time, Tier: tier);
                case "event_msg" when p.Type == "token_count":
                    var last = ReadCounterSignature(GetObject(p.Info, "last_token_usage"));
                    var total = ReadCounterSignature(GetObject(p.Info, "total_token_usage"));
                    string model = GetString(p.Info, "model");
                    return last == null && total == null ? null : new(CodexKind.Snapshot, time, model.Length > 0 ? model : GetString(p.Info, "model_name"), p.TurnId, Last: last, Total: total);
                default:
                    return null;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}
