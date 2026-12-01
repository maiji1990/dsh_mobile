using System.Text.Json;
using DshMobile.Core.Network;

namespace DshMobile.Runtime.Network;

/// <summary>Stable codes of the source configuration (surfaced to the UI; never mapped to success).</summary>
public static class SourceConfigCodes
{
    public const string Ok = "OK";
    public const string Corrupt = "NET_CONFIG_CORRUPT";
    public const string WriteFailed = "NET_CONFIG_WRITE_FAILED";
}

/// <summary>What <see cref="SourceConfigStore.Read"/> found: the usable config and, when it had to recover, why.</summary>
public sealed record SourceConfigReadResult(NetworkMirrorConfig Config, string? Code)
{
    public bool Recovered => Code is not null;
}

/// <summary>
/// Durable source configuration (<c>files/dshmobile-runtime/network-sources.json</c>, schema 1). It is a cache of user
/// choices, never a trust anchor: a corrupt file falls back to the built-in defaults and is kept aside as
/// <c>.corrupt</c> instead of being silently discarded.
/// </summary>
public sealed class SourceConfigStore(RuntimeLayout layout)
{
    public const string FileName = "network-sources.json";

    public string FilePath => Path.Combine(layout.HostStateDir, FileName);

    public string CorruptPath => FilePath + ".corrupt";

    /// <summary>
    /// One process-wide gate for this file: the settings coordinator (user edits) and the probe run (latencies) write
    /// from different threads and different store instances, and a shared <c>.tmp</c> + rename would otherwise fail
    /// with a sharing violation (<see cref="SourceConfigCodes.WriteFailed"/> on a perfectly valid edit).
    /// </summary>
    private static readonly object WriteGate = new();

    /// <summary>Attempts of one atomic write before giving up (a reader can hold the target open for a few ms).</summary>
    private const int WriteAttempts = 3;

