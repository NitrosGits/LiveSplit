// The command server of LiveSplit.Core, with the same commands, for the port. The
// timer and query commands are copied from it. Listening is done differently, as the
// original relies on threads being aborted and on a WebSocket library for .NET Framework.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LiveSplit.Model;
using LiveSplit.Options;
using LiveSplit.TimeFormatters;

namespace LiveSplit.Server;

/// <summary>
/// What only the application can do for the commands. Each one runs on the thread that owns the timer.
/// A command without its entry is answered like Windows does when there is nothing to answer with.
/// </summary>
public sealed class ServerHost
{
    public Func<string> LayoutPath { get; init; }
    /// <summary>Saves the layout to the path, or where it came from when null. Whether it worked.</summary>
    public Func<string, bool> SaveLayout { get; init; }
    public Func<string, bool> SaveSplits { get; init; }
    public Func<string, bool> SwitchLayout { get; init; }
    public Func<string, bool> SwitchSplits { get; init; }
    /// <summary>The window as a PNG.</summary>
    public Func<byte[]> Screenshot { get; init; }
    public Func<string> AutoSplitterPath { get; init; }
    public Action<bool> SetGlobalHotkeys { get; init; }
    public Func<string> HotkeyProfile { get; init; }
    /// <summary>Uses the profile. Whether there is one with that name.</summary>
    public Func<string, bool> SwitchHotkeyProfile { get; init; }
}

public enum ServerType
{
    Off,
    TCP,
    Websocket,
}

/// <summary>
/// Lets other programs control the timer and ask about it, over TCP or a WebSocket.
/// There is no authentication.
/// </summary>
public sealed class CommandServer : IDisposable
{
    public const int DefaultPort = 16834;
    private const int MessageLimit = 64 * 1024;

    private static readonly JsonSerializerOptions _serializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly ITimeFormatter TimeFormatter = new PreciseTimeFormatter();
    private readonly Func<Func<string>, Task<string>> onOwnerThread;
    private readonly Func<bool> busy;
    private readonly Func<bool> globalHotkeysEnabled;
    private readonly bool localOnly;
    private readonly ConcurrentDictionary<IDisposable, bool> clients = new();
    private TcpListener tcp;
    private HttpListener web;
    private CancellationTokenSource pipe;
    private RunSession session;
    private bool AlwaysPauseGameTime;

    private static bool Attempt(Func<bool> action)
    {
        try
        {
            return action();
        }
        catch (Exception e)
        {
            Log.Error(e);
            return false;
        }
    }

    private LiveSplitState State => session.State;
    private TimerModel Model => session.Timer;

    public ServerType ServerState { get; private set; }

    public ServerHost Host { get; set; } = new();

    /// <summary>
    /// The port listened on, or to listen on. Zero picks a free one for TCP.
    /// </summary>
    public int Port { get; private set; }

    /// <param name="onOwnerThread">Runs a command on the thread that owns the timer.</param>
    /// <param name="busy">Whether the timer must not be changed right now, for example while splits are edited.</param>
    public CommandServer(RunSession session, Func<Func<string>, Task<string>> onOwnerThread, Func<bool> busy,
        Func<bool> globalHotkeysEnabled, int port = DefaultPort, bool localOnly = false)
    {
        this.onOwnerThread = onOwnerThread;
        this.busy = busy;
        this.globalHotkeysEnabled = globalHotkeysEnabled;
        this.localOnly = localOnly;
        Port = port;
        Follow(session);
    }

    /// <summary>
    /// Directs the commands at another session. Connections stay open.
    /// </summary>
    public void Follow(RunSession next)
    {
        if (session != null)
        {
            State.OnStart -= State_OnStart;
        }

        session = next;
        State.OnStart += State_OnStart;
    }

    public void StartTcp()
    {
        Stop();
        var listener = new TcpListener(localOnly ? IPAddress.Loopback : IPAddress.Any, Port);
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        tcp = listener;
        ServerState = ServerType.TCP;
        _ = AcceptTcp(listener);
    }

