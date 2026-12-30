using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using ALCops.Mcp.Tests.Spikes.EditHost;
using Xunit;
using Xunit.Abstractions;

namespace ALCops.Mcp.Tests.Spikes;

/// <summary>
/// Spike b (D7, D14, D17): a .NET client against a Node server over a Windows named pipe and a Unix
/// socket, with newline-delimited JSON-RPC 2.0. See docs/reference/spikes/b-edit-host-transport.md.
///
/// <para>Every test writes what it measured to the test output, which the trx files of the CI runs keep;
/// the note takes its facts per operating system from there. The messages in it are for WP09, which
/// builds the real client.</para>
/// </summary>
[Trait("Spike", "b")]
public sealed class EditHostTransportSpikeTests : IDisposable
{
    /// <summary>The size of <c>sun_path</c> in bytes. .NET keeps one of them for the terminating null.</summary>
    private static readonly int SunPathSize = OperatingSystem.IsMacOS() ? 104 : 108;

    private static readonly int LongestPathInNet = SunPathSize - 1;

    /// <summary>The default encoder writes <c>é</c> as an escape, which would leave only ASCII for the server to read.</summary>
    private static readonly JsonSerializerOptions RawUtf8 = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly ITestOutputHelper _output;
    private readonly CancellationTokenSource _cts = new(TimeSpan.FromSeconds(60));
    private readonly string _name = $"alcops-b-{Guid.NewGuid().ToString("N")[..8]}";
    private readonly List<string> _socketFiles = [];

    public EditHostTransportSpikeTests(ITestOutputHelper output)
    {
        _output = output;
        Log("runtime", $"{RuntimeInformation.OSDescription}, {RuntimeInformation.OSArchitecture}, {RuntimeInformation.FrameworkDescription}");
    }

    public void Dispose()
    {
        _cts.Dispose();
        foreach (var file in _socketFiles)
            File.Delete(file);
    }

    // --- 1 and 6. Connect, request, reply, and the token ------------------------------------------

    [NodeFact]
    public async Task ARequestGetsItsReply()
    {
        var endpoint = Endpoint();
        using var server = await NodeServer.ListenAsync(endpoint, _output);
        await using var stream = await ConnectAsync(endpoint);
        Log("connected", $"{stream.GetType().Name} to {endpoint}");

        var reply = await RequestAsync(stream, 1, "echo", new JsonObject { ["text"] = "één\nregel" });

        Assert.Equal("2.0", (string?)reply["jsonrpc"]);
        Assert.Equal(1, (int?)reply["id"]);
        Assert.Equal("één\nregel", (string?)reply["result"]!["text"]);
    }

