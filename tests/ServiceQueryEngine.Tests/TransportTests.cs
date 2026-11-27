using System.Net;
using System.Net.Sockets;
using System.Text;
using ServiceQueryEngine;

namespace ServiceQueryEngine.Tests;

public sealed class TransportTests
{
    [Fact]
    public async Task ArtsoftUsesObservedChallengeAndExactXmlWithoutRetries()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var timeout = new CancellationTokenSource(
            TimeSpan.FromSeconds(10));
        var userVar = "SQE_TEST_USER_" + Guid.NewGuid().ToString("N");
        var passVar = "SQE_TEST_PASS_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(userVar, "test-user");
        Environment.SetEnvironmentVariable(passVar, "test-password");
        try
        {
            var server = Serve(listener, timeout.Token);
            var endpoint = new EndpointSettings
            {
                BaseUrl = "http://" + listener.LocalEndpoint,
                UsernameVariable = userVar,
                PasswordVariable = passVar,
                Database = "TEST",
                WorkDate = "20260101"
            };
            var op = new Operation("fixture", "xml", OperationKind.ReadOnly,
                FindingStatus.VERIFIED, "<r/>", [], [], "artsoft",
                "POST", "fixture");
            var response = await new HttpQueryTransport().SendAsync(op,
                "<r/>", endpoint, timeout.Token);
            var requests = await server;
            Assert.Equal("<r/>", response.Body);
            Assert.Contains("GET /login HTTP/1.1", requests[0]);
            Assert.Contains("name: test-user", requests[0]);
            Assert.Contains("DBName: TEST", requests[0]);
            Assert.Contains("POST /fixture HTTP/1.1", requests[1]);
            Assert.Contains("digest: " + HttpQueryTransport.ArtsoftDigest(
                "test-user", "test-password", "test-challenge"), requests[1]);
            Assert.EndsWith("<r/>", requests[1]);
        }
        finally
        {
            Environment.SetEnvironmentVariable(userVar, null);
            Environment.SetEnvironmentVariable(passVar, null);
        }
    }

    private static async Task<string[]> Serve(TcpListener listener,
        CancellationToken token)
    {
        var requests = new List<string>();
        for (var index = 0; index < 2; index++)
        {
            using var client = await listener.AcceptTcpClientAsync(token);
            await using var stream = client.GetStream();
            requests.Add(await ReadRequest(stream, token));
            var response = "HTTP/1.1 200 OK\r\nConnection: close\r\n" +
                "Digest: test-challenge\r\nContent-Length: 4\r\n\r\n<r/>";
            await stream.WriteAsync(Encoding.UTF8.GetBytes(response), token);
        }
        return requests.ToArray();
    }

    private static async Task<string> ReadRequest(NetworkStream stream,
        CancellationToken token)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8,
            leaveOpen: true);
        var request = new StringBuilder();
        var length = 0;
        string? line;
        while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync(token)))
        {
            request.AppendLine(line);
            if (line.StartsWith("Content-Length:",
            StringComparison.OrdinalIgnoreCase))
            {
                length = int.Parse(line.Split(':')[1]);
            }
        }
        var body = new char[length];
        if (length > 0) { await reader.ReadBlockAsync(body, token); }
        return request.Append(body).ToString();
    }
}
