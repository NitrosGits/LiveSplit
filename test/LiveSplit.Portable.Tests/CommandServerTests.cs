using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LiveSplit.Model;
using LiveSplit.Server;
using Xunit;

namespace LiveSplit.Portable.Tests;

public class CommandServerTests
{
    private bool busy;

    private CommandServer Server(RunSession session, int port = 0)
    {
        return new CommandServer(session, command => Task.FromResult(command()), () => busy, () => false, port, true);
    }

    private sealed class Client : IDisposable
    {
        private readonly TcpClient client = new();
        private readonly StreamReader reader;
        private readonly StreamWriter writer;

        public Client(int port)
        {
            client.Connect(IPAddress.Loopback, port);
            client.ReceiveTimeout = 5000;
            reader = new StreamReader(client.GetStream());
            writer = new StreamWriter(client.GetStream()) { NewLine = "\r\n", AutoFlush = true };
        }

        public void Send(string command) => writer.WriteLine(command);

        public string Ask(string command)
        {
            Send(command);
            return reader.ReadLine();
        }

        public string Read() => reader.ReadLine();

        public void Dispose() => client.Dispose();
    }

    [Fact]
    public void CommandsDriveTheTimer()
    {
        RunSession session = RunSession.CreateEmpty();
        using CommandServer server = Server(session);
        server.StartTcp();
        using var client = new Client(server.Port);

        client.Send("nonsense");
        client.Send("getsplitname");
        client.Send("starttimer");

        Assert.Equal("Running", client.Ask("getcurrenttimerphase"));
        Assert.Equal("pong", client.Ask("ping"));
        Assert.Equal("False", client.Ask("savesplits"));
        client.Send("reset");
        Assert.Equal("NotRunning", client.Ask("getcurrenttimerphase"));
        Assert.Equal(1, session.Run.AttemptCount);
    }

