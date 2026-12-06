// The auto splitter of the USB2SNES component (github.com/usb2snes/LiveSplit.USB2SNESSplitter, MIT):
// reads the memory of a SNES through QUsb2Snes and splits when a definition from its JSON file comes true.
// The definition files and the way splits are matched are the same; the protocol part is written anew.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace LiveSplit.Model;

/// <summary>An address and what it has to hold: one definition, or a part of one.</summary>
public sealed class Condition
{
    public string Name { get; private init; }
    public uint Address { get; private init; }
    public uint Value { get; private init; }
    public string Type { get; private init; }
    public IReadOnlyList<Condition> More { get; private init; } = [];
    public IReadOnlyList<Condition> Next { get; private init; } = [];

    /// <summary>How far through <see cref="Next"/> the definition has come.</summary>
    public int Position { get; set; }

    internal static Condition From(JsonNode node, bool nested)
    {
        static uint Hex(JsonNode value)
        {
            string text = ((string)value ?? "").Trim();
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                text = text[2..];
            }

            return text.Length == 0 ? 0 : uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint number) ? number : 0;
        }

        var condition = new Condition
        {
            Name = (string)node["name"],
            Address = Hex(node["address"]),
            Value = Hex(node["value"]),
            Type = (string)node["type"] ?? "",
            More = node["more"] is JsonArray more ? more.Select(x => From(x, true)).ToList() : [],
            Next = node["next"] is JsonArray next ? next.Select(x => From(x, true)).ToList() : [],
        };
        if (nested && (condition.More.Count > 0 || condition.Next.Count > 0))
        {
            throw new NotSupportedException("Nested 'more' and 'next' splits are not supported");
        }

        return condition;
    }

    /// <param name="value">The byte at the address.</param>
    /// <param name="word">The two bytes, the first one being the low one.</param>
    public bool Check(uint value, uint word) => Type switch
    {
        "bit" => (value & Value) != 0,
        "eq" => value == Value,
        "gt" => value > Value,
        "lt" => value < Value,
        "gte" => value >= Value,
        "lte" => value <= Value,
        "wbit" => (word & Value) != 0,
        "weq" => word == Value,
        "wgt" => word > Value,
        "wlt" => word < Value,
        "wgte" => word >= Value,
        "wlte" => word <= Value,
        _ => false,
    };
}

/// <summary>A definition file: the game, what starts the timer, and the ways to split.</summary>
public sealed class Usb2SnesConfig
{
    public string Game { get; private init; }
    public Condition Autostart { get; private init; }
    public bool AutostartActive { get; private init; }
    public bool UsesGameTime { get; private init; }
    public uint[] GameTimeAddresses { get; private init; } = new uint[4];
    public IReadOnlyDictionary<string, string> Alias { get; private init; } = new Dictionary<string, string>();
    public IReadOnlyList<Condition> Definitions { get; private init; } = [];

    public static Usb2SnesConfig Parse(string json)
    {
        JsonNode root = JsonNode.Parse(json, null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        static uint Hex(JsonNode value)
        {
            string text = ((string)value ?? "").Trim();
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                text = text[2..];
            }

            return text.Length == 0 ? 0 : uint.Parse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }

        JsonNode igt = root["igt"];
        return new Usb2SnesConfig
        {
            Game = (string)(root["name"] ?? root["game"]),
            Autostart = root["autostart"] is { } start ? Condition.From(start, false) : null,
            AutostartActive = (string)root["autostart"]?["active"] == "1",
            UsesGameTime = (string)igt?["active"] == "1",
            GameTimeAddresses = igt == null ? new uint[4]
                : [Hex(igt["framesAddress"]), Hex(igt["secondsAddress"]), Hex(igt["minutesAddress"]), Hex(igt["hoursAddress"])],
            Alias = root["alias"] is JsonObject alias ? alias.ToDictionary(x => x.Key, x => (string)x.Value) : new Dictionary<string, string>(),
            Definitions = root["definitions"] is JsonArray list ? list.Select(x => Condition.From(x, false)).ToList() : [],
        };
    }

    /// <summary>The definition of a segment: its own name, or the one an alias gives it.</summary>
    public string NameFor(string segment)
    {
        if (Definitions.Any(x => x.Name == segment))
        {
            return segment;
        }

        return Alias.TryGetValue(segment, out string name) ? name : null;
    }
}

/// <summary>What the USB2SNES component of a layout from Windows was set up with.</summary>
public sealed class Usb2SnesSettings
{
    public bool ResetSnes { get; private init; }

