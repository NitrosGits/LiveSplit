using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.Http;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LiveSplit.Hotkeys;
using LiveSplit.Model;
using static LiveSplit.Avalonia.Texts;
using LiveSplit.Server;
using LiveSplit.TimeFormatters;

namespace LiveSplit.Avalonia;

internal sealed class MainWindow : Window
{
    private static readonly IBrush Highlight = new SolidColorBrush(Color.Parse("#3373F4"));
    private static readonly FilePickerFileType SplitsFiles = new(T("LiveSplit splits")) { Patterns = ["*.lss"] };

    private readonly ITimeFormatter timerFormat = new RegularTimeFormatter(TimeAccuracy.Hundredths);
    private readonly ITimeFormatter splitFormat = new SplitTimeFormatter(TimeAccuracy.Seconds);
    private readonly ITimeFormatter deltaFormat = new DeltaTimeFormatter();

    private readonly TextBlock game = Centered(20);
    private readonly TextBlock category = Centered(15);
    private readonly TextBlock timer = new() { FontSize = 52, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly TextBlock status = Centered(12);
    private readonly Image gameIcon = new() { Width = 40, Height = 40, Margin = new Thickness(0, 0, 8, 0) };
    private readonly TextBlock attempts = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBlock previousLabel = new();
    private readonly TextBlock previousValue = new() { FontWeight = FontWeight.SemiBold };
    private readonly StackPanel rows = new();
    private readonly ScrollViewer scroll;

    private readonly RecentFiles recent = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create),
        "LiveSplit", "recent-splits.txt"));

    private readonly AutoSplitting autoSplitting = new();
    private readonly WorldRecords worldRecords = new();
    private readonly LayoutVideos layoutVideos;
    private string videoStatus = "";
    private readonly Usb2SnesSplitter usb2Snes;
    private OriginalLayout usb2SnesLayout;
    private string usb2SnesStatus = "";

    private readonly string autoSplitterSetting = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create),
        "LiveSplit", "auto-splitter.txt");

    private readonly string hotkeysSetting = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create),
        "LiveSplit", "global-hotkeys.txt");

    private readonly string bindingsFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create),
        "LiveSplit", "hotkeys.txt");

    private readonly LayoutImage layoutImage = new() { IsVisible = false };
    private DockPanel body;
    private DateTime drawn;

    private readonly string layoutSetting = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create),
        "LiveSplit", "layout.txt");

    private HotkeyBindings bindings;
    private readonly HotkeyProfiles profiles;
    private GlobalHotkeys hotkeys;
    private CommandServer server;
    private RunSession session = RunSession.CreateEmpty();
    private (TextBlock Name, TextBlock Delta, TextBlock Time, Border Row)[] cells;
    private readonly Dictionary<int, IBrush> brushes = [];
    private bool closeConfirmed;
    private bool busy;
    private int shownIndex = int.MinValue;

    public MainWindow(string path)
    {
        Texts.Load();
        usb2Snes = new Usb2SnesSplitter(findFile: FindDefinitions);
        layoutVideos = new LayoutVideos(FindVideo);
        layoutImage.Videos = layoutVideos;
        profiles = new HotkeyProfiles(Path.GetDirectoryName(bindingsFile));
        bindings = profiles.Load(profiles.Current);
        Title = "LiveSplit";
        Icon = AppIcon();
        Width = 360;
        Height = 600;
        MinWidth = 260;
        MinHeight = 240;

        var header = new DockPanel { Margin = new Thickness(8) };
        DockPanel.SetDock(gameIcon, Dock.Left);
        DockPanel.SetDock(attempts, Dock.Right);
        header.Children.Add(gameIcon);
        header.Children.Add(attempts);
        header.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { game, category } });

        var previous = new DockPanel();
        DockPanel.SetDock(previousValue, Dock.Right);
        previous.Children.Add(previousValue);
        previous.Children.Add(previousLabel);
        var footer = new StackPanel { Margin = new Thickness(8), Spacing = 6, Children = { timer, previous } };
        status.Margin = new Thickness(8, 0, 8, 6);
        status.PropertyChanged += (s, e) =>
        {
            if (e.Property == TextBlock.TextProperty)
            {
                status.IsVisible = !string.IsNullOrEmpty(status.Text);
            }
        };
        status.IsVisible = !string.IsNullOrEmpty(status.Text);
        scroll = new ScrollViewer { Content = rows };

        var menu = new ContextMenu();
        menu.Opening += (s, e) => menu.ItemsSource = MenuItems();

        // A background, even a transparent one, lets right clicks on empty space open the menu.
        body = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        body.Children.Add(header);
        body.Children.Add(footer);
        body.Children.Add(scroll);
        var root = new DockPanel { Background = Brushes.Transparent, ContextMenu = menu };
        DockPanel.SetDock(status, Dock.Bottom);
        root.Children.Add(status);
        // The built in look, or in its place a layout from Windows.
        root.Children.Add(new Panel { Children = { body, layoutImage } });
        Content = root;
        layoutImage.PointerWheelChanged += (s, e) => layoutImage.Layout?.Scroll(e.Delta.Y < 0);
        Closed += (s, e) => layoutImage.Use(null);

        AddHandler(KeyDownEvent, HandleKey, RoutingStrategies.Tunnel);

        // As on Windows, there is no title bar: the window is dragged by any part of it,
        // and resized by its edges. A click that does not move leaves everything as it
        // was, and the right button opens the menu.
        SystemDecorations = SystemDecorations.None;
        PointerMoved += (s, e) =>
        {
            if (resizing is { } r)
            {
                ResizeTo(r, e);
                return;
            }

            Cursor = EdgeCursor(EdgeAt(e.GetPosition(this)));
        };
        PointerReleased += (s, e) =>
        {
            if (resizing != null)
            {
                resizing = null;
                e.Pointer.Capture(null);
            }
        };
        PointerPressed += (s, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                return;
            }

            if (EdgeAt(e.GetPosition(this)) is { } edge)
            {
                // macOS ignores BeginResizeDrag for borderless windows, so resize by hand.
                resizing = (edge, this.PointToScreen(e.GetPosition(this)), Position, Bounds.Size);
                e.Pointer.Capture(this);
            }
            else
            {
                BeginMoveDrag(e);
            }
        };
        Closing += ConfirmClose;
        Show(session);

        Closed += (s, e) => StopHotkeys();
        Closed += (s, e) => autoSplitting.Dispose();
        Closed += (s, e) => usb2Snes.Dispose();
        Closed += (s, e) => layoutVideos.Dispose();
        if (File.Exists(autoSplitterSetting) && File.ReadAllText(autoSplitterSetting).Trim() is { Length: > 0 } saved && File.Exists(saved))
        {
            autoSplitting.Load(saved);
        }
        server = new CommandServer(session, command => Dispatcher.UIThread.InvokeAsync(command).GetTask(),
            () => busy, () => hotkeys != null);
        Closed += (s, e) => server.Dispose();
        try
        {
            // Like Windows, the pipe is open from the start.
            server.StartPipe();
        }
        catch (Exception ex)
        {
            Options.Log.Error(ex);
        }
        server.Host = new ServerHost
        {
            LayoutPath = () => layoutImage.Layout?.FilePath,
            SaveLayout = SaveLayoutFor,
            SaveSplits = SaveSplitsFor,
            HotkeyProfile = () => profiles.Current,
            SwitchHotkeyProfile = name =>
            {
                if (!profiles.Exists(name))
                {
                    return false;
                }

                UseProfile(name);
                return true;
            },
            SwitchLayout = path => session.State.CurrentPhase == TimerPhase.NotRunning && ShowLayout(path),
            SwitchSplits = SwitchSplitsFor,
            Screenshot = () =>
            {
                using Bitmap picture = TakeScreenshot();
                using var stream = new MemoryStream();
                picture.Save(stream);
                return stream.ToArray();
            },
            AutoSplitterPath = () => autoSplitting.Path,
            SetGlobalHotkeys = on =>
            {
                if (on != File.Exists(hotkeysSetting))
                {
                    ToggleHotkeys();
                }
            },
        };
        var refresh = new DispatcherTimer(TimeSpan.FromMilliseconds(15), DispatcherPriority.Render, (s, e) => Refresh());
        refresh.Start();

        if (path != null)
        {
            Opened += (s, e) => Run(() => Load(path));
        }

        Opened += (s, e) => RestoreLayout();

        // After loading, which clears the status line that may have to explain a failure.
        if (File.Exists(hotkeysSetting))
        {
            Opened += (s, e) => StartHotkeys();
        }
    }

    private const double EdgeWidth = 6;
    private (WindowEdge Edge, PixelPoint Start, PixelPoint Position, Size Size)? resizing;

    private void ResizeTo((WindowEdge Edge, PixelPoint Start, PixelPoint Position, Size Size) r, PointerEventArgs e)
    {
        var now = this.PointToScreen(e.GetPosition(this));
        double scale = RenderScaling;
        double dx = (now.X - r.Start.X) / scale, dy = (now.Y - r.Start.Y) / scale;
        bool west = r.Edge is WindowEdge.West or WindowEdge.NorthWest or WindowEdge.SouthWest;
        bool east = r.Edge is WindowEdge.East or WindowEdge.NorthEast or WindowEdge.SouthEast;
        bool north = r.Edge is WindowEdge.North or WindowEdge.NorthWest or WindowEdge.NorthEast;
        bool south = r.Edge is WindowEdge.South or WindowEdge.SouthWest or WindowEdge.SouthEast;
        double width = r.Size.Width, height = r.Size.Height;
        int x = r.Position.X, y = r.Position.Y;
        if (east) width = Math.Max(MinWidth, r.Size.Width + dx);
        if (south) height = Math.Max(MinHeight, r.Size.Height + dy);
        if (west)
        {
            width = Math.Max(MinWidth, r.Size.Width - dx);
            x = r.Position.X + (int)((r.Size.Width - width) * scale);
        }

        if (north)
        {
            height = Math.Max(MinHeight, r.Size.Height - dy);
            y = r.Position.Y + (int)((r.Size.Height - height) * scale);
        }

        Width = width;
        Height = height;
        if (west || north) Position = new PixelPoint(x, y);
    }

    /// <returns>The edge or corner of the window at the point, or null for the inside.</returns>
    private WindowEdge? EdgeAt(Point point)
    {
        bool left = point.X < EdgeWidth, right = point.X > Bounds.Width - EdgeWidth;
        bool top = point.Y < EdgeWidth, bottom = point.Y > Bounds.Height - EdgeWidth;
        return (left, right, top, bottom) switch
        {
            (true, _, true, _) => WindowEdge.NorthWest,
            (_, true, true, _) => WindowEdge.NorthEast,
            (true, _, _, true) => WindowEdge.SouthWest,
            (_, true, _, true) => WindowEdge.SouthEast,
            (true, _, _, _) => WindowEdge.West,
            (_, true, _, _) => WindowEdge.East,
            (_, _, true, _) => WindowEdge.North,
            (_, _, _, true) => WindowEdge.South,
            _ => null,
        };
    }

    private static readonly Dictionary<StandardCursorType, Cursor> Cursors = [];

    private static Cursor EdgeCursor(WindowEdge? edge)
    {
        StandardCursorType type = CursorType(edge);
        if (!Cursors.TryGetValue(type, out Cursor cursor))
        {
            Cursors[type] = cursor = new Cursor(type);
        }

        return cursor;
    }

    private static StandardCursorType CursorType(WindowEdge? edge) => edge switch
    {
        WindowEdge.West or WindowEdge.East => StandardCursorType.SizeWestEast,
        WindowEdge.North or WindowEdge.South => StandardCursorType.SizeNorthSouth,
        WindowEdge.NorthWest => StandardCursorType.TopLeftCorner,
        WindowEdge.NorthEast => StandardCursorType.TopRightCorner,
        WindowEdge.SouthWest => StandardCursorType.BottomLeftCorner,
        WindowEdge.SouthEast => StandardCursorType.BottomRightCorner,
        _ => StandardCursorType.Arrow,
    };

    private static WindowIcon AppIcon()
    {
        using Stream stream = AssetLoader.Open(new Uri("avares://LiveSplit.Avalonia/Assets/Icon.ico"));
        return new WindowIcon(stream);
    }

    internal static Bitmap Decode(System.Drawing.Image icon)
    {
        if (icon == null)
        {
            return null;
        }

        try
        {
            using var stream = new MemoryStream(icon.Data);
            return new Bitmap(stream);
        }
        catch (Exception ex)
        {
            // An icon in a format that can't be decoded is left out, not an error.
            Options.Log.Error(ex);
            return null;
        }
    }

    private IBrush Brush(System.Drawing.Color? color)
    {
        System.Drawing.Color value = color ?? session.State.LayoutSettings.TextColor;
        if (!brushes.TryGetValue(value.ToArgb(), out IBrush brush))
        {
            brushes[value.ToArgb()] = brush = new SolidColorBrush(unchecked((uint)value.ToArgb()));
        }

        return brush;
    }

    private static TextBlock Centered(double size)
    {
        return new TextBlock { FontSize = size, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    }

    private static Button Command(string label, Action action)
    {
        // Not focusable, so that Space always reaches the timer instead of pressing a button.
        var button = new Button { Content = label, Focusable = false, Margin = new Thickness(2) };
        button.Click += (s, e) => action();
        return button;
    }

    private void HandleKey(object sender, KeyEventArgs e)
    {
        bool command = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (KeyNames.From(e) is { } key && bindings.Find(key) is { } bound)
        {
            // While global hotkeys run, the hook already reports this key.
            if (hotkeys == null)
            {
                GlobalHotkeys.Apply(bound, session.Timer, Reset);
            }

            e.Handled = true;
            return;
        }

        // Keys that always work while this window has the focus, unless they are bound to something else.
        Action action = (command, e.Key) switch
        {
            (true, Key.O) => () => Run(Open),
            (true, Key.S) => () => Run(() => Save()),
            (false, Key.Space) => Split,
            (false, Key.R) => Reset,
            (false, Key.U) => () => session.Timer.UndoSplit(),
            (false, Key.S) => () => session.Timer.SkipSplit(),
            (false, Key.P) => () => session.Timer.Pause(),
            _ => null,
        };

        if (action != null)
        {
            action();
            e.Handled = true;
        }
    }

    /// <summary>
    /// The right click menu, laid out like the one in the Windows version. Entries for
    /// features that are not ported yet are shown disabled.
    /// </summary>
    private List<object> MenuItems()
    {
        LiveSplitState state = session.State;

        var open = new List<object>();
        foreach (string path in recent.Load())
        {
            // A TextBlock, because underscores in a string header mark access keys.
            var item = Item(null, () => Run(() => OpenRecent(path)));
            item.Header = new TextBlock { Text = Path.GetFileNameWithoutExtension(path) };
            ToolTip.SetTip(item, path);
            open.Add(item);
        }

        if (open.Count > 0)
        {
            open.Add(new Separator());
        }

        open.Add(Item("From File...", () => Run(Open)));
        open.Add(Item("From URL...", () => Run(OpenFromUrl)));
        open.Add(new Separator());
        open.Add(Item("Edit History", () => Run(EditHistory)));

        var control = new List<object>
        {
            Item(state.CurrentPhase == TimerPhase.NotRunning ? "Start" : "Split", Split,
                state.CurrentPhase is TimerPhase.NotRunning or TimerPhase.Running),
            Item("Reset", Reset, state.CurrentPhase != TimerPhase.NotRunning),
            Item("Undo Split", () => session.Timer.UndoSplit(), state.CurrentSplitIndex > 0),
            Item("Skip Split", () => session.Timer.SkipSplit(),
                state.CurrentPhase is TimerPhase.Running or TimerPhase.Paused && state.CurrentSplitIndex < state.Run.Count - 1),
            Item(state.CurrentPhase == TimerPhase.Paused ? "Resume" : "Pause", () => session.Timer.Pause(),
                state.CurrentPhase is TimerPhase.Running or TimerPhase.Paused),
            Item("Undo All Pauses", () => session.Timer.UndoAllPauses(), state.PauseTime != null),
            new Separator(),
            Check("Global Hotkeys", File.Exists(hotkeysSetting), ToggleHotkeys),
            Submenu("Hotkey Profile", ProfileItems()),
            Item("Load Auto Splitter...", () => Run(LoadAutoSplitter)),
            Item("Unload Auto Splitter", UnloadAutoSplitter, autoSplitting.IsLoaded),
            Item(server.ServerState == ServerType.TCP ? "Stop TCP Server" : "Start TCP Server",
                () => ToggleServer(ServerType.TCP), server.ServerState != ServerType.Websocket),
            Item(server.ServerState == ServerType.Websocket ? "Stop WebSocket Server" : "Start WebSocket Server",
                () => ToggleServer(ServerType.Websocket), server.ServerState != ServerType.TCP),
        };

        var compare = new List<object>();
        foreach (string name in state.Run.Comparisons)
        {
            // As on Windows, the user's own comparisons come first, set apart from the generated ones.
            if (compare.Count == state.Run.CustomComparisons.Count)
            {
                compare.Add(new Separator());
            }

            compare.Add(Choice(name, state.CurrentComparison == name, () => state.CurrentComparison = name));
        }

        compare.Add(new Separator());
        compare.Add(Choice("Real Time", state.CurrentTimingMethod == TimingMethod.RealTime,
            () => state.CurrentTimingMethod = TimingMethod.RealTime));
        compare.Add(Choice("Game Time", state.CurrentTimingMethod == TimingMethod.GameTime,
            () => state.CurrentTimingMethod = TimingMethod.GameTime));

        return
        [
            Item("Edit Splits...", () => Run(EditSplits), state.CurrentPhase == TimerPhase.NotRunning),
            Submenu("Open Splits", open),
            Item("Save Splits", () => Run(() => Save())),
            Item("Save Splits As...", () => Run(() => Save(true))),
            Item("Close Splits", () => Run(CloseSplits)),
            new Separator(),
            Submenu("Control", control),
            Submenu("Compare Against", compare),
            new Separator(),
            Item("Share...", () => Run(Share)),
            Races("racetime.gg Races", RaceList.Racetime, RaceList.RacetimeSite),
            Races("SRL Races", RaceList.SpeedRunsLive),
            new Separator(),
            Item("Edit Layout...", () => Run(EditLayout), layoutImage.Layout != null),
            Submenu("Open Layout",
            [
                Item("From File...", () => Run(OpenLayout), state.CurrentPhase == TimerPhase.NotRunning),
                Choice("Default", layoutImage.Layout == null, () =>
                {
                    CloseLayout();
                    Remember(null);
                }),
            ]),
            Item("Save Layout", () => Run(() => SaveLayout(false)), layoutImage.Layout != null),
            Item("Save Layout As...", () => Run(() => SaveLayout(true)), layoutImage.Layout != null),
            new Separator(),
            Item("Settings", () => Run(EditHotkeys)),
            Submenu("Language", LanguageItems()),
            new Separator(),
            Item("About", () => Run(About)),
            Item("Exit", Close),
        ];
    }

    private List<object> ProfileItems()
    {
        var items = new List<object>();
        foreach (string name in profiles.Names)
        {
            // Names are the user's own, so they are not translated.
            MenuItem item = Choice(name, name == profiles.Current, () => UseProfile(name));
            item.Header = name;
            items.Add(item);
        }

        items.Add(new Separator());
        items.Add(Item("New Profile...", () => Run(NewProfile)));
        items.Add(Item("Delete Profile", DeleteProfile, profiles.Current != HotkeyProfiles.DefaultName));
        return items;
    }

    private void UseProfile(string name)
    {
        profiles.Switch(name);
        profiles.Remember(session.Run.FilePath, name);
        bindings = profiles.Load(name);
        if (hotkeys != null)
        {
            StopHotkeys();
            StartHotkeys();
        }

        status.Text = F("Hotkey profile: {0}", name);
    }

    private async Task NewProfile()
    {
        string name = await new UrlDialog("New Hotkey Profile", "Name:", "") { Icon = Icon }.ShowDialog<string>(this);
        name = name?.Trim();
        if (name == null)
        {
            return;
        }

        // It starts as a copy of the one in use, and is the one used from then on.
        if (profiles.Create(name, profiles.Current))
        {
            UseProfile(name);
        }
        else
        {
            status.Text = F("Cannot use the name {0}", name);
        }
    }

    private void DeleteProfile()
    {
        string name = profiles.Current;
        if (profiles.Delete(name))
        {
            UseProfile(HotkeyProfiles.DefaultName);
        }
    }

    private static List<object> LanguageItems()
    {
        // Languages are shown by their own names, which are not translated.
        var items = new List<object> { Choice("Follow System", Texts.Setting == "", () => Texts.Choose("")) };
        foreach (LiveSplit.Localization.AppLanguage language in Texts.Languages)
        {
            MenuItem item = Choice(language.DisplayName, Texts.Setting == language.Code, () => Texts.Choose(language.Code));
            item.Header = language.DisplayName;
            items.Add(item);
        }

        return items;
    }

    private static MenuItem Item(string header, Action action, bool enabled = true)
    {
        var item = new MenuItem { Header = header == null ? null : T(header), IsEnabled = enabled };
        item.Click += (s, e) => action?.Invoke();
        return item;
    }

    private static MenuItem Choice(string header, bool chosen, Action action)
    {
        MenuItem item = Item(header, action);
        item.ToggleType = MenuItemToggleType.Radio;
        item.IsChecked = chosen;
        return item;
    }

    private static MenuItem Check(string header, bool isChecked, Action action)
    {
        MenuItem item = Item(header, action);
        item.ToggleType = MenuItemToggleType.CheckBox;
        item.IsChecked = isChecked;
        return item;
    }

    private static MenuItem Submenu(string header, List<object> items)
    {
        return new MenuItem { Header = T(header), ItemsSource = items };
    }

    /// <summary>
    /// A list of the current races, fetched when it is looked at. A race opens in the web browser.
    /// </summary>
    private MenuItem Races(string header, Func<Task<List<Race>>> fetch, Uri newRace = null)
    {
        var menu = Submenu(header, [Item("Loading...", null, false)]);
        // Race titles are longer than the theme's menus are wide.
        menu.Resources["FlyoutThemeMaxWidth"] = 800.0;
        bool loading = false;
        menu.SubmenuOpened += async (s, e) =>
        {
            if (loading)
            {
                return;
            }

            loading = true;
            var items = new List<object>();
            try
            {
                List<Race> races = await fetch();
                // As on Windows, the races that can still be entered come first.
                foreach (bool started in new[] { false, true })
                {
                    List<Race> group = races.FindAll(x => x.StartedAt != null == started);
                    foreach (Race race in group)
                    {
                        MenuItem item = Item(null, () => Browse(race.Page));
                        item.Header = new TextBlock { Text = race.Title(DateTimeOffset.UtcNow) };
                        items.Add(item);
                    }

                    if (group.Count > 0)
                    {
                        items.Add(new Separator());
                    }
                }

                if (races.Count == 0)
                {
                    items.Add(Item(T("No races right now"), null, false));
                }
            }
            catch (Exception ex)
            {
                Options.Log.Error(ex);
                items.Add(Item(T("The races could not be loaded"), null, false));
                items.Add(new Separator());
            }

            if (newRace != null)
            {
                if (items[^1] is not Separator)
                {
                    items.Add(new Separator());
                }

                items.Add(Item(T("New Race..."), () => Browse(newRace)));
            }
            else if (items[^1] is Separator)
            {
                items.RemoveAt(items.Count - 1);
            }

            menu.ItemsSource = items;
            loading = false;
        };
        return menu;
    }

    private async void Browse(Uri address)
    {
        try
        {
            await Launcher.LaunchUriAsync(address);
        }
        catch (Exception ex)
        {
            Options.Log.Error(ex);
        }
    }

    private async Task LoadAutoSplitter()
    {
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("Load Auto Splitter"),
            FileTypeFilter = [new FilePickerFileType(T("Auto splitters")) { Patterns = ["*.wasm"] }],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path)
        {
            return;
        }

        if (autoSplitting.Load(path) is { } problem)
        {
            status.Text = T(problem);
            return;
        }

        File.WriteAllText(autoSplitterSetting, path);
        status.Text = F("Auto splitter loaded: {0}", Path.GetFileName(path));
    }

    private void UnloadAutoSplitter()
    {
        autoSplitting.Unload();
        File.Delete(autoSplitterSetting);
        status.Text = T("Auto splitter unloaded.");
    }

    private async Task OpenLayout()
    {
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("Open Layout"),
            FileTypeFilter = [new FilePickerFileType(T("Layouts")) { Patterns = ["*.lsl", "*.ls1l"] }],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path || session.State.CurrentPhase != TimerPhase.NotRunning)
        {
            return;
        }

        if (ShowLayout(path))
        {
            Remember(path);
        }
    }

    private bool ShowLayout(string path)
    {
        OriginalLayout layout = null;
        try
        {
            layout = OriginalLayout.Load(path);
            layout.Follow(session);
        }
        catch (Exception ex)
        {
            layout?.Dispose();
            Options.Log.Error(ex);
            status.Text = F("The layout could not be opened. {0}", ex.Message);
            return false;
        }

        layoutImage.Use(layout);
        body.IsVisible = false;
        MinWidth = MinHeight = 50;
        Width = layout.Width;
        Height = layout.Height;
        status.Text = layout.Missing.Count == 0 ? "" : F("Not shown, as they are not ported: {0}", string.Join(", ", layout.Missing));
        if (layout.Missing.Count > 0)
        {
            string notice = status.Text;
            DispatcherTimer.RunOnce(() =>
            {
                if (status.Text == notice)
                {
                    status.Text = "";
                }
            }, TimeSpan.FromSeconds(8));
        }

        return true;
    }

    /// <summary>Opens the layout that was in use when the application was last closed.</summary>
    private void RestoreLayout()
    {
        try
        {
            if (File.Exists(layoutSetting))
            {
                ShowLayout(File.ReadAllText(layoutSetting).Trim());
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Options.Log.Error(ex);
        }
    }

    private void Remember(string layout)
    {
        try
        {
            if (layout == null)
            {
                File.Delete(layoutSetting);
            }
            else
            {
                File.WriteAllText(layoutSetting, layout);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Options.Log.Error(ex);
            status.Text = T("The choice of layout could not be remembered.");
        }
    }

    private async Task EditLayout()
    {
        if (layoutImage.Layout is not { } layout)
        {
            return;
        }

        // As for the other dialogs, so that no key is kept from the text.
        StopHotkeys();
        try
        {
            layout.BeginEdit();
            bool keep = await new LayoutEditorDialog(layout) { Icon = Icon }.ShowDialog<bool>(this);
            string saved = layout.EndEdit(keep, (int)Math.Round(layoutImage.Bounds.Width), (int)Math.Round(layoutImage.Bounds.Height));
            if (keep && saved != null)
            {
                Remember(saved);
                status.Text = F("Saved as {0}", Path.GetFileName(saved));
                DispatcherTimer.RunOnce(() => status.Text = "", TimeSpan.FromSeconds(4));
            }
        }
        finally
        {
            if (File.Exists(hotkeysSetting))
            {
                StartHotkeys();
            }
        }
    }

    private async Task SaveLayout(bool choose)
    {
        if (layoutImage.Layout is not { } layout)
        {
            return;
        }

        string path = layout.FilePath;
        if (choose)
        {
            IStorageFile file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = T("Save Layout"),
                SuggestedFileName = Path.GetFileName(layout.IsOriginal ? path : OriginalLayout.OwnPath(path)),
                // A layout that has been edited can no longer be written as one from Windows.
                DefaultExtension = layout.IsOriginal ? "lsl" : "ls1l",
                FileTypeChoices = layout.IsOriginal
                    ? [new FilePickerFileType(T("LiveSplit layouts")) { Patterns = ["*.lsl"] }]
                    : [new FilePickerFileType(T("Edited layouts")) { Patterns = ["*.ls1l"] }],
            });
            path = file?.TryGetLocalPath();
        }

        if (path == null || layoutImage.Layout != layout)
        {
            return;
        }

        layout.Save(path, (int)Math.Round(layoutImage.Bounds.Width), (int)Math.Round(layoutImage.Bounds.Height));
        Remember(layout.FilePath);
        status.Text = T("Layout saved");
        DispatcherTimer.RunOnce(() =>
        {
            if (status.Text == T("Layout saved"))
            {
                status.Text = "";
            }
        }, TimeSpan.FromSeconds(3));
    }

    /// <summary>A video named in a layout from Windows, looked for next to the layout and the splits too.</summary>
    private string FindVideo(string path)
    {
        if (File.Exists(path))
        {
            return path;
        }

        string name = path.Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];
        string layoutFolder = layoutImage.Layout?.FilePath is { } layout ? Path.GetDirectoryName(layout) : null;
        string[] folders =
        [
            layoutFolder,
            layoutFolder == null ? null : Path.Combine(layoutFolder, "videos"),
            Path.GetDirectoryName(session.Run.FilePath),
            Path.Combine(Path.GetDirectoryName(hotkeysSetting), "videos"),
        ];
        return folders.Where(x => !string.IsNullOrEmpty(x)).Select(x => Path.Combine(x, name)).FirstOrDefault(File.Exists);
    }

    /// <summary>A definition file named in a layout from Windows, which is where that was, so it is looked for next to the layout.</summary>
    private string FindDefinitions(string path)
    {
        if (File.Exists(path))
        {
            return path;
        }

        string name = path.Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];
        string[] folders =
        [
            layoutImage.Layout?.FilePath is { } layout ? Path.GetDirectoryName(layout) : null,
            Path.GetDirectoryName(session.Run.FilePath),
            Path.Combine(Path.GetDirectoryName(hotkeysSetting), "usb2snes"),
        ];
        return folders.Where(x => !string.IsNullOrEmpty(x)).Select(x => Path.Combine(x, name)).FirstOrDefault(File.Exists);
    }

    // The commands of the server save and open without asking, so they never discard anything.
    private bool SaveLayoutFor(string path)
    {
        if (layoutImage.Layout is not { } layout)
        {
            return false;
        }

        if (path != null && !path.EndsWith(layout.IsOriginal ? ".lsl" : ".ls1l", StringComparison.Ordinal))
        {
            return false;
        }

        layout.Save(path ?? layout.FilePath, (int)Math.Round(layoutImage.Bounds.Width), (int)Math.Round(layoutImage.Bounds.Height));
        Remember(layout.FilePath);
        return true;
    }

    private bool SaveSplitsFor(string path)
    {
        path ??= session.Run.FilePath;
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        session.Save(path);
        recent.Add(path);
        return true;
    }

    private bool SwitchSplitsFor(string path)
    {
        if (session.State.CurrentPhase != TimerPhase.NotRunning || session.Run.HasChanged)
        {
            return false;
        }

        Load(path);
        return true;
    }

    private void CloseLayout()
    {
        if (layoutImage.Layout == null)
        {
            return;
        }

        layoutImage.Use(null);
        body.IsVisible = true;
        MinWidth = 260;
        MinHeight = 240;
        Width = 360;
        Height = 600;
    }

    private void FollowWithLayout(RunSession next)
    {
        try
        {
            layoutImage.Layout?.Follow(next);
        }
        catch (Exception ex)
        {
            Options.Log.Error(ex);
            CloseLayout();
            status.Text = ex.Message;
        }
    }

    private async Task EditSplits()
    {
        if (session.State.CurrentPhase != TimerPhase.NotRunning)
        {
            return;
        }

        // As for the hotkey settings, so that no key is kept from the editor.
        StopHotkeys();
        try
        {
            RunEditor editor = session.Edit();
            if (await new SplitsEditor(editor) { Icon = Icon }.ShowDialog<bool>(this))
            {
                RunSession edited = session.Apply(editor);
                if (edited != session)
                {
                    Show(edited);
                    status.Text = "";
                }
            }
        }
        finally
        {
            if (File.Exists(hotkeysSetting))
            {
                StartHotkeys();
            }
        }
    }

    private async Task Share()
    {
        // As for the other dialogs, so that no key is kept from the text.
        StopHotkeys();
        try
        {
            await new ShareDialog(session, TakeScreenshot) { Icon = Icon }.ShowDialog(this);
        }
        finally
        {
            if (File.Exists(hotkeysSetting))
            {
                StartHotkeys();
            }
        }
    }

    private Bitmap TakeScreenshot()
    {
        double scale = RenderScaling;
        var picture = new RenderTargetBitmap(PixelSize.FromSize(ClientSize, scale), new Vector(96 * scale, 96 * scale));
        picture.Render(this);
        return picture;
    }

    private async Task EditHotkeys()
    {
        // Stopped meanwhile, as keys taken by the hook might not reach the dialog.
        StopHotkeys();
        try
        {
            if (await new HotkeyDialog(bindings) { Icon = Icon }.ShowDialog<HotkeyBindings>(this) is { } changed)
            {
                bindings = changed;
                profiles.Save(profiles.Current, bindings);
            }
        }
        finally
        {
            if (File.Exists(hotkeysSetting))
            {
                StartHotkeys();
            }
        }
    }

    private void ToggleServer(ServerType type)
    {
        try
        {
            if (server.ServerState == type)
            {
                server.Stop();
                status.Text = T("Server stopped");
                return;
            }

            if (type == ServerType.TCP)
            {
                server.StartTcp();
                status.Text = F("TCP server on port {0}", server.Port);
            }
            else
            {
                server.StartWs();
                status.Text = F("WebSocket server on port {0}, path /livesplit", server.Port);
            }
        }
        catch (Exception ex) when (ex is SocketException or HttpListenerException)
        {
            Options.Log.Error(ex);
            status.Text = F("Could not start the server on port {0}: {1}", server.Port, ex.Message);
        }
    }

    private void ToggleHotkeys()
    {
        try
        {
            // Follows the saved setting, so that it can be turned off even while the hotkeys fail to start.
            if (!File.Exists(hotkeysSetting))
            {
                // Remembered even if it fails, so that it takes effect once permission is granted.
                File.WriteAllText(hotkeysSetting, "enabled");
                StartHotkeys();
            }
            else
            {
                StopHotkeys();
                File.Delete(hotkeysSetting);
                status.Text = T("Global hotkeys off");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Options.Log.Error(ex);
            status.Text = F("Failed: {0}", ex.Message);
        }
    }

    private void StartHotkeys()
    {
        try
        {
            hotkeys = GlobalHotkeys.Start(bindings, action => Dispatcher.UIThread.Post(() => HotkeyPressed(action)));
            status.Text = T("Global hotkeys on");
        }
        catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException)
        {
            Options.Log.Error(ex);
            Console.Error.WriteLine(ex.Message);
            status.Text = F("No global hotkeys. {0}", ex.Message);
        }
    }

    private void StopHotkeys()
    {
        hotkeys?.Dispose();
        hotkeys = null;
    }

    private void HotkeyPressed(HotkeyAction action)
    {
        // Ignored while a question or file picker is open.
        if (!busy && hotkeys != null)
        {
            GlobalHotkeys.Apply(action, session.HotkeyTimer, Reset);
        }
    }

    private async Task OpenRecent(string path)
    {
        if (await OfferToSave())
        {
            await Load(path);
        }
    }

    private async Task OpenFromUrl()
    {
        // As for the other dialogs, so that no key is kept from the address.
        StopHotkeys();
        string url;
        try
        {
            url = await new UrlDialog { Icon = Icon }.ShowDialog<string>(this);
        }
        finally
        {
            if (File.Exists(hotkeysSetting))
            {
                StartHotkeys();
            }
        }

        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        status.Text = T("Downloading...");
        RunSession downloaded;
        try
        {
            downloaded = await RunSession.Download(url);
        }
        catch (Exception ex)
        {
            Options.Log.Error(ex);
            status.Text = "";
            string problem = ex switch
            {
                ArgumentException => ex.Message,
                HttpRequestException or TaskCanceledException => F("The splits file couldn't be downloaded.\n{0}", ex.Message),
                _ => T("That was not recognized as a splits file."),
            };
            await Ask("Open Splits from URL", problem, "OK");
            return;
        }

        status.Text = "";
        if (await OfferToSave())
        {
            Show(downloaded);
        }
    }

    private async Task EditHistory()
    {
        if (await new HistoryDialog(recent.Load()) { Icon = Icon }.ShowDialog<IReadOnlyList<string>>(this) is { } kept)
        {
            recent.Save(kept);
        }
    }

    private async Task CloseSplits()
    {
        if (await OfferToSave())
        {
            Show(RunSession.CreateEmpty());
            status.Text = "";
        }
    }

    public void ShowAbout()
    {
        Run(About);
    }

    private Task About()
    {
        return Ask("About LiveSplit", "LiveSplit for macOS and Linux (experimental port)", "OK");
    }

    private void Reset()
    {
        Run(ConfirmReset);
    }

    /// <returns>Whether the timer is now reset.</returns>
    private async Task<bool> ConfirmReset()
    {
        string answer = session.HasNewBestTimes()
            ? await Ask("Update Times?", "You have beaten some of your best times.\nDo you want to update them?", "Yes", "No", "Cancel")
            : "Yes";

        if (answer is "Yes" or "No")
        {
            session.Timer.Reset(answer == "Yes");
            return true;
        }

        return false;
    }

    private async Task<string> Ask(string title, string question, params string[] answers)
    {
        var dialog = new Window
        {
            Icon = Icon,
            Title = T(title),
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (string answer in answers)
        {
            buttons.Children.Add(Command(T(answer), () => dialog.Close(answer)));
        }

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 12,
            Children = { new TextBlock { Text = T(question) }, buttons },
        };

        // Like a Windows message box, Escape dismisses without choosing anything.
        dialog.KeyDown += (s, e) =>
        {
            if (e.Key == Key.Escape)
            {
                dialog.Close(null);
            }
        };

        return await dialog.ShowDialog<string>(this);
    }

    private void Split()
    {
        switch (session.State.CurrentPhase)
        {
            case TimerPhase.NotRunning: session.Timer.Start(); break;
            case TimerPhase.Paused: session.Timer.Pause(); break;
            default: session.Timer.Split(); break;
        }
    }

    /// <summary>
    /// Runs a file operation, one at a time, and reports its failure in the window.
    /// </summary>
    private async void Run(Func<Task> operation)
    {
        if (busy)
        {
            return;
        }

        busy = true;
        try
        {
            await operation();
        }
        catch (Exception ex)
        {
            Options.Log.Error(ex);
            Console.Error.WriteLine(ex);
            status.Text = F("Failed: {0}", ex.Message);
        }
        finally
        {
            busy = false;
        }
    }

    private async Task Open()
    {
        if (!await OfferToSave())
        {
            return;
        }

        if (!StorageProvider.CanOpen)
        {
            status.Text = T("No file picker available. Pass the splits file on the command line.");
            return;
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = T("Open splits") });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
        {
            await Load(path);
        }
    }

    private Task Load(string path)
    {
        Show(RunSession.Load(path));
        recent.Add(path);
        status.Text = "";
        // The profile that was used with these splits comes back with them.
        if (profiles.For(path) is { } remembered && remembered != profiles.Current)
        {
            UseProfile(remembered);
        }
        return Task.CompletedTask;
    }

    private async Task<bool> Save(bool choosePath = false)
    {
        string path = choosePath ? null : session.Run.FilePath;
        if (string.IsNullOrEmpty(path))
        {
            IStorageFile file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = T("Save splits"),
                DefaultExtension = "lss",
                FileTypeChoices = [SplitsFiles],
            });
            path = file?.TryGetLocalPath();
        }

        if (path == null)
        {
            return false;
        }

        session.Save(path);
        recent.Add(path);
        status.Text = T("Saved");
        return true;
    }

    /// <returns>Whether it is fine to discard the current run now.</returns>
    private async Task<bool> OfferToSave()
    {
        // Finish any attempt first, so that its times are part of what gets saved.
        if (session.State.CurrentPhase != TimerPhase.NotRunning && !await ConfirmReset())
        {
            return false;
        }

        if (!session.Run.HasChanged)
        {
            return true;
        }

        return await Ask("Unsaved changes", "Save changes to your splits?", "Save", "Discard", "Cancel") switch
        {
            "Save" => await Save(),
            "Discard" => true,
            _ => false,
        };
    }

    private void ConfirmClose(object sender, WindowClosingEventArgs e)
    {
        if (closeConfirmed || !session.Run.HasChanged)
        {
            return;
        }

        e.Cancel = true;
        Run(async () =>
        {
            if (await OfferToSave())
            {
                closeConfirmed = true;
                Close();
            }
        });
    }

    private void Show(RunSession next)
    {
        session = next;
        server?.Follow(next);
        autoSplitting.Follow(next);
        usb2Snes.Follow(next);
        FollowWithLayout(next);
        IRun run = session.Run;
        game.Text = run.GameName;
        category.Text = run.CategoryName;
        gameIcon.Source = Decode(run.GameIcon);
        gameIcon.IsVisible = gameIcon.Source != null;
        Bitmap[] icons = run.Select(x => Decode(x.Icon)).ToArray();
        bool anyIcons = icons.Any(x => x != null);
        rows.Children.Clear();
        cells = new (TextBlock, TextBlock, TextBlock, Border)[run.Count];
        shownIndex = int.MinValue;

        for (int i = 0; i < run.Count; i++)
        {
            var name = new TextBlock { Text = run[i].Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var delta = new TextBlock { Width = 70, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            var time = new TextBlock { Width = 70, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            var line = new DockPanel();
            DockPanel.SetDock(time, Dock.Right);
            DockPanel.SetDock(delta, Dock.Right);
            line.Children.Add(time);
            line.Children.Add(delta);
            if (anyIcons)
            {
                // Segments without an icon keep the space, so that the names stay aligned.
                var icon = new Image { Source = icons[i], Width = 20, Height = 20, Margin = new Thickness(0, 0, 6, 0) };
                DockPanel.SetDock(icon, Dock.Left);
                line.Children.Add(icon);
            }

            line.Children.Add(name);

            var row = new Border { Child = line, Padding = new Thickness(8, 3) };
            rows.Children.Add(row);
            cells[i] = (name, delta, time, row);
        }

        Refresh();
    }

    private void Refresh()
    {
        worldRecords.Update(layoutImage.Layout, session.Run.GameName, session.Run.CategoryName, T);

        // Thirty frames a second are plenty for a layout, which is drawn without the graphics card.
        if (layoutImage.Layout != null && DateTime.UtcNow - drawn >= TimeSpan.FromMilliseconds(33))
        {
            drawn = DateTime.UtcNow;
            layoutImage.Draw(RenderScaling);
        }

        autoSplitting.Poll();
        if (layoutImage.Layout != usb2SnesLayout)
        {
            usb2SnesLayout = layoutImage.Layout;
            usb2Snes.Use(usb2SnesLayout?.Usb2Snes);
        }

        layoutVideos.Update(layoutImage.Layout, session);
        if (layoutVideos.Status != videoStatus)
        {
            videoStatus = layoutVideos.Status;
            status.Text = videoStatus.Length == 0 ? "" : T(videoStatus);
        }

        _ = usb2Snes.Poll();
        if (usb2Snes.IsActive && usb2Snes.Status != usb2SnesStatus)
        {
            usb2SnesStatus = usb2Snes.Status;
            status.Text = usb2SnesStatus.Length == 0 ? "" : "USB2SNES: " + T(usb2SnesStatus);
        }

        LiveSplitState state = session.State;
        TimingMethod method = state.CurrentTimingMethod;
        string comparison = state.CurrentComparison;
        // Like the Windows timer, fall back to real time while there is no game time.
        timer.Text = timerFormat.Format(state.CurrentTime[method] ?? state.CurrentTime.RealTime);

        for (int i = 0; i < cells.Length; i++)
        {
            ISegment segment = state.Run[i];
            bool done = state.CurrentPhase != TimerPhase.NotRunning && i < state.CurrentSplitIndex;
            TimeSpan? target = segment.Comparisons[comparison][method];
            TimeSpan? delta = done ? segment.SplitTime[method] - target : null;

            // Remote commands can rename segments.
            cells[i].Name.Text = segment.Name;
            cells[i].Time.Text = splitFormat.Format(done ? segment.SplitTime[method] : target);
            cells[i].Delta.Text = delta == null ? "" : deltaFormat.Format(delta);
            cells[i].Delta.Foreground = Brush(delta == null ? null
                : LiveSplitStateHelper.GetSplitColor(state, delta, i, true, true, comparison, method));
            cells[i].Row.Background = i == state.CurrentSplitIndex ? Highlight : Brushes.Transparent;
        }

        attempts.Text = state.Run.AttemptCount.ToString();
        (bool isLive, TimeSpan? change, System.Drawing.Color? color) = session.PreviousSegment();
        previousLabel.Text = isLive ? T("Live Segment") : T("Previous Segment");
        previousValue.Text = deltaFormat.Format(change);
        previousValue.Foreground = Brush(color);

        if (shownIndex != state.CurrentSplitIndex)
        {
            shownIndex = state.CurrentSplitIndex;
            if (shownIndex >= 0 && shownIndex < cells.Length)
            {
                cells[shownIndex].Row.BringIntoView();
            }
            else if (shownIndex < 0)
            {
                scroll.Offset = default;
            }
        }
    }
}
