using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using LiveSplit.Model;
using Xunit;

namespace LiveSplit.Portable.Tests;

public class Usb2SnesTests
{
    private const string Definitions = """
        {
          "name": "Test Game",
          "autostart": { "active": "1", "address": "0x10", "value": "0x05", "type": "eq" },
          "alias": { "Gone": "Third" },
          "igt": { "active": "1", "framesAddress": "0x20", "secondsAddress": "0x22", "minutesAddress": "0x24", "hoursAddress": "0x26" },
          "definitions": [
            { "name": "First", "address": "0xd870", "value": "0x80", "type": "bit" },
            { "name": "Second", "address": "0xA0", "value": "0xC8", "type": "eq",
              "next": [ { "address": "0x10", "value": "0x13", "type": "eq" }, { "address": "0x100", "value": "0x96", "type": "eq" } ] },
            { "name": "Third", "address": "0x30", "value": "0x0100", "type": "wgte", "more": [ { "address": "0x32", "value": "0x01", "type": "eq" } ] }
          ]
        }
        """;

    private sealed class Memory : IConsoleMemory
    {
        public readonly Dictionary<uint, byte> Bytes = new();
        public int Resets;

        public void Set(uint address, uint value, int size = 1)
        {
            for (int i = 0; i < size; i++)
            {
                Bytes[address + (uint)i] = (byte)(value >> (8 * i));
            }
        }

        public Task<string> Connect() => Task.FromResult<string>(null);

        public Task<List<byte[]>> Read(IReadOnlyList<(uint Address, uint Size)> parts)
            => Task.FromResult(parts.Select(p => Enumerable.Range(0, (int)p.Size).Select(i => Bytes.GetValueOrDefault(p.Address + (uint)i)).ToArray()).ToList());

        public Task Reset()
        {
            Resets++;
            return Task.CompletedTask;
        }

        public void Dispose()
        {
        }
    }

    private static (RunSession Session, Usb2SnesSplitter Splitter, Memory Memory, string File) Setup(string game = "Test Game")
    {
        string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        File.WriteAllText(file, Definitions);
        RunSession session = RunSession.CreateEmpty();
        session.Run.GameName = game;
        session.Run.CategoryName = "Any%";
        session.Run[0].Name = "One";
        session.Run.AddSegment("-Two");
        session.Run.AddSegment("Gone");
        var memory = new Memory();
        var splitter = new Usb2SnesSplitter(() => memory);
        splitter.Follow(session);
        var settings = XElement.Parse($"""
            <Settings><ResetSNES>True</ResetSNES><Games><Game><Name>Test Game</Name><ConfigFile>{file}</ConfigFile>
            <Categories><Category><Name>Any%</Name><Splits>
              <Split><SegmentName>One</SegmentName><AutosplitName>First</AutosplitName></Split>
              <Split><SegmentName>Two</SegmentName><AutosplitName>Second</AutosplitName></Split>
            </Splits></Category></Categories></Game></Games></Settings>
            """);
        splitter.Use(Usb2SnesSettings.From(settings));
        return (session, splitter, memory, file);
    }

    private static async Task Tick(Usb2SnesSplitter splitter)
    {
        await splitter.Poll();
        await Task.Delay(40);
    }

    [Theory]
    [InlineData("bit", 0x82u, 0x80u, true)]
    [InlineData("bit", 0x02u, 0x80u, false)]
    [InlineData("eq", 5u, 5u, true)]
    [InlineData("gt", 5u, 5u, false)]
    [InlineData("lte", 5u, 5u, true)]
    public void ByteConditionsCompareTheByte(string type, uint actual, uint wanted, bool expected)
    {
        var config = Usb2SnesConfig.Parse($$"""{"name":"g","definitions":[{"name":"d","address":"0x1","value":"0x{{wanted:X}}","type":"{{type}}"}]}""");

        Assert.Equal(expected, config.Definitions[0].Check(actual, actual + 0x100));
    }