    /// <summary>The definition file of each game, and for each category which definition each segment uses.</summary>
    public IReadOnlyDictionary<string, (string ConfigFile, Dictionary<string, Dictionary<string, string>> Categories)> Games { get; private init; }
        = new Dictionary<string, (string, Dictionary<string, Dictionary<string, string>>)>();

    public static Usb2SnesSettings From(XElement settings)
    {
        var games = new Dictionary<string, (string, Dictionary<string, Dictionary<string, string>>)>(StringComparer.OrdinalIgnoreCase);
        foreach (XElement game in settings.Element("Games")?.Elements("Game") ?? [])
        {
            var categories = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            foreach (XElement category in game.Element("Categories")?.Elements("Category") ?? [])
            {
                var map = new Dictionary<string, string>();
                foreach (XElement split in category.Element("Splits")?.Elements("Split") ?? [])
                {
                    map[((string)split.Element("SegmentName") ?? "").Trim()] = ((string)split.Element("AutosplitName") ?? "").Trim();
                }

                categories[((string)category.Element("Name") ?? "").Trim()] = map;
            }

            string name = ((string)game.Element("Name") ?? "").Trim();
            string file = ((string)game.Element("ConfigFile") ?? "").Trim();
            // The same game can be listed twice, the first one with nothing set up.
            if (!games.TryGetValue(name, out var existing) || string.IsNullOrEmpty(existing.Item1) || categories.Count > existing.Item2.Count)
            {
                games[name] = (file, categories);
            }
        }

        return new Usb2SnesSettings { ResetSnes = string.Equals((string)settings.Element("ResetSNES"), "True", StringComparison.OrdinalIgnoreCase), Games = games };
    }
}

/// <summary>Reads the memory of the console.</summary>
public interface IConsoleMemory : IDisposable
{
    /// <summary>Connects and picks the first device. Null on success, else what is missing.</summary>
    Task<string> Connect();

    /// <summary>The bytes at each address and size, or throws when the connection is gone.</summary>
    Task<List<byte[]>> Read(IReadOnlyList<(uint Address, uint Size)> parts);

    Task Reset();
}

/// <summary>The websocket of QUsb2Snes, which is on port 23074 or on 8080 in older versions.</summary>
public sealed class Usb2SnesClient : IConsoleMemory
{
    // The memory of the SNES is at this address in the space of the server.
    private const uint Work = 0xF50000;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);
    private readonly string host;
    private readonly int[] ports;
    private ClientWebSocket socket;

    public Usb2SnesClient(string host = "localhost", params int[] ports)
    {
        this.host = host;
        this.ports = ports.Length > 0 ? ports : [23074, 8080];
    }

    public async Task<string> Connect()
    {
        Dispose();
        foreach (int port in ports)
        {
            var attempt = new ClientWebSocket();
            try
            {
                using var cancel = new CancellationTokenSource(Timeout);
                await attempt.ConnectAsync(new Uri($"ws://{host}:{port}"), cancel.Token);
                socket = attempt;
                break;
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException)
            {
                attempt.Dispose();
            }
        }

        if (socket == null)
        {
            return "Nothing to connect to. Start QUsb2Snes.";
        }

        await Send("Name", "LiveSplit AutoSplitter");
        await Send("DeviceList");
        List<string> devices = Results(await ReceiveText());
        if (devices.Count == 0)
        {
            return "No device to attach on the QUsb2Snes server";
        }

        await Send("Attach", devices[0]);
        return null;
    }

    public async Task<List<byte[]>> Read(IReadOnlyList<(uint Address, uint Size)> parts)
    {
        var operands = new List<string>();
        foreach ((uint address, uint size) in parts)
        {
            operands.Add((Work + address).ToString("X", CultureInfo.InvariantCulture));
            operands.Add(size.ToString("X", CultureInfo.InvariantCulture));
        }

        await Send("GetAddress", operands.ToArray());
        byte[] data = await ReceiveBinary((int)parts.Sum(x => x.Size));
        var result = new List<byte[]>();
        int at = 0;
        foreach ((_, uint size) in parts)
        {
            result.Add(data[at..(at + (int)size)]);
            at += (int)size;
        }

        return result;
    }

    public Task Reset() => Send("Reset");

    private Task Send(string opcode, params string[] operands)
    {
        string json = new JsonObject
        {
            ["Opcode"] = opcode,
            ["Space"] = "SNES",
            ["Operands"] = new JsonArray(operands.Select(x => (JsonNode)x).ToArray()),
        }.ToJsonString();
        return socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None);
    }

    private static List<string> Results(string json)
        => JsonNode.Parse(json)?["Results"]?.AsArray().Select(x => (string)x).ToList() ?? [];

    private async Task<string> ReceiveText()
    {
        byte[] message = await Receive(WebSocketMessageType.Text);
        return Encoding.UTF8.GetString(message);
    }

    /// <summary>Binary messages may come in pieces, which make up the bytes asked for.</summary>
    private async Task<byte[]> ReceiveBinary(int size)
    {
        var bytes = new List<byte>(size);
        while (bytes.Count < size)
        {
            bytes.AddRange(await Receive(WebSocketMessageType.Binary));
        }

        return bytes.ToArray();
    }

    private async Task<byte[]> Receive(WebSocketMessageType expected)
    {
        using var cancel = new CancellationTokenSource(Timeout);
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer, cancel.Token);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                throw new IOException("The connection was closed.");
            }

            message.Write(buffer, 0, result.Count);
        }
        while (!result.EndOfMessage);

        if (result.MessageType != expected)
        {
            throw new IOException("An unexpected answer from the server.");
        }

        return message.ToArray();
    }

    public void Dispose()
    {
        socket?.Dispose();
        socket = null;
    }
}

