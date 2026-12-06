<h1> <img src="https://raw.githubusercontent.com/LiveSplit/LiveSplit/master/res/Icon.svg" alt="LiveSplit" height="42" align="top"/> LiveSplit</h1>

[![GitHub release](https://img.shields.io/github/release/LiveSplit/LiveSplit.svg)](https://github.com/LiveSplit/LiveSplit/releases/latest)
[![GitHub license](https://img.shields.io/badge/license-MIT-blue.svg)](https://raw.githubusercontent.com/LiveSplit/LiveSplit/master/LICENSE)
[![Build Status](https://github.com/LiveSplit/LiveSplit/workflows/CI/badge.svg)](https://github.com/LiveSplit/LiveSplit/actions)
[![GitHub issues](https://img.shields.io/github/issues/LiveSplit/LiveSplit.svg?style=plastic)](https://github.com/LiveSplit/LiveSplit/issues)

LiveSplit is a timer program for speedrunners that is both easy to use and full of features.
<p align="center">
  <img src="https://raw.githubusercontent.com/LiveSplit/LiveSplit.github.io/master/images/livesplittimer.png" alt="LiveSplit"/>
</p>

## Features

**Speedrun.com Integration:** [Speedrun.com](http://speedrun.com) is fully integrated into LiveSplit. You can browse their leaderboards, download splits, and even submit your own runs directly from LiveSplit. You can also show the World Records for the games you run with the World Record Component.

**Accurate Timing:** LiveSplit automatically synchronizes with an atomic clock over the Internet to estimate inaccuracies of the local timer in the PC. LiveSplit's timer automatically adjusts the local timer to fix those inaccuracies.

**Game Time and Auto Splitting:** LiveSplit will automatically detect if Game Time and/or Auto Splitting is available for a game and let you activate it in the Splits Editor. Game Time is automatically read directly from an emulator or PC game, and you can use it by switching to Game Time under Compare Against.

**Video Component:** With the Video Component, you can play a video from a local file alongside your run. The video will start when you start your run and stop whenever you reset. You can also specify at what point the video should start at.

**Racing:** In LiveSplit, you are able to start and join races on [SpeedRunsLive](http://www.speedrunslive.com/) or [racetime.gg](https://racetime.gg/) within LiveSplit itself. The timer automatically starts when the race begins and automatically writes ``.done`` whenever you complete the race. Also, you are able to compare your current run with the other runners during the race, as long as they use LiveSplit as well.

**Comparisons:** In LiveSplit, you are able to dynamically switch between multiple comparisons, even mid-run. You can either compare your run to comparisons that you define yourself or compare it to multiple automatically generated comparisons, like your Sum of Best Segments or your average run. While racing on [SpeedRunsLive](http://www.speedrunslive.com/), comparisons for the other runners are automatically generated as well.

**Layout System:** Users can modify every part of LiveSplit’s appearance using Layouts. Every user has the ability to add or remove parts along with being able to rearrange and customize each part of LiveSplit. You can even use your own background images.

**Dynamic Resizing:** LiveSplit can be resized to any size so that it looks good on stream. As LiveSplit’s size is changed, all of its parts are automatically scaled up in order to preserve its appearance.

**Sharing Runs:** Any run can be shared to [Speedrun.com](http://speedrun.com/), [X (Twitter)](https://twitter.com/), and [Bluesky](https://bsky.app/). You can also share a screenshot of your splits to [Imgur](http://imgur.com/) or save it as a file. Your [Twitch](http://www.twitch.tv/) title can be updated as well based on the game you are playing.

**Component Development:** Anyone can develop their own components that can easily be shared and used with LiveSplit. Additional downloadable components can be found in the [Components Section](https://livesplit.org/components/).

## Contributing

We need your help!

You can browse the [Issues](https://github.com/LiveSplit/LiveSplit/issues) to find good issues to get started with. Select one that is not already done or in progress, assign yourself, and drag it over to "In Progress".

 1. [Fork](https://github.com/LiveSplit/LiveSplit/fork) the project
 2. Clone your forked repo: `git clone --recursive https://github.com/YourUsername/LiveSplit.git`
 3. Create your feature/bugfix branch: `git checkout -b new-feature`
 4. Commit your changes to your new branch: `git commit -am 'Add a new feature'`
 5. Push to the branch: `git push origin new-feature`
 6. Create a new Pull Request!

## Compiling

LiveSplit uses .NET Framework 4.8. To compile LiveSplit, you need the following components installed:
- [.NET 10.0 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
- [.NET Framework 4.8 Developer Pack](https://dotnet.microsoft.com/en-us/download/dotnet-framework/thank-you/net48-developer-pack-offline-installer)

After cloning, simply run `dotnet build LiveSplit.slnx` from the root of the repository.

To use Visual Studio, you must install a version that supports the .NET SDK version you installed. At the time of writing, the most recent version is [Visual Studio 2026](https://visualstudio.microsoft.com/vs/community).

## Common Compiling Issues
1. No submodules pulled in when you fork/clone the repo which causes the project not to build. There are two ways to remedy this:
 - Cloning for the first time: `git clone --recursive https://github.com/LiveSplit/LiveSplit.git`
 - If already cloned, execute this in the root directory: `git submodule update --init --recursive`

## macOS and Linux (experimental)

`src/LiveSplit.Avalonia` is an early cross-platform port. It opens and saves splits files and times runs, with local and global hotkeys. Layouts are shown with livesplit-core, and auto splitters run through its runtime (see below).

It needs the [.NET 10.0 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0), [Rust](https://rustup.rs/) (to build `livesplit-core`) and the git submodules.

```
dotnet test LiveSplit.Portable.slnx
dotnet run --project src/LiveSplit.Avalonia -- path/to/splits.lss
```

To build a standalone app with the LiveSplit icon (`artifacts/package/LiveSplit.app` on macOS, or a folder containing `install-menu-entry.sh` on Linux):

```
src/LiveSplit.Avalonia/package.sh
```

| Action | Keys |
| --- | --- |
| Start / split | Space, Numpad 1 |
| Reset | R, Numpad 3 |
| Undo split | U, Numpad 8 |
| Skip split | S, Numpad 2 |
| Pause | P, Numpad 5 |
| Previous / next comparison | Numpad 4 / 6 |
| Open / save | Ctrl or Cmd + O / S |

Right click the window for a menu like the Windows one. Entries for features that are not ported yet are disabled.

### Global hotkeys

Turn on Control -> Global Hotkeys to use the hotkeys while another program has the focus. As on Windows they start out off, and a second press within a fraction of a second is ignored. They default to Numpad 1, 3, 8, 2, 4 and 6 (as in the table above); change them under Settings, for example on a keyboard without a number pad.

- **macOS:** allow LiveSplit under System Settings -> Privacy & Security -> Accessibility, then restart it. When started with `dotnet run`, the permission belongs to the terminal instead. The packaged app is only ad-hoc signed, so after rebuilding it you may have to remove and add the permission again.
- **Linux:** members of the `input` group get the keys read directly from the keyboard. Otherwise X11 is used, where the keys don't reach other programs, and under Wayland they are only seen while an X11 program has the focus.

### Editing splits

Right click -> Edit Splits, available while no attempt is running, changes the game and category, offset, attempt count, icons, segments and their personal best and best segment times. Speedrun.com details, custom comparisons, attempt history and auto splitters can't be edited yet.

Right click -> Open Splits also opens splits from a web address, and edits the list of recent files.

Right click -> Control starts the TCP or WebSocket server on port 16834, with the commands listed under [The LiveSplit Server](#the-livesplit-server). Saving and switching layouts and splits, screenshots, the auto splitter path and enabling global hotkeys work as on Windows, except that they never ask: switching splits is refused (False) during an attempt or with unsaved changes, and a layout can only be saved with the extension it already has. The named pipe is open from the start, as on Windows: on macOS and Linux it is a Unix socket, `CoreFxPipe_LiveSplit` in the temp folder (`$TMPDIR`), with the same line protocol. Right click -> Control -> Hotkey Profile chooses between sets of hotkeys, makes a new one as a copy of the current one, or deletes it (Settings changes the keys of the current one). The profile that was used with a splits file comes back when it is opened, and `gethotkeyprofile` and `switchhotkeyprofile <name>` work; the global hotkeys switch is shared by all profiles. As on Windows there is no authentication: while a server runs, anyone who can reach this computer on that port can control the timer.

Right click -> Share saves a screenshot, exports an Excel sheet, or opens a post on X in your browser. It can also upload the picture to Imgur (anonymous, public to anyone with the link), post it to Bluesky with a handle and an app password, and set the title and game of your Twitch stream. Nothing is sent before you press Share. Passwords and tokens are not saved: the Bluesky app password is used once, and the Twitch sign-in lasts until LiveSplit is closed (only the Bluesky handle is remembered). Twitch is signed in to in the browser, which ends at a page that does not exist, where you copy the address into LiveSplit, as on Windows. The Twitch game is only set when Twitch has a category with exactly the name of the game. Share -> Speedrun.com submits the personal best as an unverified run: the game and category are found by their names, and the platform, region, emulator, variables, missing times, date, video and comment are asked in a window of their own, as the port does not read the speedrun.com details of splits. It needs an API key from speedrun.com/settings/api, which is used once and not saved. Runs that need a video are sent without one if left empty, and speedrun.com then decides. Runs of teams are not supported. Submitting has only been tried against a copy of the API in tests, not for real.

The racetime.gg and SRL race menus list current races and open them in your browser. Joining a race from LiveSplit, with the timer following it, is not ported.

Right click -> Language offers Follow System, English and 简体中文, as on Windows, and applies at once. The Windows catalog is used where it has the text; the Chinese for the screens only this port has was written without review by a native speaker. Race titles and some error messages stay in English.

The window has no title bar, as on Windows: press and drag anywhere to move it, and drag within 6 pixels of an edge or corner to resize it. Close it from Right click -> Exit.

Right click -> Open Layout shows a layout (.lsl) saved by LiveSplit on Windows, drawn by livesplit-core. It can look somewhat different, components that are not listed below are left out. A World Record row is shown in its place in the layout, with the record of the game and category from speedrun.com, found by name and renewed every five minutes. It does not use the speedrun.com details, subcategories, region or platform filters of the Windows component, and does not show your own time when it beats the record. When the layout is edited the row becomes an ordinary Text component with the text it had then. The layout is opened again at the next start. Save Layout writes the file as it was, with the current window size, and keeps the previous version as .bak. Edit Layout changes the components and settings, with the layout following along. It saves the result as a .ls1l file next to the .lsl, which is left as it was; Windows LiveSplit cannot open a .ls1l, and components that are not shown are left out of it.

Right click -> Control -> Load Auto Splitter runs a `.wasm` auto splitter, which starts, splits, undoes and resets the timer and can pause game time. It is loaded again at the next start and stays loaded when other splits are opened. Its own settings page is not ported, nor the older Windows-only `.asl` scripts; whether a splitter can read a game's memory depends on the operating system and the game.

A layout with the USB2SNES component (github.com/usb2snes/LiveSplit.USB2SNESSplitter) splits from the memory of a SNES, through [QUsb2Snes](https://www.usb2snes.com) on port 23074 or 8080. It uses the first device QUsb2Snes lists, and the definition files and the choice of a definition for each segment saved in the layout, with `more` and `next` as on Windows. The files are looked for where the layout names them, then next to the layout, next to the splits, and in `usb2snes` in the settings folder (the paths of the layout are usually Windows ones). Segments without a definition are left to be split by hand, where Windows refuses to run at all. Emulators with NWA support, the settings page and the status border of the component are not ported; what is wrong is shown in the line under the timer. Editing the layout keeps the component's settings in the `.ls1l`.

A Video component plays its video in the place it has in the layout, started by the timer and moved by its offset, without sound, and stopped while the timer is paused or reset. The decoding is done by [ffmpeg](https://ffmpeg.org), which has to be installed (it is looked for in the PATH, in `/opt/homebrew/bin`, `/usr/local/bin` and `/usr/bin`, or set `LIVESPLIT_FFMPEG`). Videos are looked for where the layout names them (usually a Windows path), then next to the layout, in `videos` next to it, next to the splits and in `videos` in the settings folder. The video is scaled to fit the place, with black around it. Editing the layout turns its place into a plain Blank Space.

Saving over a splits file keeps its previous contents in a `.bak` file next to it.

## Auto Splitters

The documentation for how to develop, test, and submit an Auto Splitter can be found here:

[Auto Splitters Documentation](https://github.com/LiveSplit/LiveSplit.AutoSplitters/blob/master/README.md)

## The LiveSplit Server

The internal LiveSplit Server allows for other programs and other computers to control LiveSplit. The server can accept connections over either a named pipe located at `\\<hostname>\pipe\LiveSplit` (`.` is the hostname if the client and server are on the same computer), raw TCP/IP, or a WebSocket (WS) server, located at `ws://<hostname>:port/livesplit`.

### Control

The named pipe is always open while LiveSplit is running but the TCP and WS servers **MUST** be started before programs can talk to them (Right click on LiveSplit -> Control -> Start TCP/WS Server). You **MUST** manually start the one you wish to use each time you launch LiveSplit. The TCP and WS servers cannot both run at the same time because the WS server runs on top of TCP/IP.

### Settings

#### Server Port

**Server Port** is the door (one of thousands) on your computer that this program sends data through. Default is 16834. This should be fine for most people, but depending on network configurations, some ports may be blocked. See also https://en.wikipedia.org/wiki/Port_%28computer_networking%29.

#### Startup Behavior

**Startup Behavior** defines whether and which type of Server should be started automatically at the launch of LiveSplit.

### Known Uses

- **Android LiveSplit Remote**: https://github.com/Ekelbatzen/LiveSplit.Remote.Android
- **SplitNotes**: https://github.com/joelnir/SplitNotes
- **Autosplitter Remote Client**: https://github.com/RavenX8/LiveSplit.Server.Client

Made something cool? Consider getting it added to this list.

### Commands

Commands are case sensitive and end with a new line. You can provide parameters by using a space after the command and sending the parameters afterwards (`<command><space><parameters><newline>`).

Some commands will respond with data and some will not. Every response ends with a newline character. Note that since the WS server has a concept of messages, commands and reponses sent over it do not end in newline characters.

All times and deltas returned by the server are formatted according to [C#'s Constant Format Specifier](https://learn.microsoft.com/en-us/dotnet/standard/base-types/standard-timespan-format-strings#the-constant-c-format-specifier). The server will accept times in the following format: `[-][[[d.]hh:]mm:]ss[.fffffff]`. The hours field can be greater than 23, even if days are present. Individual fields do not need to be padded with zeroes.

Any command that returns a time or a string can return a single hyphen `-` to indicate a "null" or invalid value.

Commands that take a COMPARISON or a NAME take plain strings that may include spaces. Because it is used as a delimiter to mark the end of a command, newline characters may not appear anywhere within a command.

Commands that take an INDEX take integers to choose elements from an array starting at 0 for the 1st element and n-1 for the last element where n equals the size of the array. Negative integers are also supported to choose an element at the end of an array. (-1 for the last element, -2 for 2nd last, and so forth)

Commands that generate no response:

- startorsplit
- split
- unsplit
- skipsplit
- pause
- resume
- undoallpauses
- reset
- starttimer
- setgametime TIME
- setloadingtimes TIME
- addloadingtimes TIME
- pausegametime
- unpausegametime
- alwayspausegametime
- setcomparison COMPARISON
- switchto realtime
- switchto gametime
- enableglobalhotkeys
- disableglobalhotkeys
- switchhotkeyprofile NAME
- setsplitname INDEX NAME
- setcurrentsplitname NAME
- setcustomvariable JSON([NAME, VALUE])

Commands that return a time:

- getdelta
- getdelta COMPARISON
- getlastsplittime
- getcomparisonsplittime
- getcomparisonsplittime COMPARISON
- getcurrentrealtime
- getcurrentgametime
- getcurrenttime
- getfinaltime
- getfinaltime COMPARISON
- getpredictedtime COMPARISON
- getbestpossibletime
- getpausedrealtime
- getpausedgametime
- getoffset

Commands that return an int:

- getsplitindex  
(returns -1 if the timer is not running)
- getsplitcount
- getattemptcount
- getcompletedcount

Commands that return True/False as a value or whether or not the request succeeds:

- globalhotkeysenabled
- autosplitteractivated
- savelayout
- savesplits
- savelayoutas FILEPATH
- savesplitsas FILEPATH
- switchlayout FILEPATH
- switchsplits FILEPATH
- savesplitsscreenshot FILEPATH

Commands that return a string:

- getsplitname INDEX
- getcurrentsplitname  
- getprevioussplitname
- getupcomingsplitname
- getcurrenttimerphase
- getgamename
- getcategoryname
- getcategoryvariables  
(returns region, platform, emulator usage, and other category variables as a JSON encoded string)
- getcomparisonname
- gettimingmethod
- getcustomvariablevalue NAME
- getsplitsscreenshot  
(returns a Base64 encoded string (Web URI format) of the screenshot in .png format)
- getlayoutpath
- getsplitspath
- getautosplitterpath
- gethotkeyprofile
- getlivesplitversion
- getlivesplitpath
- getservertype
- ping  
(always returns `pong`)

Commands are defined at `ProcessMessage` in "CommandServer.cs".

### Example Clients

#### Python

```python
import socket

s = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
s.connect(("localhost", 16834))
s.send(b"starttimer\n")
```

#### Java 7+

```java
import java.io.IOException;
import java.io.PrintWriter;
import java.net.Socket;

public class MainTest {
    public static void main(String[] args) throws IOException {
        Socket socket = new Socket("localhost", 16834);
        PrintWriter writer = new PrintWriter(socket.getOutputStream());
        writer.println("starttimer");
        writer.flush();
        socket.close();
    }
}
```

#### Lua
Software that implements [Lua](https://www.lua.org/) is usable for as a client. However, the lua io library must be available for the script to use, full documentation available [here](https://www.lua.org/manual/5.3/manual.html#6.8).

```lua
require "io"
self.LSEndpoint = "\\\\.\\pipe\\LiveSplit" --Localhost LiveSplit pipe.
self.LSPipe = io.open(self.LSEndpoint, "w") --Open/start the pipe. Flush is required after every command.
self.LSPipe:write "starttimer\n"
self.LSPipe:flush()
self.LSPipe:close() --This can be left open as needed.
```

#### Node.js

Node.js client implementation available here: https://github.com/satanch/node-livesplit-client

## Releasing

1. Update versions of any components that changed (create a Git tag and update the factory file for each component) to match the new LiveSplit version.
2. Create a Git tag for the new version.
3. Download `LiveSplit_Build` and `UpdateManagerExe` from the GitHub Actions build for the new Git tag.
4. Create a GitHub release for the new version, and upload the LiveSplit build ZIP file with the correct filename (e.g. `LiveSplit_1.8.21.zip`).
5. Modify files in [the update folder of LiveSplit.github.io](https://github.com/LiveSplit/LiveSplit.github.io/tree/master/update) and commit the changes:
    - Copy changed files from the downloaded LiveSplit build ZIP file to the [update folder](https://github.com/LiveSplit/LiveSplit.github.io/tree/master/update).
    - Copy changed files from the download Update Manager ZIP file to replace [`UpdateManagerV2.exe`](https://github.com/LiveSplit/LiveSplit.github.io/blob/master/update/UpdateManagerV2.exe) and [`UpdateManagerV2.exe.config`](https://github.com/LiveSplit/LiveSplit.github.io/blob/master/update/UpdateManagerV2.exe.config).
    - Add new versions to the update XMLs for (`update.xml`, `update.updater.xml`, and the update XMLs for any components that changed).
    - Modify the [DLL](https://github.com/therungg/LiveSplit.TheRun/blob/main/Components/LiveSplit.TheRun.dll) and [update XML](https://github.com/therungg/LiveSplit.TheRun/blob/main/update.LiveSplit.TheRun.xml) for LiveSplit.TheRun in its repo.
    - Update the version on the [downloads page](https://github.com/LiveSplit/LiveSplit.github.io/blob/master/downloads.md).

## License

The MIT License (MIT)

Copyright (c) 2013 Christopher Serr and Sergey Papushin

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
