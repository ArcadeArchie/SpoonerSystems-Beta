using System.Text.Json.Nodes;

namespace SpoonerSystems.Server;

// Relay calls can carry diagnostics, so never follow a redirect with their body.
internal sealed class MaintenanceHttp(ServerOptions options) : IDisposable
{
    private readonly HttpClient client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 1024 * 1024
    };

    internal bool Allowed(Uri uri) => uri.UserInfo == "" &&
        (uri.IsLoopback && uri.Scheme == "http" || !options.Test && uri.Scheme == "https");

    internal async Task<JsonObject> Relay(string path, object data, CancellationToken token)
    {
        var root = Environment.GetEnvironmentVariable("SPOONER_RELAY") ?? "https://party.citizenspooner.com";
        var address = new Uri(root.TrimEnd('/') + path);
        if (!Allowed(address)) throw new HttpRequestException("Relay unavailable");
        using var request = new HttpRequestMessage(HttpMethod.Post, address)
        {
            Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(data), System.Text.Encoding.UTF8, "application/json")
        };
        request.Headers.UserAgent.ParseAdd("SpoonerSystems");
        using var response = await client.SendAsync(request, token);
        if (path.StartsWith("/beta/") && (int)response.StatusCode is 403 or 404) return new() { ["on"] = false };
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsByteArrayAsync(token);
        if (body.Length > 65536 || JsonNode.Parse(body) is not JsonObject result)
            throw new InvalidDataException("Invalid relay response");
        return result;
    }

    internal async Task<HttpResponseMessage> Get(Uri address, bool stream, CancellationToken token)
    {
        for (int count = 0; count <= 4 && Allowed(address); count++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.UserAgent.ParseAdd("SpoonerSystems-updater");
            if (!stream) request.Headers.Accept.ParseAdd("application/vnd.github+json");
            var response = await client.SendAsync(request, stream ? HttpCompletionOption.ResponseHeadersRead :
                HttpCompletionOption.ResponseContentRead, token);
            if (response.IsSuccessStatusCode) return response;
            using (response)
            {
                if ((int)response.StatusCode is < 300 or >= 400 || response.Headers.Location == null)
                    response.EnsureSuccessStatusCode();
                address = new Uri(address, response.Headers.Location!);
            }
        }
        throw new HttpRequestException("Invalid release address");
    }

    public void Dispose() => client.Dispose();
}