    /// <summary>
    /// A message larger than one read or one pipe buffer still arrives as one line, both ways. The accents
    /// go as raw UTF-8, and the repeated text is 13 bytes, so among chunks of any power of two up to 64 KB
    /// there is one that ends inside an é. Over every client class, with a read already waiting while the
    /// request is written.
    /// </summary>
    [NodeFact]
    public async Task ALargeMessageArrivesAsOneLine()
    {
        const string Part = "één regels ";
        Assert.Equal(13, Encoding.UTF8.GetByteCount(Part));
        var text = string.Concat(Enumerable.Repeat(Part, 100_000));
        var sent = LineOf(1, "echo", new JsonObject { ["text"] = text });
        Assert.True(sent.AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)) >= 0, "The text is not on the wire as raw UTF-8.");

        foreach (var client in Clients)
        {
            var endpoint = Endpoint(client.Name);
            using var server = await NodeServer.ListenAsync(endpoint, _output);
            await using var stream = await client.ConnectAsync(endpoint, _cts.Token);

            var watch = Stopwatch.StartNew();
            var first = await RequestAsync(stream, 1, "echo", new JsonObject { ["text"] = text });
            var second = await RequestAsync(stream, 2, "echo", new JsonObject { ["text"] = "after" });
            Log($"{client.Name}: large message", $"{text.Length} characters in {sent.Length} bytes there and back, then a small one, in {watch.ElapsedMilliseconds} ms");

            Assert.Equal(text, (string?)first["result"]!["text"]);
            Assert.Equal(2, (int?)second["id"]);
            Assert.Equal("after", (string?)second["result"]!["text"]);
        }
    }

    [NodeFact]
    public async Task TheHandshakeCarriesTheTokenOfTheEnvironmentVariable()
    {
        foreach (var client in Clients)
        {
            var endpoint = Endpoint(client.Name);
            var token = Guid.NewGuid().ToString("N");
            using var server = await NodeServer.ListenAsync(endpoint, _output, token);
            await using var stream = await client.ConnectAsync(endpoint, _cts.Token);

            var reply = await RequestAsync(stream, 1, "handshake", new JsonObject { ["protocolVersion"] = 1 });
            Log($"{client.Name}: handshake", reply["result"]!.ToJsonString().Replace(token, "<token>"));

            Assert.Equal(1, (int?)reply["result"]!["protocolVersion"]);
            Assert.Equal(token, (string?)reply["result"]!["token"]);
        }

        // It only went to the child: the test process, and any other child, doesn't have it.
        Assert.Null(Environment.GetEnvironmentVariable(NodeServer.TokenVariable));
    }

    // --- 2. A bare name against a full path -------------------------------------------------------

    /// <summary>
    /// .NET puts a bare name in the temporary folder, which is TMPDIR when that is set. So it's
    /// <c>/tmp/CoreFxPipe_</c> on a Linux without TMPDIR, and a folder per user on macOS.
    /// </summary>
    [UnixNodeFact]
    public async Task OnUnixABareNameIsAFileInTheTemporaryFolder()
    {
        var mapped = Track(Path.Combine(Path.GetTempPath(), $"CoreFxPipe_{_name}"));
        using var server = await NodeServer.ListenAsync(mapped, _output);

        await using var pipe = new NamedPipeClientStream(".", _name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(10_000, _cts.Token);
        Log("a bare name in .NET", $"{_name} -> {mapped} (TMPDIR={Environment.GetEnvironmentVariable("TMPDIR") ?? "not set"})");

        Assert.Equal("ok", await EchoAsync(pipe, "ok"));
    }

    /// <summary>Node takes a bare name as a path relative to its working directory, so the two don't meet.</summary>
    [UnixNodeFact]
    public async Task OnUnixNodeAndNetDisagreeOnABareName()
    {
        var folder = Directory.CreateTempSubdirectory("alcops-b-").FullName;
        try
        {
            using var server = await NodeServer.ListenAsync(_name, _output, workingDirectory: folder);
            Assert.Equal([Path.Combine(folder, _name)], Directory.GetFileSystemEntries(folder));

            await using var pipe = new NamedPipeClientStream(".", _name, PipeDirection.InOut, PipeOptions.Asynchronous);
            var exception = await RecordAsync("a bare name that Node listens on", () => pipe.ConnectAsync(500, _cts.Token));

            Assert.IsType<TimeoutException>(exception);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>With a full path, NamedPipeClientStream reaches the socket too, so one class can serve every system.</summary>
    [UnixNodeFact]
    public async Task OnUnixNamedPipeClientStreamTakesAFullPath()
    {
        var endpoint = Endpoint();
        using var server = await NodeServer.ListenAsync(endpoint, _output);
        Log("the socket file", $"{endpoint}, mode {(OperatingSystem.IsWindows() ? "" : File.GetUnixFileMode(endpoint))}");

        await using var pipe = new NamedPipeClientStream(".", endpoint, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(10_000, _cts.Token);

        Assert.Equal("ok", await EchoAsync(pipe, "ok"));
    }

    /// <summary>Node needs the <c>\\.\pipe\</c> prefix; .NET adds it, and doesn't accept it in the name.</summary>
    [WindowsNodeFact]
    public async Task OnWindowsNetTakesOnlyTheBareName()
    {
        using var server = await NodeServer.ListenAsync(PipePrefix + _name, _output);

        await using var full = new NamedPipeClientStream(".", PipePrefix + _name, PipeDirection.InOut, PipeOptions.Asynchronous);
        var exception = await RecordAsync(@"the full \\.\pipe\ name in .NET", () => full.ConnectAsync(500, _cts.Token));
        Assert.IsType<TimeoutException>(exception);

        await using var bare = new NamedPipeClientStream(".", _name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await bare.ConnectAsync(10_000, _cts.Token);
        Assert.Equal("ok", await EchoAsync(bare, "ok"));
    }

    [WindowsNodeFact]
    public async Task OnWindowsNodeCannotListenOnABareName()
    {
        using var server = await NodeServer.TryListenAsync(_name, _output);

        Assert.False(server.IsListening);
        Assert.Equal("EACCES", (string?)server.Outcome["code"]);
    }

    // --- 3. A socket path that is too long --------------------------------------------------------

    /// <summary>
    /// .NET refuses the path before it connects, so the error is not a SocketException. Its message names
    /// the size of <c>sun_path</c> as the limit, and the real limit is one byte less.
    /// </summary>
    [UnixNodeFact]
    public void ATooLongSocketPathIsRefusedByNetBeforeItConnects()
    {
        var longest = Enumerable.Range(90, 40).Last(length => Record.Exception(() => new UnixDomainSocketEndPoint(PathOf(length))) is null);
        Log("longest path in .NET", $"{longest} bytes (sun_path is {SunPathSize})");

        var exception = Record.Exception(() => new UnixDomainSocketEndPoint(PathOf(longest + 1)));
        LogException("UnixDomainSocketEndPoint with one byte more", exception);
        Assert.Contains($"between 1 and {SunPathSize} characters", Assert.IsType<ArgumentOutOfRangeException>(exception).Message);

        // Bytes count, not characters: an é is two.
        var accented = PathOf(longest - 1) + "é";
        Assert.Equal(longest, accented.Length);
        Assert.IsType<ArgumentOutOfRangeException>(Record.Exception(() => new UnixDomainSocketEndPoint(accented)));

        Assert.Equal(LongestPathInNet, longest);
    }

    [UnixNodeFact]
    public async Task ATooLongPathInNamedPipeClientStreamFailsInTheSameWay()
    {
        await using var pipe = new NamedPipeClientStream(".", PathOf(LongestPathInNet + 1), PipeDirection.InOut, PipeOptions.Asynchronous);
        var exception = await RecordAsync("NamedPipeClientStream with one byte more", () => pipe.ConnectAsync(500, _cts.Token));

        Assert.IsType<ArgumentOutOfRangeException>(exception);
    }

    [UnixNodeFact]
    public async Task TheLongestPathOfNetWorks()
    {
        var endpoint = Track(PathOf(LongestPathInNet));
        using var server = await NodeServer.ListenAsync(endpoint, _output);
        await using var stream = await ConnectAsync(endpoint);

        Assert.Equal("ok", await EchoAsync(stream, "ok"));
    }

    /// <summary>Node takes one byte more than .NET, so a server can listen where no .NET client can connect.</summary>
    [UnixNodeFact]
    public async Task NodeListensOnAPathThatIsOneByteTooLongForNet()
    {
        var endpoint = Track(PathOf(SunPathSize));
        using var server = await NodeServer.ListenAsync(endpoint, _output);
        Assert.True(File.Exists(endpoint));

        var exception = await RecordAsync("connect to a path that Node listens on", () => ConnectAsync(endpoint));
        Assert.IsType<ArgumentOutOfRangeException>(exception);
    }

    /// <summary>Beyond the size of <c>sun_path</c>, Node fails on Linux and still listens on macOS, up to 253 bytes.</summary>
    [UnixNodeFact]
    public async Task NodeOnAPathLongerThanSunPath()
    {
        int[] lengths = [SunPathSize + 1, SunPathSize + 2, 128, 200, 250, 252, 253, 254, 255, 256];
        var outcomes = new List<(int Length, string Outcome)>();
        foreach (var length in lengths)
        {
            var endpoint = Track(PathOf(length));
            using var server = await NodeServer.TryListenAsync(endpoint, _output);
            var files = Directory.GetFileSystemEntries("/tmp", _name + "*").Select(file => file.Length);
            // Under its full name: a path that was cut short would listen too.
            Assert.True(!server.IsListening || File.Exists(endpoint), $"Node listens, but there is no socket file of {length} bytes.");
            outcomes.Add((length, server.IsListening ? "listening" : (string)server.Outcome["code"]!));
            Log($"Node with {length} bytes", $"{outcomes[^1].Outcome}, socket files of {string.Join(", ", files)} bytes");
        }

        var longestInNode = OperatingSystem.IsMacOS() ? 253 : SunPathSize;
        Assert.All(outcomes, outcome => Assert.Equal(outcome.Length <= longestInNode ? "listening" : "EINVAL", outcome.Outcome));
    }

    // --- 4. The socket file of a server that is gone ----------------------------------------------

    [UnixNodeFact]
    public async Task AKilledServerLeavesASocketFileThatBlocksTheNextOne()
    {
        var endpoint = Endpoint();
        using (var crashed = await NodeServer.ListenAsync(endpoint, _output))
            crashed.Kill();
        Assert.True(File.Exists(endpoint));

        var exception = await RecordAsync("Socket: connect to a stale socket file", () => ConnectAsync(endpoint));
        Assert.Equal(SocketError.ConnectionRefused, Assert.IsAssignableFrom<SocketException>(exception).SocketErrorCode);

        // NamedPipeClientStream tries again when it's refused, so it doesn't tell this from a missing file.
        await using (var pipe = new NamedPipeClientStream(".", endpoint, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            var watch = Stopwatch.StartNew();
            exception = await RecordAsync("NamedPipeClientStream: connect to a stale socket file, time-out 500 ms", () => pipe.ConnectAsync(500, _cts.Token));
            Log("NamedPipeClientStream: gave up after", $"{watch.ElapsedMilliseconds} ms");
            Assert.IsType<TimeoutException>(exception);
        }

        using (var refused = await NodeServer.TryListenAsync(endpoint, _output))
            Assert.Equal("EADDRINUSE", (string?)refused.Outcome["code"]);

        // Neither side removes it: the next server has to.
        Assert.True(File.Exists(endpoint));
        File.Delete(endpoint);
        using var next = await NodeServer.ListenAsync(endpoint, _output);
        await using var stream = await ConnectAsync(endpoint);
        Assert.Equal("ok", await EchoAsync(stream, "ok"));
    }

    /// <summary>EADDRINUSE says nothing about whether the other server lives, so only a connect tells them apart.</summary>
    [NodeFact]
    public async Task ARunningServerAlsoBlocksASecondOne()
    {
        var endpoint = Endpoint();
        using var first = await NodeServer.ListenAsync(endpoint, _output);
        using var second = await NodeServer.TryListenAsync(endpoint, _output);

        Assert.False(second.IsListening);
        Assert.Equal("EADDRINUSE", (string?)second.Outcome["code"]);
        await using var stream = await ConnectAsync(endpoint);
        Assert.Equal("ok", await EchoAsync(stream, "ok"));
    }

    [WindowsNodeFact]
    public async Task OnWindowsThePipeEndsWithItsServer()
    {
        var endpoint = Endpoint();
        using (var crashed = await NodeServer.ListenAsync(endpoint, _output))
            crashed.Kill();

        using var next = await NodeServer.ListenAsync(endpoint, _output);
        await using var stream = await ConnectAsync(endpoint);
        Assert.Equal("ok", await EchoAsync(stream, "ok"));
    }

    /// <summary><c>server.close()</c> removes the file; ending the process without it doesn't.</summary>
    [UnixNodeFact]
    public async Task OnlyAClosedServerRemovesItsSocketFile()
    {
        foreach (var (method, remains) in new[] { ("close", false), ("exit", true) })
        {
            var endpoint = Endpoint(method);
            using var server = await NodeServer.ListenAsync(endpoint, _output);
            await using (var stream = await ConnectAsync(endpoint))
                await SendAsync(stream, 1, method);
            await server.WaitForExitAsync();
            Log($"the socket file after {method}", File.Exists(endpoint) ? "still there" : "gone");

            Assert.Equal(remains, File.Exists(endpoint));
        }
    }

    // --- 5. A server that is gone -----------------------------------------------------------------

    /// <summary>The read ends without an exception: "0 bytes" is what a client has to treat as gone.</summary>
    [NodeFact]
    public async Task AServerKilledWhileTheClientWaitsEndsTheRead()
    {
        foreach (var client in Clients)
        {
            var endpoint = Endpoint(client.Name);
            using var server = await NodeServer.ListenAsync(endpoint, _output);
            await using var stream = await client.ConnectAsync(endpoint, _cts.Token);
            await SendAsync(stream, 1, "silence");
            // Only when the server has read the request is nothing left in its buffer (see the next test).
            Assert.Equal("silent", (string?)(await ReadMessageAsync(stream))!["method"]);
            var read = stream.ReadAsync(new byte[1], _cts.Token).AsTask();
            Assert.False(read.IsCompleted);

            server.Kill();
            var count = await read;
            Log($"{client.Name}: read when the server is killed", $"{count} bytes, no exception");
            Assert.Equal(0, count);

            var exception = await RecordAsync($"{client.Name}: write after that", () => SendAsync(stream, 2, "echo"));
            Assert.IsType<IOException>(exception);
        }
    }

    /// <summary>When the server dies with a request it hasn't read, the systems differ.</summary>
    [NodeFact]
    public async Task AServerKilledWithAnUnreadRequestEndsTheRead()
    {
        foreach (var client in Clients)
        {
            var endpoint = Endpoint(client.Name);
            using var server = await NodeServer.ListenAsync(endpoint, _output);
            await using var stream = await client.ConnectAsync(endpoint, _cts.Token);
            await SendAsync(stream, 1, "stall");
            Assert.Equal("stalled", (string?)(await ReadMessageAsync(stream))!["method"]);
            await SendAsync(stream, 2, "echo");
            var read = stream.ReadAsync(new byte[1], _cts.Token).AsTask();
            Assert.False(read.IsCompleted);

            server.Kill();
            var count = -1;
            var exception = await RecordAsync(
                $"{client.Name}: read when the server is killed with an unread request", async () => count = await read);
            if (exception is null)
                Log("bytes", $"{count}");

            if (OperatingSystem.IsLinux())
                Assert.Equal(SocketError.ConnectionReset, Assert.IsType<SocketException>(Assert.IsType<IOException>(exception).InnerException).SocketErrorCode);
            else
                Assert.Equal((null, 0), (exception, count));
        }
    }

    [UnixNodeFact]
    public async Task OnUnixAConnectWithoutAServerIsASocketException()
    {
        var exception = await RecordAsync("connect without a socket file", () => ConnectAsync(Endpoint()));

        // .NET turns "no such file" (ENOENT) into this one.
        Assert.Equal(SocketError.AddressNotAvailable, Assert.IsAssignableFrom<SocketException>(exception).SocketErrorCode);
    }

    /// <summary>NamedPipeClientStream keeps trying until its time-out; without one it waits forever.</summary>
    [NodeFact]
    public async Task ANamedPipeConnectWithoutAServerTimesOut()
    {
        var name = OperatingSystem.IsWindows() ? _name : Endpoint();
        await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        var exception = await RecordAsync("NamedPipeClientStream without a server", () => pipe.ConnectAsync(500, _cts.Token));
        Assert.IsType<TimeoutException>(exception);

        await using var patient = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        using var stop = new CancellationTokenSource();
        var connect = patient.ConnectAsync(stop.Token);
        await Task.Delay(1000, _cts.Token);
        Assert.False(connect.IsCompleted);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connect);
    }

    // --- The client -------------------------------------------------------------------------------

    private const string PipePrefix = @"\\.\pipe\";

    /// <summary>Where Node listens: a pipe on Windows, a socket in the temporary folder elsewhere.</summary>
    private string Endpoint(string suffix = "") =>
        OperatingSystem.IsWindows() ? PipePrefix + _name + suffix : Track(Path.Combine(Path.GetTempPath(), _name + suffix));

    /// <summary>A socket path of exactly <paramref name="length"/> bytes. In /tmp, because TMPDIR alone is half the limit on macOS.</summary>
    private string PathOf(int length) => $"/tmp/{_name}-".PadRight(length, 'x');

    private string Track(string socketFile)
    {
        _socketFiles.Add(socketFile);
        return socketFile;
    }

    /// <summary>The ways to connect on this system. The first is the one <see cref="ConnectAsync"/> takes.</summary>
    private static readonly (string Name, Func<string, CancellationToken, Task<Stream>> ConnectAsync)[] Clients =
        OperatingSystem.IsWindows()
            ? [(nameof(NamedPipeClientStream), ConnectPipeAsync)]
            : [(nameof(Socket), ConnectSocketAsync), (nameof(NamedPipeClientStream), ConnectPipeAsync)];

    private Task<Stream> ConnectAsync(string endpoint) => Clients[0].ConnectAsync(endpoint, _cts.Token);

    private static async Task<Stream> ConnectPipeAsync(string endpoint, CancellationToken ct)
    {
        var name = OperatingSystem.IsWindows() ? endpoint[PipePrefix.Length..] : endpoint;
        var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync(10_000, ct);
            return pipe;
        }
        catch
        {
            await pipe.DisposeAsync();
            throw;
        }
    }

    private static async Task<Stream> ConnectSocketAsync(string endpoint, CancellationToken ct)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(endpoint), ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private async Task SendAsync(Stream stream, int id, string method, JsonObject? parameters = null) =>
        await stream.WriteAsync(LineOf(id, method, parameters), _cts.Token);

    /// <summary>The bytes of one request, with its newline.</summary>
    private static byte[] LineOf(int id, string method, JsonObject? parameters)
    {
        var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters };
        return Encoding.UTF8.GetBytes(request.ToJsonString(RawUtf8) + "\n");
    }

    private async Task<JsonObject> RequestAsync(Stream stream, int id, string method, JsonObject? parameters = null)
    {
        // Not one after the other: with a large message both sides would wait for the other to read.
        var reply = ReadMessageAsync(stream);
        await SendAsync(stream, id, method, parameters);
        return await reply ?? throw new EndOfStreamException("The server closed the connection.");
    }

    private async Task<string?> EchoAsync(Stream stream, string text) =>
        (string?)(await RequestAsync(stream, 1, "echo", new JsonObject { ["text"] = text }))["result"]!["text"];

    /// <summary>Reads one line. The server sends one message at a time, so nothing follows the newline.</summary>
    private async Task<JsonObject?> ReadMessageAsync(Stream stream)
    {
        using var line = new MemoryStream();
        var buffer = new byte[64 * 1024];
        int count;
        while ((count = await stream.ReadAsync(buffer, _cts.Token)) > 0)
        {
            line.Write(buffer, 0, count);
            if (buffer[count - 1] == (byte)'\n')
                return JsonNode.Parse(line.ToArray())!.AsObject();
        }

        return null;
    }

    // --- What was measured ------------------------------------------------------------------------

    private async Task<Exception?> RecordAsync(string what, Func<Task> action)
    {
        var exception = await Record.ExceptionAsync(action);
        LogException(what, exception);
        return exception;
    }

    private void LogException(string what, Exception? exception)
    {
        _output.WriteLine(exception is null ? $"{what}: no exception" : $"{what}:");
        for (var current = exception; current is not null; current = current.InnerException)
        {
            var codes = current is SocketException socket ? $" [{socket.SocketErrorCode}, native {socket.NativeErrorCode}]" : "";
            _output.WriteLine($"    {current.GetType().FullName} (0x{current.HResult:X8}){codes}: {current.Message}");
        }
    }

    private void Log(string what, string value) => _output.WriteLine($"{what}: {value}");
}