    public void StartWs()
    {
        Stop();
        var listener = new HttpListener();
        listener.Prefixes.Add($"http://{(localOnly ? "127.0.0.1" : "*")}:{Port}/");
        try
        {
            listener.Start();
        }
        catch
        {
            listener.Close();
            throw;
        }

        web = listener;
        ServerState = ServerType.Websocket;
        _ = AcceptWeb(listener);
    }

    public const string PipeName = "LiveSplit";

    /// <summary>Whether the named pipe is open. It is separate from the TCP and WebSocket servers, as on Windows.</summary>
    public bool PipeOpen => pipe != null;

    /// <summary>
    /// Listens on a named pipe. On macOS and Linux that is a Unix socket called CoreFxPipe_LiveSplit in the temp folder.
    /// </summary>
    public void StartPipe(string name = PipeName)
    {
        StopPipe();
        // Failing to create the first instance is reported here, later ones only end the loop.
        NamedPipeServerStream first = CreatePipe(name);
        var source = new CancellationTokenSource();
        pipe = source;
        _ = AcceptPipe(name, first, source);
    }

    public void StopPipe()
    {
        pipe?.Cancel();
        pipe = null;
    }

    private static NamedPipeServerStream CreatePipe(string name)
    {
        return new NamedPipeServerStream(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
    }

    private async Task AcceptPipe(string name, NamedPipeServerStream stream, CancellationTokenSource source)
    {
        try
        {
            while (!source.IsCancellationRequested)
            {
                await stream.WaitForConnectionAsync(source.Token).ConfigureAwait(false);
                _ = Serve(stream, source);
                stream = CreatePipe(name);
            }
        }
        catch (Exception ex)
        {
            if (!source.IsCancellationRequested)
            {
                Log.Error(ex);
            }
        }
        finally
        {
            stream.Dispose();
        }
    }

    private async Task Serve(NamedPipeServerStream stream, CancellationTokenSource source)
    {
        clients[stream] = true;
        using CancellationTokenRegistration closing = source.Token.Register(stream.Dispose);
        try
        {
            using var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, true);
            using var writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, true) { NewLine = "\n" };
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (await Handle(line).ConfigureAwait(false) is { Length: > 0 } response)
                {
                    await writer.WriteLineAsync(response).ConfigureAwait(false);
                    await writer.FlushAsync().ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The connection was lost or closed.
        }
        finally
        {
            clients.TryRemove(stream, out _);
            stream.Dispose();
        }
    }

    public void Stop()
    {
        ServerState = ServerType.Off;
        tcp?.Stop();
        tcp = null;
        foreach (IDisposable client in clients.Keys)
        {
            client.Dispose();
        }

        clients.Clear();
        web?.Close();
        web = null;
    }

    public void Dispose()
    {
        Stop();
        StopPipe();
        State.OnStart -= State_OnStart;
    }

    private async Task AcceptTcp(TcpListener listener)
    {
        try
        {
            while (true)
            {
                _ = Serve(await listener.AcceptTcpClientAsync().ConfigureAwait(false), listener);
            }
        }
        catch (Exception ex)
        {
            // Stopping ends the wait with an exception.
            if (tcp == listener)
            {
                Log.Error(ex);
            }
        }
    }

    private async Task Serve(TcpClient client, TcpListener listener)
    {
        clients[client] = true;
        try
        {
            // The server may have been stopped while this client was being accepted.
            if (tcp != listener)
            {
                return;
            }

            NetworkStream stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8, false);
            using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n" };
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (await Handle(line).ConfigureAwait(false) is { Length: > 0 } response)
                {
                    await writer.WriteLineAsync(response).ConfigureAwait(false);
                    await writer.FlushAsync().ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or SocketException)
        {
            // The connection was lost or closed.
        }
        finally
        {
            clients.TryRemove(client, out _);
            client.Dispose();
        }
    }

    private async Task AcceptWeb(HttpListener listener)
    {
        try
        {
            while (true)
            {
                _ = Serve(await listener.GetContextAsync().ConfigureAwait(false), listener);
            }
        }
        catch (Exception ex)
        {
            if (web == listener)
            {
                Log.Error(ex);
            }
        }
    }

