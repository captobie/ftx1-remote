# Linux and Raspberry Pi port

Working notes for the `linux-port` branch, written 2026-12-28 so a new
session can pick up the work. Update this file as phases finish.

## Decisions (user)

1. **Share the core** with the Windows C# app; don't copy it.
2. Build both a **headless hub** and a **desktop app**, the headless hub first.
3. Target a **64-bit Pi 4 or higher**. Test on `raspberrypi` (Pi 4B, 4 GB,
   Debian 13 arm64), not on `ftx1pi` (a 32-bit Pi 2B, unsuitable as a hub).

## Roadmap

| Phase | What | Status |
|---|---|---|
| 0 | Prove the Windows app's non-UI code runs on Linux x64 and arm64 | done, `7e0c474` |
| 1 | Shared `FTX1Remote.Core` project + a UI-free `RigSession`; audio, serial, passwords and UI timers behind interfaces; move to .NET 10 | started 2026-12-28 |
| 2 | Headless Pi hub `ftx1-hub`: systemd service serving the iPad/iPhone hub protocol, basic `.deb` | |
| 3 | Linux desktop v1 (Avalonia 12) | |
| 4 | Rig-control parity | |
| 5 | Audio modes (CW, RTTY/PSK, FT8/FT4, FreeDV, APRS) | |
| 6 | SDR | |
| 7 | Release: `.deb` for x64 and arm64, bundled rigctld 4.7 or later, updates, docs | |

### Phase 1 progress

Approved by the user 2026-12-28. `Apps/FTX1Remote.Core/` (net8.0 until the
.NET 10 move) is referenced by the Windows app and its test project. Moved
files keep the `FTX1RemoteWindows.*` namespaces, so nothing else changes; the
test project drops its `<Compile Include>` link for each one.

- **Moved**: all of `Models/`, and `Localization/` (`Loc.cs` and the `.resx`
  files; `Str.cs`, the XAML markup extension, stays in the Windows app).
  `LocalizationTests` scans the Windows app and Core for keys, and checks that
  every language's satellite assembly loads.
- `AppLog` is in Core with a destination each program sets at startup
  (`AppLog.SetDestination`): the Windows app a `FileLog` on its usual
  `app.log`, the tests memory (`TestAppLog`), the hub standard output, which
  systemd puts in the journal.
- **Services moved**: APRS (decode, encode, transmit, messaging, store),
  RTTY/PSK (all but `DigiReceiver`, which uses `DispatcherQueue` and
  `AppSettings`) and `TransmitGate`. Core shares its internals with the app
  and the tests, so `internal` types move unchanged.
- **Also moved**: `RigctldClient`, `MemoryListStore`, and the hub's network code
  (`Services/Hub/`: server, wire types, command policy, keyer, audio, lists;
  plus `RemoteTxAudioClient`). Core therefore references ASP.NET Core.
- **Still in the Windows app** from the hub: only `HubNetworkProbe`, which is
  Windows-only (firewall). The dispatcher moved in `RigSession`'s step 5.
- **Also moved**: KiwiSDR, RTL-SDR and DX cluster; Wavelog, WPSD and profiles;
  FT8 and FreeDV, with the native-library loader (`NativeDlls`; each program
  still copies the libraries next to itself); and the CW Key logic, in its own
  commit (`6a75fa1`) as it is the one to look at first if keying timing is off.
- **Also still in the Windows app**: whatever uses `AppSettings`, a
  `DispatcherQueue`, audio devices, Credential Manager, the serial port or
  MIDI; the CW decoders (`CwClassicDecoder`, `CwNeuralDecoder`) wait for the
  ONNX check below.
- **Next**: `RigSession`, step by step (below).
- **Watch for**: `UpdateChecker` and `KiwiSdrDirectory` read the app's version
  with `GetExecutingAssembly()`, which would be Core's version if they moved.
  Files such as `memory-channels.json` go to a folder named
  `FTX1RemoteWindows` under local application data; the hub needs its own.
- Still to do: check the neural CW decoder (ONNX Runtime) on the Pi, including
  its CPU use.

## `RigSession` design (approved by the user 2026-12-28)

**What it is.** A class in Core that owns the connection, the `RigState`, the
poll loop and every rig command, with no UI. The Windows window, menu grid and
filter panel become views: they call its methods and redraw when it says the
state changed. The Pi hub runs the same class with no window.

