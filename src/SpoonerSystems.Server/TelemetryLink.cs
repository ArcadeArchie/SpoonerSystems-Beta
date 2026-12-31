using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using Grpc.Core;
using Client = Sc.Game.Telemetry.V1.GameTelemetryService.GameTelemetryServiceClient;

namespace SpoonerSystems.Server;

internal sealed class TelemetryLink(ServerOptions options, GameFiles files, Dashboard state)
{
    private readonly Lock gate = new();
    // The 0.2.6 settings file uses these exact bytes as DPAPI optional entropy.
    private static readonly byte[] Entropy = "SpoonerSystems telemetry link"u8.ToArray();
    private readonly string path = Path.Combine(options.Data, "telemetry-link.dat");
    private CancellationTokenSource revision = new();
    private string host = "";
    private string? typed;
    private Session? active;
    internal sealed class Session(Client client, Metadata headers, CancellationToken token)
    {
        public Client Client => client;
        public Metadata Headers => headers;
        public CancellationToken Token => token;
    }

    private static bool Valid(string? code) => code is { Length: > 0 and <= 200 } && code.All(c => c is >= '!' and <= '~');

    private static bool Local(string value) => value is "" or "localhost" or "127.0.0.1" or "::1";
    private bool Allowed(string value)
    {
        if (Local(value)) return true;
        if (options.Test || !IPAddress.TryParse(value, out var ip) || ip.ToString() != value) return false;
        return ip.IsIPv6UniqueLocal || ip.GetAddressBytes() is [10, _, _, _] or [192, 168, _, _] or [172, >= 16 and <= 31, _, _];
    }

    public void Map(RouteGroupBuilder api)
    {
        if (File.Exists(path))
        {
            try
            {
                var data = JsonNode.Parse(File.ReadAllBytes(path)) as JsonObject;
                if (data?["host"].Text() is string h)
                {
                    if (!Allowed(h)) throw new FormatException();
                    host = h;
                }
                if (OperatingSystem.IsWindows() && data?["code"].Text() is { Length: > 0 } blob)
                {
                    var value = Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(blob), Entropy,
                        DataProtectionScope.CurrentUser));
                    if (Valid(value)) typed = value;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or JsonException or FormatException) { }
        }
        api.MapGet("/telemetry/link", Describe);
        api.Write("/telemetry/link", Change);
    }

    private IResult Change(JsonObject request)
    {
        CancellationTokenSource previous;
        lock (gate)
        {
            var next = request["host"].Text()?.Trim().Trim('[', ']').ToLowerInvariant() ?? host;
            if (!Allowed(next)) return Results.Ok(new { error = "Use localhost or a private IP address." });
            // A saved credential belongs to one machine.
            var value = next == host || Local(host) && Local(next) ? typed : null;
            if (request["clear"] is JsonValue clear && clear.TryGetValue<bool>(out var reset) && reset) value = null;
            else if (request["code"] != null)
            {
                var input = request["code"].Text()?.Trim();
                if (input == null || input != "" && !Valid(input)) return Results.Ok(new { error = "Invalid passphrase." });
                if (input != "") value = input;
            }
            try
            {
                if (!OperatingSystem.IsWindows()) return Results.Ok(new { error = "Windows account storage unavailable." });
                var code = value == null ? "" : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value),
                    Entropy, DataProtectionScope.CurrentUser));
                Files.Replace(path, JsonSerializer.SerializeToUtf8Bytes(new { host = next, code }));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
            {
                return Results.Ok(new { error = "Could not save telemetry settings." });
            }
            host = next;
            typed = value;
            previous = revision;
            revision = new();
            active = null;
            state.Connection("waiting");
        }
        previous.Cancel();
        return Describe();
    }

    private string? GameCode()
    {
        if (!Local(host)) return null;
        foreach (var dir in files.ProfileDirectories())
        {
            try
            {
                using var reader = XmlReader.Create(GameOptions.AttributesPath(dir), new XmlReaderSettings { MaxCharactersInDocument = 4194304 });
                var code = XElement.Load(reader).Descendants("Attr")
                    .FirstOrDefault(a => (string?)a.Attribute("name") == "GameTelemetryPassphrase")?.Attribute("value")?.Value.Trim();
                if (Valid(code)) return code;
            }
            catch (Exception e) when (e is IOException or XmlException or UnauthorizedAccessException) { }
        }
        return null;
    }

    private string[] Targets()
    {
        var address = Local(host) ? "127.0.0.1" : host.Contains(':') ? $"[{host}]" : host;
        IEnumerable<int> ports = options.TelemetryPorts;
        if (!Local(host)) ports = ports.Where(port => port != 50051);
        else if (options.Test ? options.TelemetryPorts.Length == 0 : Environment.GetEnvironmentVariable("SPOONER_TELEMETRY_PORTS") == null)
        {
            // In test mode the unpinned link is descriptive only. Never expand a fixture's connection list.
            ports = [50051, 2942];
            if (files.LocalTelemetryPort() is int port) ports = ports.Append(port);
            ports = ports.Concat([2943, 2944, 2945]);
        }
        return ports.Distinct().Select(port => $"{address}:{port}").ToArray();
    }

    private IResult Describe()
    {
        lock (gate)
        {
            var (status, addr, error, _) = state.LinkStatus();
            return Results.Ok(new { host, typed = typed != null, @using = GameCode() != null ? "game" : typed != null ? "typed" : null,
                status, addr, error, targets = Targets() });
        }
    }

    public (string[] Targets, Metadata Headers, CancellationToken Changed, string Refusal) Settings()
    {
        lock (gate)
        {
            var headers = new Metadata();
            var game = GameCode();
            if ((game ?? typed) is string code) headers.Add("authorization", "Bearer " + code);
            var refusal = game != null ? "the game refused the passphrase it has saved" :
                typed != null ? "the game refused the typed passphrase" : "the game wants its telemetry passphrase";
            return (Targets(), headers, revision.Token, refusal);
        }
    }

    public void SetSession(Session? value)
    {
        lock (gate) active = value;
    }

    public Session? Current()
    {
        lock (gate) return state.LinkStatus().Build == "5.0" ? active : null;
    }
}
