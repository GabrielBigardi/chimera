using System.Net;
using System.Net.Sockets;
using System.Text;
using Xunit;

namespace Chimera.Tests;

// std.http against a small local server, so the test needs no network access.
public sealed class HttpTests
{
    private sealed class TestServer : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop = new();
        public int Port { get; }

        public TestServer()
        {
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _ = Task.Run(Accept);
        }

        private async Task Accept()
        {
            while (!stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(stop.Token); }
                catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException or SocketException) { return; }
                _ = Task.Run(() => Serve(client));
            }
        }

        private static async Task Serve(TcpClient client)
        {
            using var _ = client;
            var stream = client.GetStream();
            var received = new List<byte>();
            var buffer = new byte[4096];
            int headerEnd;
            while ((headerEnd = IndexOf(received, "\r\n\r\n"u8.ToArray())) < 0)
            {
                var count = await stream.ReadAsync(buffer);
                if (count == 0) { return; }
                received.AddRange(buffer.AsSpan(0, count).ToArray());
            }
            var head = Encoding.ASCII.GetString(received.GetRange(0, headerEnd).ToArray()).Split("\r\n");
            var (method, path) = (head[0].Split(' ')[0], head[0].Split(' ')[1]);
            var headers = head.Skip(1).Select(line => line.Split(':', 2)).Where(parts => parts.Length == 2)
                .ToDictionary(parts => parts[0].Trim().ToLowerInvariant(), parts => parts[1].Trim());
            var length = headers.TryGetValue("content-length", out var value) ? int.Parse(value, System.Globalization.CultureInfo.InvariantCulture) : 0;
            while (received.Count < headerEnd + 4 + length)
            {
                var count = await stream.ReadAsync(buffer);
                if (count == 0) { break; }
                received.AddRange(buffer.AsSpan(0, count).ToArray());
            }
            var raw = received.Skip(headerEnd + 4).Take(length).ToArray();
            var body = Encoding.UTF8.GetString(raw);
            var (status, extra, text) = path switch
            {
                "/hello" => ("200 OK", "X-Test: yes\r\n", "hello from the test server"),
                "/echo" => ("200 OK", "", $"{method} {headers.GetValueOrDefault("content-type", "none")} {headers.GetValueOrDefault("x-note", "none")} {body}"),
                "/redirect" => ("302 Found", "Location: /hello\r\n", ""),
                "/slow" => ("200 OK", "", "too late"),
                "/size" => ("200 OK", "", $"{raw.Length} bytes, first {(raw.Length > 0 ? raw[0] : -1)}, last {(raw.Length > 0 ? raw[^1] : -1)}"),
                _ => ("404 Not Found", "", "not here")
            };
            if (path == "/slow") { await Task.Delay(3000); }
            var bytes = path == "/binary" ? Enumerable.Range(0, 256).Select(value => (byte)value).ToArray() : Encoding.UTF8.GetBytes(text);
            var response = $"HTTP/1.1 {status}\r\nContent-Type: text/plain; charset=utf-8\r\n{extra}Content-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
            try
            {
                await stream.WriteAsync(Encoding.ASCII.GetBytes(response));
                await stream.WriteAsync(bytes);
            }
            catch (IOException) { }
        }

        private static int IndexOf(List<byte> data, byte[] pattern)
        {
            for (var index = 0; index + pattern.Length <= data.Count; index++)
            {
                var match = true;
                for (var offset = 0; offset < pattern.Length && match; offset++) { match = data[index + offset] == pattern[offset]; }
                if (match) { return index; }
            }
            return -1;
        }

        public void Dispose()
        {
            stop.Cancel();
            listener.Stop();
        }
    }

    [Fact]
    public async Task RequestsReachTheServerAndFailuresAreErrors()
    {
        using var server = new TestServer();
        using var temp = new TemporaryDirectory();
        var source = Path.Combine(temp.Path, "main.chi");
        var program = $$"""
            import std.http

            var base: string = "http://127.0.0.1:{{server.Port}}"

            function show(response: http.Response)
            {
                print("{response.status} {response.ok} [{response.body}] {response.headers["x-test"] ?? "-"} {response.headers["content-type"] ?? "-"}")
            }

            function main()
            {
                try
                {
                    show(http.get(base + "/hello"))
                    show(http.post(base + "/echo", "[1, 2]"))
                    show(http.request("PUT", base + "/echo", body: "café", headers: ["Content-Type": "text/plain", "X-Note": "hi"]))
                    show(http.get(base + "/missing"))
                    show(http.get(base + "/redirect"))
                    var binary := http.get(base + "/binary")
                    print("{binary.bytes.length} {binary.bytes[0]} {binary.bytes[255]} {binary.body.length}")
                    var upload: u8[] = [0, 200, 255]
                    print(http.request("POST", base + "/size", content: upload).body)
                }
                catch (error: http.HttpError)
                {
                    print("unexpected: {error}")
                }
                // Windows tries a port that nobody listens on for two seconds.
                for ((url, limit) in [(base + "/slow", 0.5), ("http://127.0.0.1:1/", 20), ("not a url", 1)])
                {
                    try
                    {
                        http.request("GET", url, timeout: limit)
                    }
                    catch (error: http.HttpError)
                    {
                        switch (error)
                        {
                            .TimedOut(_) => print("timed out")
                            .CouldNotConnect(_, _) => print("could not connect")
                            .InvalidUrl(_) => print("invalid url")
                            .Failed(_, reason) => print("failed: {reason}")
                        }
                    }
                }
            }
            """;
        await File.WriteAllTextAsync(source, program.Replace("\r\n", "\n", StringComparison.Ordinal));
        var result = await TestSupport.Cli(["run", source, .. TestSupport.BuildOptions], temp.Path);
        Assert.True(result.ExitCode == 0, result.Output + result.Error);
        Assert.Equal("""
            200 true [hello from the test server] yes text/plain; charset=utf-8
            200 true [POST application/json none [1, 2]] - text/plain; charset=utf-8
            200 true [PUT text/plain hi café] - text/plain; charset=utf-8
            404 false [not here] - text/plain; charset=utf-8
            200 true [hello from the test server] yes text/plain; charset=utf-8
            256 0 255 256
            3 bytes, first 0, last 255
            timed out
            could not connect
            invalid url

            """.Replace("\r\n", "\n", StringComparison.Ordinal), result.Output);
    }
}
