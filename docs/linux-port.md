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
- **Still in the Windows app**: `RigCommandDispatcher` and its `IHubRigHost`,
  which hand out the `MenuGrid` and `FilterPanel` controls: they move once
  `RigSession` replaces those. `HubNetworkProbe` is Windows-only (firewall).
- **Also moved**: KiwiSDR, RTL-SDR and DX cluster; Wavelog, WPSD and profiles;
  FT8 and FreeDV, with the native-library loader (`NativeDlls`; each program
  still copies the libraries next to itself); and the CW Key logic, in its own
  commit (`6a75fa1`) as it is the one to look at first if keying timing is off.
- **Also still in the Windows app**: whatever uses `AppSettings`, a
  `DispatcherQueue`, audio devices, Credential Manager, the serial port or
  MIDI; the CW decoders (`CwClassicDecoder`, `CwNeuralDecoder`) wait for the
  ONNX check below.
- **Next**: design `RigSession` (the user approves it before it's written):
  the poll loop and rig commands out of `MainWindow`, `MenuGrid` and
  `FilterPanel`, on one thread of its own.
- **Watch for**: `UpdateChecker` and `KiwiSdrDirectory` read the app's version
  with `GetExecutingAssembly()`, which would be Core's version if they moved.
  Files such as `memory-channels.json` go to a folder named
  `FTX1RemoteWindows` under local application data; the hub needs its own.
- Still to do: check the neural CW decoder (ONNX Runtime) on the Pi, including
  its CPU use.

## What we know about the code

- `Models`, `Services` and `Settings` are about 43,400 lines; about 30,700
  are in files with no Windows API use (found by text search, not by
  compiling). About 27,800 lines are UI.
- The Windows dependencies in the rest: `DispatcherQueue`, NAudio.Wasapi,
  advapi32 (Credential Manager), kernel32/winmm, WebView2.
- **Main obstacle**: the poll loop (`PollOnceAsync`/`PollFieldsAsync`) and the
  rig commands live in `MainWindow.xaml.cs`, `MenuGrid.cs` and
  `FilterPanel.cs`, and `MainWindow` implements the hub's `IHubRigHost`.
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
