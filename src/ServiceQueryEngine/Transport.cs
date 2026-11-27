using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace ServiceQueryEngine;

public sealed record TransportResponse(string Body, string Format);

public interface IQueryTransport
{
    Task<TransportResponse> SendAsync(Operation operation, string payload,
        EndpointSettings endpoint, CancellationToken cancellationToken);
}

public sealed class HttpQueryTransport : IQueryTransport
{
    public async Task<TransportResponse> SendAsync(Operation operation,
        string payload, EndpointSettings endpoint, CancellationToken token)
    {
        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = System.Net.DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(5)
        };
        using var client = new HttpClient(handler)
        {
            BaseAddress = new Uri(endpoint.BaseUrl.TrimEnd('/') + "/"),
            Timeout = Timeout.InfiniteTimeSpan
        };
        if (operation.Adapter == "artsoft")
        {
            await Authenticate(client, endpoint, token);
        }
        using var request = new HttpRequestMessage(
            new HttpMethod(operation.Method), operation.Path);
        if (operation.Method != "GET")
        {
            request.Content = new StringContent(payload, Encoding.UTF8,
                operation.Format == "xml" ? "text/xml" : "application/json");
        }
        if (operation.Adapter == "http" && endpoint.BearerVariable != null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue(
                "Bearer", Secret(endpoint.BearerVariable));
        }
        using var response = await client.SendAsync(request,
            HttpCompletionOption.ResponseHeadersRead, token);
        Guard.Require(response.IsSuccessStatusCode, "http_error",
            $"Serviço devolveu HTTP {(int)response.StatusCode}.");
        var body = await ReadLimited(response.Content, token);
        return new TransportResponse(body, operation.Format);
    }

    private static async Task Authenticate(HttpClient client,
        EndpointSettings endpoint, CancellationToken token)
    {
        var username = Secret(endpoint.UsernameVariable);
        var password = Secret(endpoint.PasswordVariable);
        using var request = new HttpRequestMessage(HttpMethod.Get, "login");
        request.Headers.Add("name", username);
        AddDatabaseHeaders(request.Headers, endpoint);
        using var response = await client.SendAsync(request,
            HttpCompletionOption.ResponseHeadersRead, token);
        Guard.Require(response.IsSuccessStatusCode &&
            response.Headers.Contains("Digest"), "authentication_failed",
            "O serviço não devolveu um desafio válido.");
        var challenge = response.Headers.GetValues("Digest").Single();
        Guard.Text(challenge, 1024);
        await ReadLimited(response.Content, token);
        client.DefaultRequestHeaders.Add("digest",
            ArtsoftDigest(username, password, challenge));
        client.DefaultRequestHeaders.Add("XmlIndent", "2");
        AddDatabaseHeaders(client.DefaultRequestHeaders, endpoint);
    }

    private static void AddDatabaseHeaders(HttpRequestHeaders headers,
        EndpointSettings endpoint)
    {
        if (endpoint.Database != "") { headers.Add("DBName",
            endpoint.Database); }
        if (endpoint.WorkDate != "") { headers.Add("workDate",
            endpoint.WorkDate); }
    }

    // Compatibility with the inspected connector, not a new password scheme.
    public static string ArtsoftDigest(string user, string password,
        string challenge)
    {
        var parts = new[] { user, password, challenge }.SelectMany(x =>
            SHA1.HashData(Encoding.UTF8.GetBytes(x))).ToArray();
        return Convert.ToHexString(SHA1.HashData(parts)).ToLowerInvariant();
    }

    private static string Secret(string? name)
    {
        var value = name == null
            ? null : Environment.GetEnvironmentVariable(name);
        Guard.Require(!string.IsNullOrEmpty(value), "missing_credential",
            "Credencial não disponível na variável de ambiente configurada.");
        return value!;
    }

    private static async Task<string> ReadLimited(HttpContent content,
        CancellationToken token)
    {
        Guard.Require(content.Headers.ContentLength
            is null or <= Formats.MaxBytes,
            "response_limit",
            "Resposta excede o limite; conteúdo não analisado.");
        await using var stream = await content.ReadAsStreamAsync(token);
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer, token)) > 0)
        {
            Guard.Require(memory.Length + read <= Formats.MaxBytes,
                "response_limit",
            "Resposta excede o limite; conteúdo incompleto.");
            memory.Write(buffer, 0, read);
        }
        return new UTF8Encoding(false, true).GetString(memory.ToArray());
    }
}