    [Fact]
    public async Task WorksOverANamedPipe()
    {
        string name = "LS" + Guid.NewGuid().ToString("N")[..8];
        using CommandServer server = Server(RunSession.CreateEmpty());
        server.StartPipe(name);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var pipe = new System.IO.Pipes.NamedPipeClientStream(".", name, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
        await pipe.ConnectAsync(timeout.Token);
        using var reader = new StreamReader(pipe);
        using var writer = new StreamWriter(pipe) { NewLine = "\r\n", AutoFlush = true };

        await writer.WriteLineAsync("starttimer");
        await writer.WriteLineAsync("getcurrenttimerphase");

        Assert.Equal("Running", await reader.ReadLineAsync(timeout.Token));
        Assert.True(server.PipeOpen);
        server.StopPipe();
        Assert.False(server.PipeOpen);
    }

    [Fact]
    public void WithoutAHostThereIsNothingToAnswerWith()
    {
        using CommandServer server = Server(RunSession.CreateEmpty());
        server.StartTcp();
        using var client = new Client(server.Port);

        Assert.Equal("-", client.Ask("getlayoutpath"));
        Assert.Equal("-", client.Ask("getautosplitterpath"));
        Assert.Equal("False", client.Ask("autosplitteractivated"));
        Assert.Equal("False", client.Ask("switchsplits /x.lss"));
        Assert.Equal("-", client.Ask("getsplitsscreenshot"));
    }

    [Fact]
    public void TheHostDoesTheWorkOnlyItCanDo()
    {
        string shot = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".png");
        var saved = new System.Collections.Generic.List<string>();
        bool? hotkeys = null;
        string profile = "Default";
        using CommandServer server = Server(RunSession.CreateEmpty());
        server.Host = new ServerHost
        {
            LayoutPath = () => "/l/mine.lsl",
            SaveLayout = path => { saved.Add("layout " + path); return true; },
            SaveSplits = path => { saved.Add("splits " + path); return path == null || path.Contains("good"); },
            SwitchSplits = path => path == "/ok.lss",
            Screenshot = () => [1, 2, 3],
            AutoSplitterPath = () => "/a.wasm",
            SetGlobalHotkeys = on => hotkeys = on,
            HotkeyProfile = () => profile,
            SwitchHotkeyProfile = name => { if (name != "My Run") return false; profile = name; return true; },
        };
        server.StartTcp();
        using var client = new Client(server.Port);

        Assert.Equal("/l/mine.lsl", client.Ask("getlayoutpath"));
        Assert.Equal("/a.wasm", client.Ask("getautosplitterpath"));
        Assert.Equal("True", client.Ask("autosplitteractivated"));
        Assert.Equal("True", client.Ask("savelayout"));
        Assert.Equal("False", client.Ask("savelayoutas /l/x.txt"));
        Assert.Equal("True", client.Ask("savelayoutas /l/x.lsl"));
        Assert.Equal("True", client.Ask("savesplits"));
        Assert.Equal("True", client.Ask("savesplitsas /s/good.lss"));
        Assert.Equal("False", client.Ask("savesplitsas /s/good.txt"));
        Assert.Equal("False", client.Ask("savesplitsas /s/bad.lss"));
        Assert.Equal("True", client.Ask("switchsplits /ok.lss"));
        Assert.Equal("False", client.Ask("switchsplits /no.lss"));
        Assert.Equal("data:image/png;base64,AQID", client.Ask("getsplitsscreenshot"));
        Assert.Equal("True", client.Ask($"savesplitsscreenshot {shot}"));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(shot));
        client.Send("enableglobalhotkeys");
        Assert.Equal("pong", client.Ask("ping"));
        Assert.True(hotkeys);
        Assert.Equal("Default", client.Ask("gethotkeyprofile"));
        client.Send("switchhotkeyprofile Other");
        Assert.Equal("Default", client.Ask("gethotkeyprofile"));
        client.Send("switchhotkeyprofile My Run");
        Assert.Equal("My Run", client.Ask("gethotkeyprofile"));
        Assert.Equal(["layout ", "layout /l/x.lsl", "splits ", "splits /s/good.lss", "splits /s/bad.lss"], saved);
        File.Delete(shot);
    }

    [Fact]
    public void WhileBusyOnlyQuestionsAreAnswered()
    {
        using CommandServer server = Server(RunSession.CreateEmpty());
        server.StartTcp();
        using var client = new Client(server.Port);
        busy = true;

        client.Send("starttimer");

        Assert.Equal("NotRunning", client.Ask("getcurrenttimerphase"));
        Assert.Equal("False", client.Ask("savesplits"));
    }

    [Theory]
    [InlineData(ServerType.TCP)]
    [InlineData(ServerType.Websocket)]
    public void APortInUseIsReported(ServerType type)
    {
        var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        try
        {
            using CommandServer server = Server(RunSession.CreateEmpty(), ((IPEndPoint)other.LocalEndpoint).Port);

            Exception thrown = Record.Exception(type == ServerType.TCP ? server.StartTcp : server.StartWs);

            Assert.True(thrown is SocketException or HttpListenerException, thrown?.ToString() ?? "Nothing was thrown.");
            Assert.Equal(ServerType.Off, server.ServerState);
        }
        finally
        {
            other.Stop();
        }
    }

    [Fact]
    public void ConnectionsFollowTheSessionAndCloseWithTheServer()
    {
        using CommandServer server = Server(RunSession.CreateEmpty());
        server.StartTcp();
        using var client = new Client(server.Port);
        Assert.Equal("1", client.Ask("getsplitcount"));
        RunSession next = RunSession.CreateEmpty();
        next.Run.AddSegment("Second");

        server.Follow(next);

        Assert.Equal("2", client.Ask("getsplitcount"));
        server.Stop();
        Assert.Equal(ServerType.Off, server.ServerState);
        try
        {
            Assert.Null(client.Read());
        }
        catch (IOException ex) when (ex.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset })
        {
        }
    }

    [Fact]
    public async Task WorksOverAWebSocket()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        using CommandServer server = Server(RunSession.CreateEmpty(), port);
        server.StartWs();
        using var socket = new ClientWebSocket();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/livesplit"), timeout.Token);

        foreach (string command in new[] { "starttimer", "getcurrenttimerphase" })
        {
            await socket.SendAsync(Encoding.UTF8.GetBytes(command), WebSocketMessageType.Text, true, timeout.Token);
        }

        var buffer = new byte[256];
        var received = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), timeout.Token);
        Assert.Equal("Running", Encoding.UTF8.GetString(buffer, 0, received.Count));
        server.Stop();
    }
}