**Today** that logic is spread over `MainWindow*.cs`, `MenuGrid` and
`FilterPanel`, mixed with drawing: one poll step reads a value, stores it and
sets a text box. Some rig state isn't in `RigState` at all but in window fields
(split, TX side, single receive, the audio swap, the last VFO).

**Threading.** All of today's logic assumes one thread. `RigSession` keeps that:
it runs on the `SynchronizationContext` it was created on, and never locks.
- Windows app: the UI thread, exactly as now.
- Hub: a small single-thread context in Core that runs everything in order.

The alternative, a thread of its own in every program, would make the Windows
app copy state between threads for no gain, and risk new timing bugs there.

**Parts**
- `RigSession`: connect, link recovery, poll tiers, VFO, mode, band, memory,
  split, swap, scan, transmit. Raises `Changed` after a poll or a command and
  `Message` for the status line.
- `RigMenuControls`, `RigFilterControls`: the reads and setters now in
  `MenuGrid` and `FilterPanel`.
- `RigSessionOptions`: what it needs from settings (poll intervals, Enable
  Transmit, license privileges, WPSD), supplied by each program. Core never
  sees `AppSettings`.
- `HubHost`: what `MainWindow.Hub.cs` does (state and list pushes, transmit
  audio, watchdogs). `RigCommandDispatcher` then moves and talks to the session.

**Steps**, each its own commits, with all tests, a Windows build and a run on the
radio before the next:
1. Tests first: a fake rigctld that records what the app sends, to pin down
   today's order of reads and commands.
   **Done 2026-12-28**: `Tests/RigRecordings/` (its README says how), 17
   scenarios covering every hub command, with the state the app pushes after
   each step. Recorded from the real app on Windows against `FakeRig`. The
   window's own buttons (PTT, TUNE, quick split, Disconnect), Local mode and
   the audio-keyed senders aren't in them: steps 3 and 4 need their own check.
   Two things to keep as they are for now, then decide on: a slow poll reads
   about ten settings twice, and a SUB clarifier command shows as set in the
   pushed state though the rig refuses it.
2. Menu and filter controls.
   **Done 2026-12-28, not yet run on the radio**: `RigMenuControls` and
   `RigFilterControls` (Core) hold the commands and reads; `MenuGrid` and
   `FilterPanel` only draw, following their `Changed` event. The code moved
   word for word, and the app still matches the recordings. The Integrated View
   has its own pair on the same state, as before.