    [Fact]
    public void WordConditionsCompareBothBytes()
    {
        var config = Usb2SnesConfig.Parse("""{"name":"g","definitions":[{"name":"d","address":"0x1","value":"0x0102","type":"weq"}]}""");

        Assert.True(config.Definitions[0].Check(0x02, 0x0102));
        Assert.False(config.Definitions[0].Check(0x02, 0x0002));
    }

    [Fact]
    public void TheFilesOfTheComponentAreRead()
    {
        var config = Usb2SnesConfig.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "usb2snes-sample.json")));

        Assert.Equal("Super Metroid", config.Game);
        Assert.True(config.AutostartActive);
        Assert.Equal("Bombs", config.NameFor("Ze Bombs"));
        Assert.Contains(config.Definitions, x => x.Name == "Phantoon");
    }

    [Fact]
    public async Task ItStartsAndSplitsAndReadsTheGameTime()
    {
        (RunSession session, Usb2SnesSplitter splitter, Memory memory, string file) = Setup();
        try
        {
            await Tick(splitter);
            Assert.Equal(TimerPhase.NotRunning, session.State.CurrentPhase);

            memory.Set(0x10, 5);
            await Tick(splitter);
            Assert.Equal(TimerPhase.Running, session.State.CurrentPhase);
            Assert.Equal(0, session.State.CurrentSplitIndex);

            memory.Set(0xd870, 0x80);
            memory.Set(0x20, 30, 2);
            memory.Set(0x22, 5, 2);
            memory.Set(0x24, 2, 2);
            memory.Set(0x26, 1, 2);
            await Tick(splitter);
            Assert.Equal(1, session.State.CurrentSplitIndex);
            // The time is of frames, so it is only close.
            Assert.InRange(session.State.Run[0].SplitTime.GameTime.Value.TotalMilliseconds, 3725500 - 5, 3725500 + 5);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task ASplitWithPartsNeedsThemOneAfterTheOther()
    {
        (RunSession session, Usb2SnesSplitter splitter, Memory memory, string file) = Setup();
        try
        {
            memory.Set(0x10, 5);
            await Tick(splitter);
            memory.Set(0xd870, 0x80);
            await Tick(splitter);
            Assert.Equal(1, session.State.CurrentSplitIndex);
            memory.Set(0xd870, 0);

            memory.Set(0xA0, 0xC8);
            await Tick(splitter);
            Assert.Equal(1, session.State.CurrentSplitIndex);
            memory.Set(0x10, 0x13);
            await Tick(splitter);
            Assert.Equal(1, session.State.CurrentSplitIndex);
            memory.Set(0x100, 0x96);
            await Tick(splitter);
            Assert.Equal(2, session.State.CurrentSplitIndex);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task AnAliasAndAnExtraAddressAreUsedAndAResetResetsTheConsole()
    {
        (RunSession session, Usb2SnesSplitter splitter, Memory memory, string file) = Setup();
        try
        {
            session.Timer.Start();
            session.Timer.Split();
            session.Timer.Split();
            memory.Set(0x30, 0x0100, 2);
            await Tick(splitter);
            Assert.Equal(TimerPhase.Running, session.State.CurrentPhase);

            memory.Set(0x32, 1);
            await Tick(splitter);
            Assert.Equal(TimerPhase.Ended, session.State.CurrentPhase);

            session.Timer.Reset();
            await Task.Delay(50);
            Assert.Equal(1, memory.Resets);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task ADifferentGameDoesNothing()
    {
        (RunSession session, Usb2SnesSplitter splitter, Memory memory, string file) = Setup();
        try
        {
            session.Run.GameName = "Other";
            memory.Set(0x10, 5);
            await Tick(splitter);

            Assert.Equal(TimerPhase.NotRunning, session.State.CurrentPhase);
            Assert.Contains("Other", splitter.Status);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void TheSettingsOfALayoutAreRead()
    {
        var settings = Usb2SnesSettings.From(XElement.Parse("""
            <Settings><ResetSNES>False</ResetSNES><Games>
              <Game><Name>Zelda</Name><ConfigFile></ConfigFile><Categories /></Game>
              <Game><Name>Zelda</Name><ConfigFile>D:\a\z.json</ConfigFile><Categories><Category><Name>Any</Name><Splits>
                <Split><SegmentName>A</SegmentName><AutosplitName>X</AutosplitName></Split></Splits></Category></Categories></Game>
            </Games></Settings>
            """));

        Assert.False(settings.ResetSnes);
        Assert.Equal(@"D:\a\z.json", settings.Games["zelda"].ConfigFile);
        Assert.Equal("X", settings.Games["Zelda"].Categories["Any"]["A"]);
    }
}

public class Usb2SnesClientTests
{
    /// <summary>Plays the part of QUsb2Snes: one device, and memory that holds its own address in every byte.</summary>
    private static async Task Serve(System.Net.HttpListener listener, List<string> received)
    {
        System.Net.HttpListenerContext context = await listener.GetContextAsync();
        System.Net.WebSockets.WebSocket socket = (await context.AcceptWebSocketAsync(null)).WebSocket;
        var buffer = new byte[4096];
        while (socket.State == System.Net.WebSockets.WebSocketState.Open)
        {
            System.Net.WebSockets.WebSocketReceiveResult result = await socket.ReceiveAsync(buffer, default);
            if (result.MessageType == System.Net.WebSockets.WebSocketMessageType.Close)
            {
                return;
            }

            string text = System.Text.Encoding.UTF8.GetString(buffer, 0, result.Count);
            received.Add(text);
            var request = System.Text.Json.Nodes.JsonNode.Parse(text);
            string opcode = (string)request["Opcode"];
            if (opcode == "DeviceList")
            {
                await socket.SendAsync(System.Text.Encoding.UTF8.GetBytes("""{"Results":["Emu one"]}"""), System.Net.WebSockets.WebSocketMessageType.Text, true, default);
            }
            else if (opcode == "GetAddress")
            {
                string[] operands = request["Operands"].AsArray().Select(x => (string)x).ToArray();
                var bytes = new List<byte>();
                for (int i = 0; i < operands.Length; i += 2)
                {
                    uint address = Convert.ToUInt32(operands[i], 16), size = Convert.ToUInt32(operands[i + 1], 16);
                    bytes.AddRange(Enumerable.Range(0, (int)size).Select(n => (byte)(address + n)));
                }

                await socket.SendAsync(bytes.ToArray(), System.Net.WebSockets.WebSocketMessageType.Binary, true, default);
            }
        }
    }

    [Fact]
    public async Task ItAttachesToTheFirstDeviceAndReadsTheMemory()
    {
        var listener = new System.Net.HttpListener();
        int port = new Random().Next(30000, 40000);
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var received = new List<string>();
        Task server = Serve(listener, received);
        using var client = new Usb2SnesClient("127.0.0.1", port);

        string problem = await client.Connect();
        List<byte[]> data = await client.Read([(0x10, 2), (0x20, 1)]);

        Assert.Null(problem);
        Assert.Equal(new byte[] { 0x10, 0x11 }, data[0]);
        Assert.Equal(new byte[] { 0x20 }, data[1]);
        Assert.Contains(received, x => x.Contains("\"Attach\"") && x.Contains("Emu one"));
        Assert.Contains(received, x => x.Contains("\"GetAddress\"") && x.Contains("F50010"));
        listener.Abort();
    }

    [Fact]
    public async Task WithoutAServerItSaysSo()
    {
        using var client = new Usb2SnesClient("127.0.0.1", 1);

        Assert.Contains("QUsb2Snes", await client.Connect());
    }
}