    private async Task Serve(HttpListenerContext context, HttpListener listener)
    {
        WebSocket socket = null;
        try
        {
            if (!context.Request.IsWebSocketRequest || context.Request.Url.AbsolutePath.TrimEnd('/') != "/livesplit")
            {
                context.Response.StatusCode = 404;
                context.Response.Close();
                return;
            }

            socket = (await context.AcceptWebSocketAsync(null).ConfigureAwait(false)).WebSocket;
            clients[socket] = true;
            var buffer = new byte[4096];
            using var message = new MemoryStream();
            while (web == listener)
            {
                WebSocketReceiveResult received = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), default).ConfigureAwait(false);
                if (received.MessageType == WebSocketMessageType.Close || message.Length + received.Count > MessageLimit)
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, default).ConfigureAwait(false);
                    break;
                }

                message.Write(buffer, 0, received.Count);
                if (!received.EndOfMessage)
                {
                    continue;
                }

                string text = Encoding.UTF8.GetString(message.ToArray());
                message.SetLength(0);
                if (await Handle(text).ConfigureAwait(false) is { Length: > 0 } response)
                {
                    await socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(response)), WebSocketMessageType.Text, true, default).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is WebSocketException or HttpListenerException or IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The connection was lost or closed.
        }
        finally
        {
            if (socket != null)
            {
                clients.TryRemove(socket, out _);
                socket.Dispose();
            }
        }
    }

    private Task<string> Handle(string message)
    {
        return onOwnerThread(() =>
        {
            // Anything with an answer that leaves the timer alone is always answered, as the client is waiting.
            if (!ChangesNothing(message.Split(' ')[0]) && busy())
            {
                Log.Warning($"[Server] Ignored while LiveSplit is busy: {message}");
                return null;
            }

            try
            {
                return Execute(message);
            }
            catch (Exception ex)
            {
                Log.Error(ex);
                return null;
            }
        });
    }

    private TimeSpan? ParseTime(string timeString)
    {
        if (timeString == "-")
        {
            return null;
        }

        return TimeSpanParser.Parse(timeString);
    }

    private static bool ChangesNothing(string command)
    {
        return command.StartsWith("get", StringComparison.Ordinal) || command is "ping" or "globalhotkeysenabled"
            or "savelayout" or "savelayoutas" or "savesplits" or "savesplitsas" or "switchlayout" or "switchsplits"
            or "savesplitsscreenshot" or "autosplitteractivated";
    }

    /// <returns>The answer, or null if there is none.</returns>
    private string Execute(string message)
    {
        string response = null;
        string[] args = message.Split([' '], 2);
        string command = args[0];
        switch (command)
        {
            case "startorsplit":
            {
                if (State.CurrentPhase == TimerPhase.Running)
                {
                    Model.Split();
                }
                else
                {
                    Model.Start();
                }

                break;
            }
            case "split":
            {
                Model.Split();
                break;
            }
            case "undosplit":
            case "unsplit":
            {
                Model.UndoSplit();
                break;
            }
            case "skipsplit":
            {
                Model.SkipSplit();
                break;
            }
            case "pause":
            {
                if (State.CurrentPhase != TimerPhase.Paused)
                {
                    Model.Pause();
                }

                break;
            }
            case "undoallpauses":
            {
                Model.UndoAllPauses();
                break;
            }
            case "resume":
            {
                if (State.CurrentPhase == TimerPhase.Paused)
                {
                    Model.Pause();
                }

                break;
            }
            case "reset":
            {
                Model.Reset();
                break;
            }
            case "start":
            case "starttimer":
            {
                Model.Start();
                break;
            }
            case "setgametime":
            {
                try
                {
                    TimeSpan? time = ParseTime(args[1]);
                    State.SetGameTime(time);
                }
                catch (Exception e)
                {
                    Log.Error(e);
                    Log.Error($"[Server] Failed to parse time while setting game time: {args[1]}");
                }

                break;
            }
            case "setloadingtimes":
            {
                try
                {
                    TimeSpan? time = ParseTime(args[1]);
                    State.LoadingTimes = time ?? TimeSpan.Zero;
                }
                catch (Exception e)
                {
                    Log.Error(e);
                    Log.Error($"[Server] Failed to parse time while setting loading times: {args[1]}");
                }

                break;
            }
            case "addloadingtimes":
            {
                try
                {
                    TimeSpan? time = ParseTime(args[1]);
                    State.LoadingTimes = State.LoadingTimes.Add(time ?? TimeSpan.Zero);
                }
                catch (Exception e)
                {
                    Log.Error(e);
                    Log.Error($"[Server] Failed to parse time while adding loading times: {args[1]}");
                }

                break;
            }
            case "pausegametime":
            {
                State.IsGameTimePaused = true;
                break;
            }
            case "unpausegametime":
            {
                AlwaysPauseGameTime = false;
                State.IsGameTimePaused = false;
                break;
            }
            case "alwayspausegametime":
            {
                AlwaysPauseGameTime = true;
                State.IsGameTimePaused = true;
                break;
            }
            case "getgamename":
            {
                response = State.Run.GameName.ToString();
                break;
            }
            case "getcategoryname":
            {
                response = State.Run.CategoryName.ToString();
                break;
            }
            case "getcategoryvariables":
            {
                RunMetadata md = State.Run.Metadata;

                // The port does not look anything up on speedrun.com, so only what the file says is known.
                string region = string.IsNullOrEmpty(md.RegionName) ? null : md.RegionName;
                string platform = string.IsNullOrEmpty(md.PlatformName) ? null : md.PlatformName;
                Dictionary<string, string> variables = md.VariableValueNames.ToDictionary(x => x.Key, x => x.Value);

                response = JsonSerializer.Serialize(new CategoryMetadata(region, platform, md.UsesEmulator, variables), _serializerOptions);
                break;
            }
            case "getdelta":
            {
                string comparison = args.Length > 1 ? args[1] : State.CurrentComparison;
                TimeSpan? delta = null;
                if (State.CurrentPhase is TimerPhase.Running or TimerPhase.Paused)
                {
                    delta = LiveSplitStateHelper.GetLastDelta(State, State.CurrentSplitIndex, comparison, State.CurrentTimingMethod);
                }
                else if (State.CurrentPhase == TimerPhase.Ended)
                {
                    delta = State.Run[^1].SplitTime[State.CurrentTimingMethod] - State.Run[^1].Comparisons[comparison][State.CurrentTimingMethod];
                }

                // Defaults to "-" when delta is null, such as when State.CurrentPhase == TimerPhase.NotRunning
                response = TimeFormatter.Format(delta);
                break;
            }
            case "getsplitindex":
            {
                response = State.CurrentSplitIndex.ToString();
                break;
            }
            case "getsplitcount":
            {
                response = State.Run.Count.ToString();
                break;
            }
            case "getsplitname":
            {
                int index = State.CurrentSplitIndex;
                if (!int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out index))
                {
                    Log.Error($"[Server] Could not parse {args[1]} as a split index while gathering split name.");
                    break;
                }

                if (index < 0)
                {
                    index = State.Run.Count - Math.Abs(index);
                }

                if (index >= 0 && index < State.Run.Count)
                {
                    response = State.Run[index].Name;
                }
                else
                {
                    Log.Warning($"[Sever] Split index {index} out of bounds for command {command}");
                    response = "-";
                }

                break;
            }
            case "getcurrentsplitname":
            {
                response = State.CurrentSplit != null ? State.CurrentSplit.Name : "-";

                break;
            }
            case "getlastsplitname":
            case "getprevioussplitname":
            {
                response = State.CurrentSplitIndex > 0 ? State.Run[State.CurrentSplitIndex - 1].Name : "-";

                break;
            }
            case "getnextsplitname":
            case "getupcomingsplitname":
            {
                response = State.CurrentSplitIndex < State.Run.Count - 1 ? State.Run[State.CurrentSplitIndex + 1].Name : "-";

                break;
            }
            case "getlastsplittime":
            case "getprevioussplittime":
            {
                if (State.CurrentSplitIndex > 0)
                {
                    TimeSpan? time = State.Run[State.CurrentSplitIndex - 1].SplitTime[State.CurrentTimingMethod];
                    response = TimeFormatter.Format(time);
                }
                else
                {
                    response = "-";
                }

                break;
            }
            case "getcurrentsplittime":
            case "getcomparisonsplittime":
            {
                if (State.CurrentSplit != null)
                {
                    string comparison = args.Length > 1 ? args[1] : State.CurrentComparison;
                    TimeSpan? time = State.CurrentSplit.Comparisons[comparison][State.CurrentTimingMethod];
                    response = TimeFormatter.Format(time);
                }
                else
                {
                    response = "-";
                }

                break;
            }
            case "getcurrentrealtime":
            {
                response = TimeFormatter.Format(GetCurrentTime(State, TimingMethod.RealTime));
                break;
            }
            case "getcurrentgametime":
            {
                TimingMethod timingMethod = TimingMethod.GameTime;
                if (!State.IsGameTimeInitialized)
                {
                    timingMethod = TimingMethod.RealTime;
                }

                response = TimeFormatter.Format(GetCurrentTime(State, timingMethod));
                break;
            }
            case "getcurrenttime":
            {
                TimingMethod timingMethod = State.CurrentTimingMethod;
                if (timingMethod == TimingMethod.GameTime && !State.IsGameTimeInitialized)
                {
                    timingMethod = TimingMethod.RealTime;
                }

                response = TimeFormatter.Format(GetCurrentTime(State, timingMethod));
                break;
            }
            case "getfinaltime":
            case "getfinalsplittime":
            {
                string comparison = args.Length > 1 ? args[1] : State.CurrentComparison;
                TimeSpan? time = (State.CurrentPhase == TimerPhase.Ended)
                    ? State.CurrentTime[State.CurrentTimingMethod]
                    : State.Run[^1].Comparisons[comparison][State.CurrentTimingMethod];
                response = TimeFormatter.Format(time);
                break;
            }
            case "getbestpossibletime":
            case "getpredictedtime":
            {
                string comparison = command == "getbestpossibletime"
                    ? LiveSplit.Model.Comparisons.BestSegmentsComparisonGenerator.ComparisonName
                    : args.Length > 1 ? args[1] : State.CurrentComparison;
                TimeSpan? prediction = PredictTime(State, comparison);
                response = TimeFormatter.Format(prediction);
                break;
            }
            case "getpausedrealtime":
            {
                response = TimeFormatter.Format(State.PauseTime);
                break;
            }
            case "getpausedgametime":
            {
                response = TimeFormatter.Format(State.GameTimePauseTime);
                break;
            }
            case "getoffset":
            {
                response = TimeFormatter.Format(State.Run.Offset);
                break;
            }
            case "gettimerphase":
            case "getcurrenttimerphase":
            {
                response = State.CurrentPhase.ToString();
                break;
            }
            case "getcomparisonname":
            {
                response = State.CurrentComparison.ToString();
                break;
            }
            case "setcomparison":
            {
                State.CurrentComparison = args[1];
                break;
            }
            case "switchto":
            {
                switch (args[1])
                {
                    case "gametime":
                        State.CurrentTimingMethod = TimingMethod.GameTime;
                        break;
                    case "realtime":
                        State.CurrentTimingMethod = TimingMethod.RealTime;
                        break;
                }

                break;
            }
            case "gettimingmethod":
            {
                response = State.CurrentTimingMethod.ToString();
                break;
            }
            case "setsplitname":
            case "setcurrentsplitname":
            {
                if (args.Length < 2)
                {
                    Log.Error($"[Server] Command {command} incorrect usage: missing one or more arguments.");
                    break;
                }

                int index = State.CurrentSplitIndex;
                string title = args[1];

                if (command == "setsplitname")
                {
                    string[] options = args[1].Split([' '], 2);

                    if (options.Length < 2)
                    {
                        Log.Error($"[Server] Command {command} incorrect usage: missing one or more arguments.");
                        break;
                    }

                    if (!int.TryParse(options[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out index))
                    {
                        Log.Error($"[Server] Could not parse {options[0]} as a split index while setting split name.");
                        break;
                    }

                    title = options[1];
                }

                if (index < 0)
                {
                    index = State.Run.Count - Math.Abs(index);
                }

                if (index >= 0 && index < State.Run.Count)
                {
                    State.Run[index].Name = title;
                    State.Run.HasChanged = true;
                }
                else
                {
                    Log.Warning($"[Sever] Split index {index} out of bounds for command {command}");
                }

                break;
            }
            case "getcustomvariablevalue":
            {
                string value = State.Run.Metadata.CustomVariableValue(args[1]);
                // make sure response isn't null or empty, and doesn't contain line endings
                response = string.IsNullOrEmpty(value) ? "-" : Regex.Replace(value, @"\r\n?|\n", " ");
                break;
            }
            case "setcustomvariable":
            {
                if (args.Length < 2)
                {
                    Log.Error($"[Server] Command {command} incorrect usage: missing one or more arguments.");
                    break;
                }

                string[] options;
                try
                {
                    options = JsonSerializer.Deserialize<string[]>(args[1]);
                }
                catch (Exception e)
                {
                    Log.Error(e);
                    Log.Error($"[Server] Failed to parse JSON: {args[1]}");
                    break;
                }

                if (options == null || options.Length < 2)
                {
                    Log.Error($"[Server] Command {command} incorrect usage: missing one or more arguments.");
                    break;
                }

                State.Run.Metadata.SetCustomVariable(options[0], options[1]);
                break;
            }
            case "globalhotkeysenabled":
            {
                response = globalHotkeysEnabled().ToString();
                break;
            }
            case "ping":
            {
                response = "pong";
                break;
            }
            case "getsplitspath":
            {
                response = !string.IsNullOrEmpty(State.Run.FilePath) ? State.Run.FilePath : "-";
                break;
            }
            case "getlayoutpath":
            {
                response = Host.LayoutPath?.Invoke() is { Length: > 0 } layoutPath ? layoutPath : "-";
                break;
            }
            case "getautosplitterpath":
            {
                response = Host.AutoSplitterPath?.Invoke() is { Length: > 0 } splitterPath ? splitterPath : "-";
                break;
            }
            case "autosplitteractivated":
            {
                response = (Host.AutoSplitterPath?.Invoke() is { Length: > 0 }).ToString();
                break;
            }
            case "savelayout":
            case "savelayoutas":
            case "savesplits":
            case "savesplitsas":
            {
                bool layout = command.StartsWith("savelayout");
                string path = null;
                if (command.EndsWith("as"))
                {
                    path = args.Length > 1 ? args[1] : null;
                    string[] allowed = layout ? [".lsl", ".ls1l"] : [".lss"];
                    if (path == null || !allowed.Any(x => path.EndsWith(x, StringComparison.Ordinal)))
                    {
                        Log.Error($"[Server] Cannot save with a file type that is not {string.Join(" or ", allowed)}: {path}");
                        response = false.ToString();
                        break;
                    }
                }

                Func<string, bool> save = layout ? Host.SaveLayout : Host.SaveSplits;
                bool success = save != null && Attempt(() => save(path));
                if (!success)
                {
                    Log.Error($"[Server] Failed to save current {(layout ? "layout" : "splits")}");
                }

                response = success.ToString();
                break;
            }
            case "switchlayout":
            case "switchsplits":
            {
                string path = args.Length > 1 ? args[1] : null;
                Func<string, bool> open = command == "switchlayout" ? Host.SwitchLayout : Host.SwitchSplits;
                bool success = path != null && open != null && Attempt(() => open(path));
                if (!success)
                {
                    Log.Error($"[Server] Failed to change current {(command == "switchlayout" ? "layout" : "splits")} to {path}");
                }

                response = success.ToString();
                break;
            }
            case "getsplitsscreenshot":
            case "savesplitsscreenshot":
            {
                byte[] png = null;
                try
                {
                    png = Host.Screenshot?.Invoke();
                }
                catch (Exception e)
                {
                    Log.Error(e);
                }

                if (png == null)
                {
                    Log.Error("[Server] Failed to gather splits screenshot");
                    response = command == "getsplitsscreenshot" ? "-" : false.ToString();
                    break;
                }

                if (command == "getsplitsscreenshot")
                {
                    response = $"data:image/png;base64,{Convert.ToBase64String(png)}";
                }
                else
                {
                    response = Attempt(() =>
                    {
                        File.WriteAllBytes(args[1], png);
                        return true;
                    }).ToString();
                }

                break;
            }
            case "enableglobalhotkeys":
            case "disableglobalhotkeys":
            {
                if (Host.SetGlobalHotkeys == null)
                {
                    Log.Warning($"[Server] Command not supported: {command}");
                    break;
                }

                Host.SetGlobalHotkeys(command == "enableglobalhotkeys");
                break;
            }
            case "switchhotkeyprofile":
            {
                // The name is everything after the command, as profile names may have spaces.
                string name = args.Length > 1 ? args[1] : null;
                if (Host.SwitchHotkeyProfile == null || name == null || !Attempt(() => Host.SwitchHotkeyProfile(name)))
                {
                    Log.Warning($"[Server] Hotkey profile not switched: {message}");
                }

                break;
            }
            case "gethotkeyprofile":
            {
                response = Host.HotkeyProfile?.Invoke() ?? "Default";
                break;
            }
            case "getattemptcount":
            {
                response = Model.CurrentState.Run.AttemptCount.ToString();
                break;
            }
            case "getcompletedcount":
            {
                response = State.Run.AttemptHistory.Count(x => x.Time.RealTime != null).ToString();
                break;
            }
            case "getlivesplitversion":
            {
                response = "Unknown Version";
                break;
            }
            case "getlivesplitpath":
            {
                response = Assembly.GetEntryAssembly().Location;
                break;
            }
            case "getservertype":
            {
                response = ServerState.ToString();
                break;
            }
            default:
            {
                Log.Error($"[Server] Invalid command: {message}");
                break;
            }
        }

        return response;
    }

    private void State_OnStart(object sender, EventArgs e)
    {
        if (AlwaysPauseGameTime)
        {
            State.IsGameTimePaused = true;
        }
    }

    private TimeSpan? PredictTime(LiveSplitState state, string comparison)
    {
        if (state.CurrentPhase is TimerPhase.Running or TimerPhase.Paused)
        {
            TimeSpan? delta = LiveSplitStateHelper.GetLastDelta(state, state.CurrentSplitIndex, comparison, State.CurrentTimingMethod) ?? TimeSpan.Zero;
            TimeSpan? liveDelta = state.CurrentTime[State.CurrentTimingMethod] - state.CurrentSplit.Comparisons[comparison][State.CurrentTimingMethod];
            if (liveDelta > delta)
            {
                delta = liveDelta;
            }

            return delta + state.Run[^1].Comparisons[comparison][State.CurrentTimingMethod];
        }
        else if (state.CurrentPhase == TimerPhase.Ended)
        {
            return state.Run[^1].SplitTime[State.CurrentTimingMethod];
        }
        else
        {
            return state.Run[^1].Comparisons[comparison][State.CurrentTimingMethod];
        }
    }

    private TimeSpan? GetCurrentTime(LiveSplitState state, TimingMethod timingMethod)
    {
        if (state.CurrentPhase == TimerPhase.NotRunning)
        {
            return state.Run.Offset;
        }
        else
        {
            return state.CurrentTime[timingMethod];
        }
    }
}

file sealed record CategoryMetadata(
    string Region,
    string Platform,
    bool UsesEmulator,
    IReadOnlyDictionary<string, string> Variables);