3. Connect and poll, receive-side commands (VFO, mode, band, memory, scan).
   **Done 2026-12-28, run on the radio by the user the same day** (receive only,
   over the Pi: tuning, app swap, V/M on both sides, a SUB scan, reconnecting;
   log clean; changes made at the radio not yet tried): `RigSession` (Core, four
   files: connection and state, `.Poll`, `.Commands`, `.MemoryScan`), with the
   audio swap tracker. The code moved as it was; where it set a control it now
   raises `Changed(RigChange)`, which `MainWindow.OnRigChanged` turns into the
   same redraw. The app still matches the recordings.
   - `RigSessionTests` run it with no window, on `SingleThreadContext` (Core:
     the hub's own thread) against the fake radio, disconnecting included.
   - A changed poll interval counts from the next tick, as WinUI's timer did
     (`RigPollTimer`): the recordings showed the first version polling sooner.
   - Still in the window: starting or adopting `rigctld.exe` and opening the
     first connection (`ConnectButton_Click`), which then calls `Attach`; the
     WPSD lookup.
   - Found on the way and fixed on its own: when rigctld became unreachable
     halfway through a poll, each read left in it tried to reconnect (up to 2 s
     each) before the window said the link was lost: 24 s to over 2 minutes on
     Windows. A poll now gives up after one failed try
     (`RigctldClient.RunReadsAsync`); commands still try for themselves.
4. **Transmit**: PTT, the gate and lock, unkeying on a disconnect or outside the
   license privileges, TUNE, split and TX side. On its own, and checked into a
   dummy load before anything builds on it.
   **Done 2026-12-28, run into a dummy load by the user the same day** (over the
   Pi, all OK: PTT, the lock, TUNE stopped by hand and after 20 s, split and
   quick split, TX on SUB, the iPad's PTT and CW; log clean; not in
   the log, so still to try: RTTY/PSK, FreeDV and APRS sending, closing the link
   or the window during TUNE, the lock switched from the iPad while keyed):
   `RigSession.Transmit.cs` and
   `.Tune.cs`, moved as they were. The app still matches the recordings, and
   `RigSessionTransmitTests` pin what those don't reach: the PTT button, TUNE,
   quick split, and each way a transmission is refused or ended (lock, leaving
   the privileges, disconnecting while keyed).
   - The lock is `RigSessionOptions.TransmitEnabled`, **off unless the program
     says otherwise**: a hub that forgets to set it can't key.
   - The CW, RTTY/PSK, FreeDV and APRS senders and a hub client's PTT aren't the
     session's. They key through it, tell it they're transmitting
     (`SenderTransmits`) and stop on its `StopSenders` event.
5. `HubHost` and the dispatcher.
   **Done 2026-12-28, not yet run on the radio**: `HubHost` (Core,
   `Services/Hub/`) is what `MainWindow.Hub.cs` did: pushes, receive audio, a
   client's PTT and audio, the watchdog, the keyer and every way of stopping
   them. `IHubRigHost` is gone: `RigCommandDispatcher` calls the session.
   - The program supplies `HubHostOptions`: how the lock is saved, where transmit
     audio goes, the APRS tags. `HubHost` itself tells the session when a client
     is transmitting, so a program can't forget to.
   - **With no window it sends the radio the same as the Windows app**: the
     recorder can run the hub alone (`FTX1_RECORD_APP=headless`, any system)
     and compares it with the 17 recordings.
   - `HubHostTests` drive it over a WebSocket: unkeying when a client drops, goes
     silent, the lock goes on, the hub stops or the program closes.

Phase 2 can start: the headless hub is a small program around `RigSession` and
`HubHost`. What it has to add: its settings, opening and reopening the rigctld
connection (the Windows app does the first one from its Connect button), the
Pi's audio stream, and a clean stop when systemd asks.

## What we know about the code

- `Models`, `Services` and `Settings` are about 43,400 lines; about 30,700
  are in files with no Windows API use (found by text search, not by
  compiling). About 27,800 lines are UI.
- The Windows dependencies in the rest: `DispatcherQueue`, NAudio.Wasapi,
  advapi32 (Credential Manager), kernel32/winmm, WebView2.
- The poll loop, the rig commands and the hub are in Core (`RigSession`,
  `HubHost`), with no UI.
- **The hub needs its own single command thread.** Classes such as
  `AprsTransmitter` assume one thread (the UI thread in the Windows app).
- ONNX Runtime 1.30.0 has linux-x64 and linux-arm64 builds, no 32-bit ARM.
- The Pi's audio stream (:8532) serves one client. A hub on the radio's own
  Pi could read the shared ALSA dsnoop device instead.
- Distributions' own Hamlib is too old for the FTX-1 (needs 4.7).
- HRD Logbook and Log4OM are Windows-only, so Wavelog comes first.

## Building and testing on Linux

Needs `gcc g++ make curl patch autoconf automake libtool` and the .NET 10
SDK (Microsoft's `dotnet-install.sh --channel 10.0` puts it in `~/.dotnet`).

```
export DOTNET_ROOT=~/.dotnet PATH=~/.dotnet:$PATH
Scripts/build-native-linux.sh          # ft8lib.so and ftx1rade.so
cd Apps/Windows/FTX1RemoteWindows.Tests
dotnet test
```

`build-native-linux.sh` writes to the gitignored `Vendor/linux/<arch>/`, so
run it once on each machine. It takes `ft8` or `rade` to build only one, and
downloads its sources to `releases/rade-sources/` the first time.

Run the suite as **one process per machine**. Splitting it into parallel
halves starved the FT4 timing test (`CoordinatorDecodesAFeedAt44100`), which
then timed out. Two different machines at once is fine.

### On the Pi

Everything is in `~/ftx1-linux-test` on `raspberrypi`; nothing was installed
system-wide. `repo/` is an rsynced partial copy, not a git clone:
`global.json`, `Apps/Windows`, `Apps/FTX1Remote.Core`, `Sources/CFT8Lib`,
`Sources/FTX1CW`, `Scripts`, `Tests` (`rsync -aR --delete`, so moved files go
away there too). Leave out `bin/`, `obj/` and `releases/` when syncing; the tests compare against
the Swift sources in `Sources/FTX1CW`, so that folder is needed.

```
B=~/ftx1-linux-test
cd $B/repo/Apps/Windows/FTX1RemoteWindows.Tests
export DOTNET_ROOT=$B/dotnet DOTNET_CLI_HOME=$B/home NUGET_PACKAGES=$B/nuget
export DOTNET_CLI_TELEMETRY_OPTOUT=1
nice -n 5 $B/dotnet/dotnet build
nice -n 5 $B/dotnet/dotnet test --no-build
```

That Pi also runs `rtl-tcp` and the Docker containers `dxcluster` and
`filebrowser`. Leave them alone.

## Results so far

- x64 laptop: 765 of 795 tests passed unmodified; 795 of 795 after `7e0c474`
  (1m03s). The failures were missing native libraries (21) and a Windows
  timer (9).
- Pi 4B: 795 of 795, twice in a row (1m51s, 1m38s), no throttling. The native
  build takes about 4 minutes. Decoding a 50 s FreeDV clip took 8.4 s.
- After the first move into Core (2026-12-28): 795 of 795 on WSL x64, on the
  Pi and on Windows; the Windows app builds, and a Release publish includes
  `FTX1Remote.Core.dll`.
- After moving all the models and the strings (2026-12-28): 799 of 799 on WSL,
  Windows and the Pi; the Windows app builds, and all four translations load
  from a Release publish.
- The user ran that Windows build (Debug, 2026-12-28), in English and with the
  German strings: working as expected.
- After the log, APRS and RTTY/PSK (2026-12-28): 802 of 802 on WSL, Windows and
  the Pi; the Windows app builds and publishes. The user ran it against the radio
  (Remote mode): `app.log` written as before, live APRS decoded on SUB, the
  RTTY/PSK window opens (no RTTY/PSK signal decoded or sent).
- After the rigctld client and the hub's network code (2026-12-28): 802 of 802
  on WSL, Windows and the Pi; the Windows app builds and publishes. The user ran
  it against the radio (Remote mode): frequency, mode and filter, a memory list
  refresh (278 channels), and an iPad/iPhone on the hub (band and mode changes,
  audio). Nothing was keyed.
- After the remaining portable services (2026-12-28): 802 of 802 on WSL, Windows
  and the Pi; the Windows app builds and publishes. The user ran it on
  the radio (Remote mode): KiwiSDR with rig follow both ways, FT8 decoding live on
  14.074, and the FreeDV window opening (no FreeDV signal). RTL-SDR, DX cluster,
  WPSD, Wavelog logging and profiles not tried.
- After the rig recordings (2026-12-28): 806 of 806 on WSL, Windows and the Pi,
  and the recordings repeat exactly. One Windows run failed
  `CwKeyingDriverTests.KeysWithTheKeyedTimingAfterThePlayoutDelay` (8 ms
  tolerance) with other work on the PC: **unexplained**, not seen since; if it
  comes back, keep its message. The same run's `FileLogTests` failure was a
  real, small bug, fixed after step 2: a log line was lost when the full
  `app.log` couldn't be moved aside.
- **Not tested**: transmitting (PTT, hub transmit audio, the CW keyer, APRS,
  RTTY/PSK) since the code moved to Core; CW Key on Windows since `7e0c474`; the neural CW decoder on
  Linux; audio devices, serial ports, real CW keying timing, or
  the radio.

`7e0c474` changed code the Windows app uses (`NativeDlls.cs`,
`CwKeyThread.cs`, `FreeDvReceiver.cs`). On Windows the behaviour should be the
same: it builds and the tests pass there (2026-12-28). Still to do: a CW Key
check into a dummy load.

## Development machine

Work is moving from a small Linux laptop to Ubuntu 24.04 in WSL 2 on the
Windows PC, which can also build the Windows app.

- Clone into the WSL home folder, not `/mnt/c` or OneDrive.
- The Windows SDK works from WSL: `"/mnt/c/Program Files/dotnet/dotnet.exe"`,
  run from a folder on `/mnt/c`. `global.json` (repo root) pins .NET 10, since
  that PC also has .NET 11; `dotnet` finds it from the folder it's run in.
- The Windows clone for this branch is
  `C:\Users\carlo\source\repos\ftx1-remote-linux`, apart from the OneDrive
  clone on `main`. To bring local commits over without GitHub, from WSL:
  `git push /mnt/c/Users/carlo/source/repos/ftx1-remote-linux/.git
  linux-port:refs/heads/from-wsl`, then there, with Windows' git,
  `git merge --ff-only from-wsl`. Don't use WSL's git inside it (line endings).
- WSL can't stand in for real Linux on USB serial (needs `usbipd-win`), audio
  devices or keying timing, nor for arm64. Test those on the Pi or the laptop.