/// <summary>
/// Splits the C# timer from what the console memory says. Call <see cref="Poll"/> often, from the thread
/// that owns the timer.
/// </summary>
public sealed class Usb2SnesSplitter : IDisposable
{
    private readonly Func<IConsoleMemory> connect;
    private readonly Func<string, string> findFile;
    private RunSession session;
    private Usb2SnesSettings settings;
    private IConsoleMemory console;
    private Usb2SnesConfig config;
    private string configFor;
    private string[] segments;
    private bool busy;
    private DateTime next = DateTime.MinValue;

    public Usb2SnesSplitter(Func<IConsoleMemory> connect = null, Func<string, string> findFile = null)
    {
        this.connect = connect ?? (() => new Usb2SnesClient());
        this.findFile = findFile ?? (path => path);
    }

    /// <summary>How the connection and the definitions stand, to show to the person. Empty when all is well.</summary>
    public string Status { get; private set; } = "";

    public bool IsActive => settings != null;

    /// <summary>Turns it on with the settings of a layout, or off with null.</summary>
    public void Use(Usb2SnesSettings next)
    {
        settings = next;
        configFor = null;
        config = null;
        if (next == null)
        {
            Disconnect();
            Status = "";
        }
    }

    public void Follow(RunSession next)
    {
        Unsubscribe();
        session = next;
        configFor = null;
        session.Timer.OnStart += Restart;
        session.Timer.OnSplit += Restart;
        session.Timer.OnSkipSplit += Restart;
        session.Timer.OnUndoSplit += Restart;
        session.Timer.OnReset += Reset;
    }

    private void Unsubscribe()
    {
        if (session == null)
        {
            return;
        }

        session.Timer.OnStart -= Restart;
        session.Timer.OnSplit -= Restart;
        session.Timer.OnSkipSplit -= Restart;
        session.Timer.OnUndoSplit -= Restart;
        session.Timer.OnReset -= Reset;
        session = null;
    }

    private void Restart(object sender, EventArgs e)
    {
        if (config == null)
        {
            return;
        }

        foreach (Condition condition in config.Definitions.Append(config.Autostart).Where(x => x != null))
        {
            condition.Position = 0;
        }
    }

    private void Reset(object sender, TimerPhase e)
    {
        Restart(sender, EventArgs.Empty);
        if (console != null && settings?.ResetSnes == true)
        {
            _ = Safely(console.Reset());
        }
    }

    private async Task Safely(Task task)
    {
        try
        {
            await task;
        }
        catch (Exception ex) when (ex is IOException or WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            Disconnect();
        }
    }

    private void Disconnect()
    {
        console?.Dispose();
        console = null;
    }