    /// <summary>Reads the config; never throws. Unknown fields are ignored, unknown schema falls back to defaults.</summary>
    public SourceConfigReadResult Read()
    {
        var path = FilePath;
        if (!File.Exists(path))
        {
            return new SourceConfigReadResult(NetworkMirrorConfig.Default, null);
        }
        try
        {
            // Share write/delete so an atomic replace can land while this read is in flight; the parser then sees
            // either the old or the new bytes, never a truncated file.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new JsonException("root is not an object");
            }
            var schema = Int(root, "schema") ?? 0;
            if (schema != NetworkMirrorConfig.CurrentSchema)
            {
                throw new JsonException("unsupported schema " + schema);
            }
            var allowLan = Bool(root, "allowInsecureLan") ?? false;
            var auto = Bool(root, "autoProbe") ?? true;
            var proxy = ReadProxy(root);
            var npm = ReadSources(root, "npm", SourceKind.Npm, allowLan);
            var github = ReadSources(root, "github", SourceKind.GitHub, allowLan);
            var config = new NetworkMirrorConfig(
                AutoProbe: auto,
                Npm: npm.Count > 0 ? npm : BuiltInSources.Npm,
                GitHub: github.Count > 0 ? github : BuiltInSources.GitHub,
                Proxy: proxy,
                PinnedNpm: Str(root, "pinnedNpm"),
                PinnedGitHub: Str(root, "pinnedGitHub"),
                LastProbeUtc: Time(root, "lastProbeUtc"),
                AllowInsecureLan: allowLan);
            return new SourceConfigReadResult(config, null);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or FormatException or InvalidOperationException)
        {
            SetAsideCorrupt(path);
            return new SourceConfigReadResult(NetworkMirrorConfig.Default, SourceConfigCodes.Corrupt);
        }
    }

    /// <summary>Atomically writes the config; returns null on success or a stable code. Never throws.</summary>
    public string? Write(NetworkMirrorConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        byte[] payload;
        try
        {
            Directory.CreateDirectory(layout.HostStateDir);
            payload = Serialize(config);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return SourceConfigCodes.WriteFailed;
        }

        lock (WriteGate)
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    var tmp = FilePath + ".tmp";
                    using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        fs.Write(payload);
                        fs.Flush(flushToDisk: true);
                    }
                    File.Move(tmp, FilePath, overwrite: true);
                    return null;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // A reader may hold the target open for a few milliseconds; retry instead of failing the edit.
                    if (attempt >= WriteAttempts)
                    {
                        return SourceConfigCodes.WriteFailed;
                    }
                    Thread.Sleep(10 * attempt);
                }
            }
        }
    }

    private static byte[] Serialize(NetworkMirrorConfig config)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteNumber("schema", NetworkMirrorConfig.CurrentSchema);
            w.WriteBoolean("autoProbe", config.AutoProbe);
            w.WriteBoolean("allowInsecureLan", config.AllowInsecureLan);
            WriteSources(w, "npm", config.Npm);
            WriteSources(w, "github", config.GitHub);
            if (config.Proxy is { } proxy)
            {
                w.WriteStartObject("proxy");
                w.WriteBoolean("enabled", proxy.Enabled);
                if (proxy.Url is not null)
                {
                    w.WriteString("url", proxy.Url);
                }
                w.WriteEndObject();
            }
            if (config.PinnedNpm is not null)
            {
                w.WriteString("pinnedNpm", config.PinnedNpm);
            }
            if (config.PinnedGitHub is not null)
            {
                w.WriteString("pinnedGitHub", config.PinnedGitHub);
            }
            if (config.LastProbeUtc is { } at)
            {
                w.WriteString("lastProbeUtc", at.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            }
            w.WriteEndObject();
        }
        return ms.ToArray();
    }

    private void SetAsideCorrupt(string path)
    {
        try
        {
            File.Move(path, CorruptPath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void WriteSources(Utf8JsonWriter w, string name, IReadOnlyList<SourceEndpoint> sources)
    {
        w.WriteStartArray(name);
        foreach (var s in sources)
        {
            w.WriteStartObject();
            w.WriteString("id", s.Id);
            w.WriteString("name", s.Name);
            w.WriteString("kind", s.Kind == SourceKind.Npm ? "npm" : "github");
            w.WriteString("baseUrl", s.BaseUrl);
            w.WriteString("mode", s.Mode switch
            {
                SourceRouteMode.PrefixProxy => "prefix",
                SourceRouteMode.MirrorBase => "mirror",
                _ => "direct",
            });
            w.WriteBoolean("official", s.IsOfficial);
            w.WriteBoolean("builtIn", s.IsBuiltIn);
            w.WriteBoolean("enabled", s.Enabled);
            w.WriteBoolean("requiresAuthentication", s.RequiresAuthentication);
            if (s.LastKnownLatencyMs is { } latency)
            {
                w.WriteNumber("lastKnownLatencyMs", latency);
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private static NetworkProxyConfig? ReadProxy(JsonElement root)
    {
        if (!root.TryGetProperty("proxy", out var p) || p.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        return new NetworkProxyConfig(Bool(p, "enabled") ?? false, Str(p, "url"));
    }

    private static List<SourceEndpoint> ReadSources(JsonElement root, string name, SourceKind kind, bool allowLan)
    {
        var list = new List<SourceEndpoint>();
        if (!root.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return list;
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }
            var id = Str(item, "id");
            var baseUrl = Str(item, "baseUrl");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(baseUrl) || !seen.Add(id))
            {
                continue;
            }
            if (!TryParseMode(Str(item, "mode"), out var mode))
            {
                continue;
            }
            var validation = SourceRoutingPolicy.ValidateCustomEndpoint(baseUrl, allowLan);
            if (!validation.Ok)
            {
                continue;
            }
            list.Add(new SourceEndpoint(
                id!,
                Str(item, "name") ?? id!,
                kind,
                validation.NormalizedUrl ?? baseUrl!,
                mode,
                IsOfficial: Bool(item, "official") ?? false,
                IsBuiltIn: Bool(item, "builtIn") ?? false,
                Enabled: Bool(item, "enabled") ?? true,
                RequiresAuthentication: Bool(item, "requiresAuthentication") ?? false)
            {
                LastKnownLatencyMs = Int(item, "lastKnownLatencyMs"),
            });
        }
        return list;
    }

    private static bool TryParseMode(string? raw, out SourceRouteMode mode)
    {
        switch (raw)
        {
            case "direct":
                mode = SourceRouteMode.Direct;
                return true;
            case "prefix":
                mode = SourceRouteMode.PrefixProxy;
                return true;
            case "mirror":
                mode = SourceRouteMode.MirrorBase;
                return true;
            default:
                mode = SourceRouteMode.Direct;
                return false;
        }
    }

    private static string? Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool? Bool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    private static int? Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;

    private static DateTimeOffset? Time(JsonElement element, string name) =>
        Str(element, name) is { } text
        && DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var at)
            ? at
            : null;
}