    /// <summary>Works out the definitions of this game, and which one each segment uses.</summary>
    private bool Prepare()
    {
        string game = session.Run.GameName, category = session.Run.CategoryName;
        string key = game + "\n" + category + "\n" + string.Join("\n", session.Run.Select(x => x.Name));
        if (key == configFor)
        {
            return config != null;
        }

        configFor = key;
        config = null;
        segments = null;
        if (!settings.Games.TryGetValue(game, out var entry) || string.IsNullOrEmpty(entry.ConfigFile))
        {
            Status = $"No definitions for {game} in the layout.";
            return false;
        }

        string path = findFile(entry.ConfigFile);
        if (path == null || !File.Exists(path))
        {
            Status = $"Could not read {Path.GetFileName(entry.ConfigFile.Replace('\\', '/'))}. Put it next to the layout.";
            return false;
        }

        try
        {
            config = Usb2SnesConfig.Parse(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or FormatException or IOException)
        {
            Status = "Could not parse the definitions. " + ex.Message;
            return false;
        }

        if (!string.Equals(game, config.Game, StringComparison.OrdinalIgnoreCase))
        {
            Status = $"The game of the splits [{game}] is not the one of the definitions [{config.Game}].";
            config = null;
            return false;
        }

        entry.Categories.TryGetValue(category, out Dictionary<string, string> chosen);
        segments = session.Run.Select(segment =>
        {
            string name = segment.Name.TrimStart('-');
            string wanted = chosen != null && chosen.TryGetValue(name, out string picked) && picked.Length > 0 ? picked : config.NameFor(name);
            return config.Definitions.Any(x => x.Name == wanted) ? wanted : null;
        }).ToArray();
        int missing = segments.Count(x => x == null);
        Status = missing > 0 ? $"{missing} segments have no definition and are not split automatically." : "";
        return true;
    }

    /// <summary>Does what the console memory asks for. Quick to call when there is nothing to do.</summary>
    public async Task Poll()
    {
        if (settings == null || session == null || busy || DateTime.UtcNow < next)
        {
            return;
        }

        busy = true;
        try
        {
            if (!Prepare())
            {
                next = DateTime.UtcNow.AddSeconds(1);
                return;
            }

            if (console == null)
            {
                IConsoleMemory attempt = connect();
                string problem = await attempt.Connect();
                if (problem != null)
                {
                    attempt.Dispose();
                    Status = problem;
                    next = DateTime.UtcNow.AddSeconds(1);
                    return;
                }

                console = attempt;
                Status = "";
            }

            await Step();
            next = DateTime.UtcNow.AddMilliseconds(33);
        }
        catch (Exception ex) when (ex is IOException or WebSocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            Disconnect();
            Status = "Lost the connection to QUsb2Snes.";
            next = DateTime.UtcNow.AddSeconds(1);
        }
        finally
        {
            busy = false;
        }
    }

    private async Task Step()
    {
        LiveSplitState state = session.State;
        if (state.CurrentPhase == TimerPhase.NotRunning)
        {
            if (config.AutostartActive && config.Autostart != null && await Matches(config.Autostart))
            {
                session.Timer.Start();
            }
        }
        else if (state.CurrentPhase == TimerPhase.Running && state.CurrentSplitIndex < segments.Length
            && segments[state.CurrentSplitIndex] is { } name)
        {
            Condition definition = config.Definitions.First(x => x.Name == name);
            if (await Matches(definition))
            {
                await Split();
            }
        }
    }

    private async Task Split()
    {
        if (config.UsesGameTime)
        {
            var parts = config.GameTimeAddresses.Select(x => (x, 2u)).ToList();
            List<byte[]> data = await console.Read(parts);
            if (data.Count == 4)
            {
                static int Word(byte[] bytes) => bytes[0] + (bytes[1] << 8);
                session.State.SetGameTime(new TimeSpan(0, Word(data[3]), Word(data[2]), Word(data[1]), Word(data[0]) * 1000 / 60));
            }
        }

        session.Timer.Split();
    }

    /// <summary>Whether the definition holds, going through its parts one after the other when it has them.</summary>
    private async Task<bool> Matches(Condition condition)
    {
        if (condition.Next.Count == 0)
        {
            return await Holds(condition);
        }

        bool ok = await Holds(condition.Position > 0 ? condition.Next[condition.Position - 1] : condition);
        if (!ok)
        {
            return false;
        }

        if (condition.Position < condition.Next.Count)
        {
            condition.Position++;
            return false;
        }

        condition.Position = 0;
        return true;
    }

    private async Task<bool> Holds(Condition condition)
    {
        var parts = new List<(uint, uint)> { (condition.Address, 2) };
        parts.AddRange(condition.More.Select(x => (x.Address, 2u)));
        List<byte[]> data = await console.Read(parts);
        if (data.Count != parts.Count)
        {
            return false;
        }

        static (uint, uint) Read(byte[] bytes) => (bytes[0], (uint)(bytes[0] + (bytes[1] << 8)));
        (uint value, uint word) = Read(data[0]);
        if (!condition.Check(value, word))
        {
            return false;
        }

        for (int i = 0; i < condition.More.Count; i++)
        {
            (value, word) = Read(data[i + 1]);
            if (!condition.More[i].Check(value, word))
            {
                return false;
            }
        }

        return true;
    }

    public void Dispose()
    {
        Unsubscribe();
        Disconnect();
    }
}
