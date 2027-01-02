# Linux and Raspberry Pi port

Working notes for the `linux-port` branch, written 2026-12-28 so a new
session can pick up the work. Update this file as phases finish.

## Decisions (user)

1. **Share the core** with the Windows C# app; don't copy it.
2. Build both a **headless hub** and a **desktop app**, the headless hub first.
3. Target a **64-bit Pi 4 or higher**. Test on `raspberrypi` (Pi 4B, 4 GB,
   Debian 13 arm64), not on `ftx1pi` (a 32-bit Pi 2B, unsuitable as a hub).
4. **PTT sends the computer's microphone in the Windows app too** (2026-12-29), not
   only in the Linux one: one class in Core for both (phase 3, step 5).
5. **The HaliKey works from anywhere in the system** (2026-12-29): plugged into
   `raspberrypi`, the Mac, the Windows PC or a Linux computer, through the hub as well.
   Not directly on the iPad for now. See "HaliKey from anywhere".

## Roadmap

| Phase | What | Status |
|---|---|---|
| 0 | Prove the Windows app's non-UI code runs on Linux x64 and arm64 | done, `7e0c474` |
| 1 | Shared `FTX1Remote.Core` project + a UI-free `RigSession`; audio, serial, passwords and UI timers behind interfaces; move to .NET 10 | done 2026-12-29 |
| 2 | Headless Pi hub `ftx1-hub`: systemd service serving the iPad/iPhone hub protocol, basic `.deb` | done and tested on `raspberrypi` 2026-12-29 |
| 3 | Linux desktop v1 (Avalonia 12) | design approved 2026-12-29; all six steps built 2026-12-30; PTT, TUNE and CW Key tried on the radio by the user 2027-01-01 (tests 14–21) |
| 4 | Rig-control parity | design approved 2026-12-30; all seven steps built the same day, not yet tried on the radio |
| 5 | Audio modes (CW, RTTY/PSK, FT8/FT4, FreeDV, APRS) | design approved 2026-12-30; all 6 steps built by 2026-12-31, not yet tried on the radio |
| 5b | Hub mode for the Linux and Windows apps | steps 1 to 3 built by 2027-01-01 and tried on the radio by the user (tests 13g–21); step 4, the Windows app, built 2027-01-01, only a stand-in radio keyed so far |
| 6 | SDR | design approved 2027-01-01; all five steps built the same day, not yet tried with a real SDR by the user |
| 7 | Release: `.deb` for x64 and arm64, bundled rigctld 4.7 or later, updates, docs | design approved 2027-01-02; step 1 built the same day |

### Phase 1 progress

Approved by the user 2026-12-28. `Apps/FTX1Remote.Core/` is referenced by the Windows app and its test project. Moved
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
  RTTY/PSK (`DigiReceiver` followed in phase 5) and `TransmitGate`. Core shares its internals with the app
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
- The neural CW decoder (ONNX Runtime) works on the Pi: about 20% of a core (2026-12-30).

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
   **Done 2026-12-28, run into a dummy load by the user the same day** (over the
   Pi, from the iPad: PTT with audio, the lock, CW sent and stopped, the hub off and
   on in Settings, disconnecting; log clean. The iPad dropped off during a CW
   message: noticed about 20 s later, the keyer stop confirmed at once. Not in the
   log: the lock or a lost connection while PTT is held): `HubHost` (Core,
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

## Phase 2 design: `ftx1-hub` (approved by the user 2026-12-28)

**What it is.** A service on `raspberrypi` that does what the Windows app's hub
does, with no PC or Mac running. As designed, the radio, its rigctld and its audio
scripts stayed on `ftx1pi`. **Changed 2026-12-29 (user decision)**: the radio stays
on `raspberrypi`, so rigctld and the audio scripts run there with the hub. The
design was:

```
iPad / iPhone --8765--> ftx1-hub (raspberrypi) --4532, 8532, 8533--> ftx1pi --USB--> FTX-1
```

The iPad and iPhone apps need no change: "Desktop hub", host `raspberrypi`.

**Included**: everything the Windows hub serves (state, all commands, receive
audio, PTT with audio, CW from the iPad, memory list, Deep Settings), the C4FM
callsign from WPSD, and APRS decoding for the iPad's lists (receive only, off by
default). **Not included**: a screen or web page, APRS transmit, FT8/FT4, RTTY/PSK,
FreeDV, SDR, CW Key, Wavelog, Local mode with a bundled rigctld (phase 7).

**Parts**
- `HubRunner` (Core): owns the `SingleThreadContext`, `RigSession`, `HubHost`,
  the audio source, and connecting. In Core so the tests can run it.
- `Apps/FTX1Remote.Hub/`: the program. Reads the settings file, sends the log to
  standard output (the journal), handles systemd's stop. It targets .NET 10, as
  everything else does since 2026-12-29 (.NET 8's support ended in November 2026).
- Moved to Core from the Windows app: `RemoteAudioStreamClient` (with
  `IAudioSource`), `WpsdCallsignMonitor` (its intervals passed in), and the
  feeding of the APRS decoders.

**Connecting.** Keeps trying from start, every 5 s, forever; the log says when the
reason changes, not on every try. It checks that rigctld is for the FTX-1 (model
1051) and leaves any other alone. After the first connection `RigctldClient`
reopens a dropped link itself, as in the Windows app. iPads can connect meanwhile.

**It polls all the time**, as the Mac and Windows hubs do: a Main/Sub swap at the
radio is only noticed by polling, and the audio follows it. The swap state is
saved across restarts.

**Audio only while an iPad or iPhone is connected.** `ftx1pi` serves its audio to
one program at a time. A hub that never lets go would leave the Mac and
Windows apps without audio for good. If another program has it, the hub waits
for it, and control works meanwhile.

**Transmit safety**
- Same gate as everywhere: Enable Transmit, the amateur bands, and the license
  privileges from the settings file.
- **Enable Transmit is off after every start**; the iPad's or iPhone's lock
  button turns it on. Nobody sits next to this hub, so a restart shouldn't
  leave it ready to transmit.
- On a stop (systemd, reboot, update): unkey, stop the keyer and confirm it, then
  close. Tested by stopping it while keyed.
- If it is killed or loses power while keyed, `ftx1-txaudio` on `ftx1pi` unkeys
  within about 1.5 s once audio has started. That doesn't cover MOX or a CW
  message, so it also leaves a marker file while anything is keyed; a start that
  finds one unkeys first.
- No password, like the other hubs: anything on the home network or the tailnet
  can connect, web pages excepted. An always-on hub makes that matter more. The
  `Allow` setting can narrow it to Tailscale only.

**Settings**: `/etc/ftx1-hub/hub.json`, comments allowed, read at start. An
unknown name or bad value stops the start with a message naming it.

| Setting | Default |
|---|---|
| `Port` | 8765 |
| `RigHost` | none, required |
| `License` | none, required: `us.general` here, or another of the app's presets; `off` = amateur bands only. Core reads a misspelled one as off, so the hub checks it first |
| `Allow` | `private` (home network and Tailscale) or `tailscale` |
| `WpsdHost`, `AprsDecode`, `AprsFrequencyHz` | off, off, 144390000 |
| `PollIntervalMs`, `SlowPollEvery` | 500, 10 |

`RigHost` is 127.0.0.1 in the package's file, since rigctld and the audio come with
it. Tailscale's names are switched off on `raspberrypi` (`CorpDNS: false`), so other
machines, the hotspot too, need their address. Leave that switch alone.

Files it writes (memory list, APRS history, swap state, marker) go to
`/var/lib/ftx1-hub`.

**Service and package.** `ftx1-hub.service` runs without root rights as a user
systemd makes for it (`DynamicUser`, `StateDirectory`), with the usual systemd
restrictions, and restarts after a crash. `Scripts/build-hub-deb.sh` makes an
arm64 `.deb` with .NET inside; Debian's `python3-alsaaudio` is all it needs besides.
Port 8765 is free on `raspberrypi`; `rtl-tcp` and the Docker containers aren't
touched. The files are in `Apps/FTX1Remote.Hub/package/`; its `README.md` is the
operator's guide. Since the radio stays on `raspberrypi`, there are four services:
- `ftx1-hub`, ordered after the others so it stops first and can still unkey.
- `ftx1-hub-rigctld`: our own Hamlib 4.7.2 (`Scripts/build-rigctld-linux.sh`, run on
  the Pi). A udev rule names the CAT port `/dev/ftx1-cat`; rigctld starts when it
  appears and stops when it goes, because a rigctld that lost its port accepts
  connections but never answers.
- `ftx1-hub-audio` and `ftx1-hub-txaudio`: the scripts from `Pi/`, listening on
  loopback only (`FTX1_BIND`), with their own ALSA file, so `/etc/asound.conf` stays
  the operator's.

`hub.json` is made at the first install and never replaced. `License` has to be set
before the hub runs; until then the install says so and still succeeds.

**Steps**, each with all tests, and run on the radio where marked:
1. Move the audio client, WPSD monitor and APRS feeding into Core. Windows app
   run on the radio.
   **Done 2026-12-28, not yet run on the radio**: `RemoteAudioStreamClient` with
   `IAudioSource` and `SquelchGate`, and `WpsdCallsignMonitor`. Two pieces of
   `MainWindow` became classes the hub uses too: `AprsReceiver` (both decoders,
   each gated on its own VFO, and the callsign shown for 5 s) and `WpsdFollower`
   (asks the hotspot only while a side is in C4FM).
2. `HubRunner` and the program: settings, connecting, clean stop, marker. The
   recorder compares the real program with the 17 recordings. Tests for a radio
   that isn't there yet, drops, or is another model; stopping while keyed.
   **Done 2026-12-28, against the fake radio only**: `HubRunner`, `HubSettings` and
   `Apps/FTX1Remote.Hub` (`ftx1-hub --config FILE --data FOLDER`, `--check`).
   Beyond the design: MOX a client left on goes off with the last client; an
   unkey that found no radio is sent again until it gets through; a reconnect or
   audio failure is logged once, not on every try. A command that keys is
   checked against the gate again if a scan had to be stopped first (Windows
   too). Exit code 2 means the settings are wrong: systemd shouldn't restart it.
3. Run it by hand on `raspberrypi`, nothing installed: receive only first, then
   into the dummy load. Then a night of running, watching memory and CPU.
   **Started 2026-12-28.** The user moved the radio's USB cable to `raspberrypi`
   that day, so rigctld and the audio scripts run there too, not on `ftx1pi`.
   Everything is in `~/ftx1-hub-test` (`start.sh`, `stop.sh`, `logs/`), run as
   the user, nothing installed: Hamlib 4.7.2 built with a prefix inside the
   folder, `python3-alsaaudio` unpacked there, ALSA read from
   `ALSA_CONFIG_PATH`. rigctld and both audio ports listen on loopback only.
   `ftx1pi` still answers on its ports but has no radio. Checked with a test
   client from the PC: state, both audio channels, audio let go afterwards.
   The radio stays here for good (user decision, 2026-12-29), so step 5's package
   brings rigctld and the audio scripts.
   **Receive only and dummy load run by the user from the iPad the same evening,
   all reported OK.** The log agrees for PTT, the refusal at 7.150, CW, the
   lock mid-message and stopping the hub mid-message. It also showed:
   - Closing the lock mid-message took 2.6 s to stop the keyer: "KY00" went out
     only after PTT and MOX off. It goes first now: 0.03 s on the radio.
   - Dropouts in the first half second of voice. `ftx1-txaudio.py` held a piece
     of audio back when it came over 100 ms after the last one, which emptied
     its buffer. Fixed; the user's recorded arrival times, replayed as silence,
     drop out with the old script and not with the new one. Not yet heard on the
     air. `ftx1pi` still has the old script installed.
   - Tried again the same evening, into the dummy load: connection lost while
     keyed (unkeyed 1.5 s after the last audio), the hub stopped with PTT held
     (unkeyed at once), locked after the restart.
   - Overnight run, 2026-12-28 20:05 to 03:45: clean. No reconnect or failed read
     in the hub's log, no USB drop or throttling in the kernel's. ~3% of a core,
     memory level at ~112 MB from 21:50 on, 27–33 °C. The last iPad session ended
     at 20:13, so this covers polling the radio, not hours of audio to a client.
     A receive-only client in the morning got the state and both audio channels
     at full rate.
   - PTT with speech into the dummy load, 2026-12-29: 11.7 s with no dropout; then
     7.9 s with one, 1.2 s in, where nothing arrived from the iPad's side for 0.29 s
     (the buffer holds 0.16 s). That is a late network, not the fault fixed above.
4. Audio on demand, WPSD and APRS checked from the iPad.
   **Done 2026-12-29, tested by the user from the iPad, all working.** The log
   agrees: 73 APRS packets decoded on SUB, C4FM callsigns from the hotspot,
   audio let go when the iPad disconnected.
   - `WpsdHost` is the hotspot's address: `raspberrypi` has Tailscale names off.
   - APRS decodes only while a client is connected, since audio is on demand.
   - The iPad disconnects when it sleeps, so the long audio run is a
     receive-only test client on the Pi itself instead (`src/listen.py`, 4 hours,
     2026-12-29 04:57 to 08:57): clean. Both channels at 7984–7999 samples/s in
     each of the 240 minutes, longest gap 77 ms, no reconnect. ~14% of a core with
     APRS decoding, memory level at ~113 MB, 29–31 °C, no throttling. Open files
     went up by 6 after one failed request to the hotspot at 05:13, then stayed flat.
5. Service and `.deb`: install, reboot, stop while keyed, update, remove.
   **Installed on `raspberrypi` 2026-12-29 by the user (0.1.0).** All four services
   came up at once under their sandbox, with no restarts; radio, both audio channels
   at full rate, APRS decoding, the hotspot, and silence through the transmit audio
   path all checked. **Tested by the user from the iPad the same evening, all
   passed**, and checked in the log: PTT into a dummy load (146.550 FM); `systemctl
   stop` while keyed (unkey sent ~20 ms after SIGTERM, locked after the start); the
   radio's USB out for 10 s (control back ~3 s after the replug, audio ~5 s, nothing
   restarted by hand); a reboot; remove (settings kept), reinstall 0.1.0, update to
   0.1.1. **Found**: a PTT the hub refuses (144.100 FM, outside US General) does
   nothing on the iPad and says nothing; the reason is only in the hub's log. To do:
   send the reason to the client. Before that, install, update, an update after the operator turned it off, remove, install again and purge were
   tried with the PC version in a throwaway system folder.

**Decided by the user**: Enable Transmit off after every start; `Allow` is the home
network and Tailscale unless set otherwise; APRS decoding is included.

## Phase 3 design: Linux desktop v1 (approved by the user 2026-12-29)

**What it is.** `Apps/FTX1Remote.Desktop/`, program `ftx1-remote`: a window for
everyday operating on a Linux PC, laptop or Pi 4 (x64 and arm64), in C# with
Avalonia 12 (MIT) on Core. `RigSession` runs on the window's thread, as in the
Windows app; the window draws from its `Changed` event and calls its methods. No rig
logic goes in the window: if something is missing, it goes in Core.

**How it reaches the radio: directly, like the Windows app** (rigctld on 4532,
receive audio on 8532, transmit audio on 8533), not through `ftx1-hub`.
- Through the hub it would get 8 kHz audio and only what the iPad protocol carries,
  and Core has no client for it. Direct, all of Core works unchanged, and phases 4 to
  6 need both full-rate audio and the whole CAT link.
- It can run beside the hub: rigctld takes several clients, and each program sees the
  other's changes by polling. Enable Transmit is each program's own.

**Needed on `raspberrypi`**, whose ports now answer only the Pi itself. It has no
monitor (its desktop is a virtual screen), so the app will mostly run elsewhere:
- An opt-in setting in the `ftx1-hub` package that opens 4532, 8532 and 8533 to
  Tailscale devices only (the services listen everywhere, systemd drops every other
  address). It also gives the Windows and Mac apps' Remote mode this radio. The
  price: rigctld has no password and no transmit gate, so any device on the tailnet
  could key the radio, as with `ftx1pi`.
- `ftx1-audiostream.py` serving several clients. It serves one now, so an iPad on
  the hub and the desktop app would lock each other out of the audio.

**In v1**
- Connect/Disconnect, host, the reason when it fails, reconnecting by itself.
- MAIN and SUB boxes: frequency (type it, or wheel over a digit), mode, band, V/M,
  memory channel, TX/RX tags, HI-SWR, squelch type, split, TX side, swap, audio swap.
- S-meters for both; PO, SWR, ALC and the rest while transmitting. RF power.
- Receive audio, Main and Sub: volume, squelch, mute, output device.
- Enable Transmit (off at every start), the license guardrail, and hold-to-talk PTT
  **with the computer's microphone**. The Windows app only keys, for the radio's own
  microphone. With audio flowing, the Pi's watchdog unkeys if the link drops while
  PTT is held; a bare key has no such protection.
- Settings: connection, audio devices, callsign/grid/license, polling.
- English, Spanish, German, Italian and French from Core's strings; dark and light.

**Not in v1**: phase 4: MENU grid, filters, Deep Settings, memory list and scan,
TUNE, clarifier, profiles, waterfall, themes, WPSD, Local mode (own rigctld). Phases
5 and 6 as in the roadmap. No hub of its own: `ftx1-hub` does that.

**Parts**
- Views are written new: WinUI's XAML and controls don't carry over. Each follows its
  Windows counterpart's layout and wording.
- To Core: `ChannelPlayer` and the mixing half of `AudioPlayback`, behind an output
  interface (Windows keeps WASAPI), and what can be shared of the window's display
  rules (TX/RX tags, mode tags, status texts), so the two apps can't drift apart.
- Audio on Linux: ALSA's `libasound` called directly, on the `default` device, which
  PipeWire and PulseAudio provide on a desktop. Nothing extra to ship.
- Settings in `~/.config/ftx1-remote/settings.json`, its own small class: the Windows
  app's `AppSettings` has 120 members, most for later phases.

**Drawing cost, measured** with a throwaway 1200 x 800 window on `raspberrypi`, off
screen and without its graphics chip, so probably the worst case: 70% of one of its
four cores with a waterfall at 21 rows/s, 23% for meters and digits twice a second
(start-up work included), 3% idle, about 110 MB. Fine for v1; phase 4's waterfall
should be measured again on a real screen first. A PC or laptop won't notice.

**Tests**: Avalonia's headless mode runs the real window in the test suite, on WSL and
the Pi, against `FakeRig`: click, check what the rig was sent and what is shown, save
pictures to look at. WSL can show the window (WSLg); its sound is no substitute for
real Linux.

**Steps**, each its own commits, with all tests, before the next:
1. The project, an empty window, settings, connect/disconnect and the connection
   states; headless tests.
   **Done 2026-12-29.** `RigConnection` (Core) connects a `RigSession`, keeps trying,
   and says where the fault is, as the Mac does: name not found, computer not
   reachable, rigctld refused, another radio's rigctld, radio silent, link lost.
   `Apps/FTX1Remote.Desktop/` is the window around it; SIGTERM closes it the ordinary
   way. Read from the live radio through an SSH tunnel (24 polls in 15 s); the
   window itself has run in WSL, not yet with the radio or on a real Linux desktop.
   - `Apps/FTX1Remote.Desktop.Tests/`: `dotnet test` there; `FTX1_UI_PICTURES=<folder>`
     saves pictures of the window. 9 pass on WSL and on the Pi.
   - Changed for every program, found by these tests: a radio switched off during a
     poll left each remaining read to its own timeout. Now three unanswered commands
     in a row are checked with "FA", and the poll ends (`RigSession.RigSilent`,
     noticed in ~4 s). The recordings still match. The Windows app and the hub don't
     show it yet, and the installed hub (0.1.1) doesn't have it.
   - To run it here: `DOTNET_ROOT=~/.dotnet
     Apps/FTX1Remote.Desktop/bin/Debug/net10.0/ftx1-remote`.
2. VFO boxes, tuning, modes, band, memory, split, swap; meters; power. Receive only.
   The user runs it on the radio.
   **Built 2026-12-29, the user's test on the radio is open.** 17 window tests (mouse
   and wheel on the real window against the fake radio) and 917 shared ones pass; the
   real radio's state was read and shown correctly through an SSH tunnel, but nothing
   was sent to it.
   - In Core, used by both windows now: `VfoBox` (what a MAIN or SUB box shows, and
     what may be done in it), `FrequencyText`. The Windows app's boxes were rewired to
     it: builds and the recordings match, but nobody has looked at it yet.
   - `RigSession.StepFrequencyAsync` (Core, only the Linux window uses it): wheel
     steps add up on a target shown at once, only the newest is sent. It subtracts
     the RX clarifier, which "FA" includes; the Windows entry flyout's arrows don't,
     so with RX CLAR on each step there probably adds the offset again (not tried).
   - Different from the Windows window, on purpose: no mode picker beside the box's own
     mode menu; the transmit meter shows on the side that transmits, SUB included; the
     S-meter has only the lighted analog face; the audio swap button comes with the
     audio (step 4), though swaps are already remembered.
   - On `raspberrypi`'s own (virtual) desktop, polling the real radio: 28% of one
     core, 214 MB; 1% while not connected.
3. The Pi side: several audio clients, the opt-in ports; package 0.2.0.
   **Done 2026-12-29: installed and opened on `raspberrypi` by the user (0.2.0)**, with
   the iPad on the hub and the Windows and Linux apps direct, all connected at once.
   Checked from the PC: 4532 and 8532 answer over Tailscale and are silent on both of
   the Pi's home network addresses; the hub's 8765 answers on all.
   - `ftx1-audiostream.py`: one capture for up to eight clients, a thread and a 2 s
     queue each. A slow client skips its own audio only; one that takes nothing for
     10 s is dropped. Checked with a stand-in sound card (`Pi/tests`) and on
     `raspberrypi` with the radio's audio: three clients at the full 44,100 frames/s,
     a fourth stalled for 20 s beside them, about 2% of a core.
   - `sudo ftx1-hub-ports open`/`close`: a systemd drop-in for each of the three
     services (listen everywhere, `IPAddressAllow=100.64.0.0/10` beside the
     installed "this computer only"), then all are restarted, the hub first so it
     unkeys. A command rather than a line in `hub.json`, which those services don't
     read. Updates keep it, purge removes it.
     In 0.2.0 it is in `/usr/sbin`, which a normal user's shell doesn't search, so
     showing the state needs `sudo` too; from 0.2.1 in `/usr/bin`.
   - Transmit audio still plays one client at a time: a second one waits.
4. Receive audio: Core's shared player, ALSA, controls. The Windows app is rebuilt
   and its audio tried again, since its player moves.
   **Built 2026-12-29. Linux app: sound, volume, squelch and swap tested by the user
   the same day on the PC (WSL).** Not yet: Mute, the Windows app.
   - Core: `ChannelPlayer` (buffer, squelch, volume, mute; it takes the squelch tail
     instead of reading the settings) and `AudioMix` (both receivers, resampled, in one
     stereo stream). Windows' `AudioPlayback` keeps only WASAPI.
   - Desktop `Audio/`: `AlsaOutput` (S16 stereo at 48 kHz, 80 ms, its own thread, which
     also opens and closes the device: a stuck sound server once held the window up
     for 28 s; gives up on a device that takes nothing for 2 s), `RigAudio` (stream, swap, output;
     tries the output again every 3 s), `ChannelAudioView`, `MainWindow.Audio.cs`. The
     audio runs from the first connection until Disconnect. No on/off switch.
   - **Never plays to the radio.** With the app on the radio's own computer, the
     desktop's default output can be the radio's USB audio, its transmit input: it is
     on `raspberrypi`. `RadioSoundCard` finds that card (the USB sound card on the same
     hub as the radio's CP2105); it isn't offered, and with it present "System default"
     plays nothing and asks for another output.
   - With SQL at its left end the squelch is off, as on the Mac and iPad; not so on
     Windows, where static stays silent there.
   - Checked with the radio's own audio: PC (WSL) over Tailscale 25 s and
     `raspberrypi`'s headphone output 20 s, no dropouts, 2% and 4% of a core; the
     radio's card refused.
   - "default" is PipeWire only with `pipewire-alsa` installed. `raspberrypi` doesn't
     have it, so its "default" is the first sound card: the `.deb` recommends it.
5. Transmit: gate, PTT, microphone, unkeying on close, crash and lost link. Dummy
   load first.
   **Built 2026-12-29. Windows app (Remote mode, `raspberrypi`) tested on the radio by the
   user the same day:** voice, release, Enable Transmit off while keyed, closing the
   window while keyed, and killing the program while keyed (the Pi unkeys) all work.
   Keyed about 0.1 s after the microphone started. Alt+F4 does nothing while PTT is held
   with the mouse (cause not found, nothing in our code handles it). **Not yet: the Linux
   app on the radio, Windows' Local mode.** 938 shared tests on WSL,
   Windows and the Pi, 34 window tests on WSL and the Pi, the Windows app's recordings
   match (one earlier check, run beside a build, was one poll off).
   - `VoicePtt` (Core, both apps). On a press: gate, microphone on, wait for its first
     audio, connect to 8533 and send silence, key, then the voice. So nothing is keyed
     for a microphone or connection that doesn't work, and the Pi's watchdog guards
     the transmission from its first moment. The key comes a little later for it.
     On release: 100 ms more microphone, 300 ms to play out, unkey.
   - It unkeys by itself when the microphone fails or is quiet for 1 s, the audio
     link or rigctld is lost, three polls in a row find the rig unkeyed, or the lock or
     the license says so. A hung window sends no more audio after 1 s, so the Pi unkeys.
     Letting go while the window isn't in front also ends it (Linux).
   - Receive audio is silent while the microphone is on (`ChannelPlayer.IsSilenced`).
     Another MOD SOURCE than USB or AUTO is warned about, not refused.
   - For every program (`RigSession`): an unkey that failed is sent again once the
     radio answers; and closing while a command waits for its answer (polls have
     taken 2 s) no longer loses the unkey, it goes out on a second connection.
   - Linux: `AlsaMicrophone` (S16 mono at 48 kHz, own thread; refuses the radio's own
     card, and the system default where that card is plugged in, so on `raspberrypi` a
     microphone must be chosen). Enable Transmit is off at every start.
   - Windows: Settings → Audio → PTT microphone (default: Windows' own default; "The
     radio's own microphone" = keys only, as before). In Local mode it needs the
     Transmit audio output, and without one PTT only keys, as before. The Integrated
     View's PTT does the same.
   - ALSA capture checked with a virtual microphone in WSL only (39 ms to the first
     audio, no gaps in 10 s), never with a real one.
6. Settings window, languages, layout on small screens, a basic `.deb` for x64 and
   arm64.
   **Built 2026-12-30; the package not yet installed anywhere.** 45 window tests on the
   Pi (44 on WSL, which has no ALSA MIDI), 950 shared ones on all three machines.
   - `SettingsWindow`: output, microphone, squelch tail, license, theme (Auto, Light,
     Dark), polling (the Windows app's ranges). All apply at once. The radio's computer
     stays in the main window. No custom license table. Callsign and grid come with the
     first feature that uses them (phase 5).
   - Small screens: 700 x 400 at least (it was 960 x 420). Below 960 px the buttons
     between the boxes go under them; the middle scrolls; Enable Transmit and PTT stay
     in view. `SettingsWindowTests.FitsSmallScreens` checks three sizes in all five
     languages. No touch screen tried.
   - `Scripts/build-desktop-deb.sh` (`ARCH=amd64` or `arm64`, about 45 MB): menu entry,
     icons, licenses. Checked: a simulated install on Ubuntu 24.04 and on the Pi, and the
     packaged program started on both (on the Pi's desktop, in German, not connected).
     Installing the arm64 one on `raspberrypi` also brings `pipewire-alsa`, so ALSA's
     default there becomes PipeWire.
   - Language: the desktop's. An empty `LC_ALL` in the environment gives English.

Phase 2's step 5 tests, which had to come before step 3, are done.

### HaliKey from anywhere (decided 2026-12-29; all four built 2026-12-30; 1 and 4 tested)

Works today: the Mac and Windows CW Key windows, in Local mode and in Remote mode with
a computer that runs `Pi/ftx1-cwkey.py` (`ftx1pi`; `raspberrypi` doesn't have it).
1. `ftx1-cwkey` in the hub package, and port 8534 in `ftx1-hub-ports`: Mac and Windows
   key the radio on `raspberrypi`.
   **Built 2026-12-30 in hub 0.3.0, installed and keyed by the user the same day (HaliKey on
   the Mac, Remote mode).** `ftx1-hub-cwkey`
   runs only while `/dev/ftx1-key` (the radio's second USB port, a new udev rule) is
   there, like rigctld. An update opens 8534 too if the operator had opened the others.
   Element timing on the Pi with a stand-in port, 20 s at 25 WPM: median error 0.01 ms,
   at most 0.3 ms, or 6.4 ms with all four cores busy.
2. The CW Key window in the Linux app, with ALSA MIDI and Linux serial input in place
   of `CwMidiKeySource` and `CwSerialPort`; the rest is already in Core.
   **Built 2026-12-30, not yet tried with a real key.** Straight to `ftx1-cwkey` on port
   8534 behind this app's own transmit gate, as its PTT goes, not through the hub's
   WebSocket. The controller, the MIDI key logic, the Arduino reader and the sidetone's
   oscillator moved from the Windows app to Core (`ICwMidiInput`, `ICwSerialPort`,
   `ICwSidetone`); Linux's are in `FTX1Remote.Desktop/CwKeying/`, `AlsaMidiInput` in Core. MIDI is ALSA's
   sequencer (WSL has none). The serial list leaves out the radio's CP2105, and opening
   it is refused: Linux sets RTS and DTR on opening, which would key the radio.
   Tested on the Pi with a virtual MIDI key, a pseudo-terminal and a stand-in service.
3. A key plugged into `raspberrypi` itself, keyed there by the hub.
   **Built 2026-12-30 in hub 0.4.0, not yet installed or tried with a real key.**
   `"CwKey": "paddle"` or `"straight"` in `hub.json` (empty = off, the default);
   `HubLocalKey` (Core), MIDI only, not the Arduino. Nobody arms it: it follows the hub's
   transmit lock, and keys only in CW. `ftx1-cwkey` serves one key at a time, so this one
   takes it at the first press and gives it back after 5 s idle
   (`CwRemoteKeyingDriver.ReleaseWhenIdle`); while an app's CW Key is armed, it does
   nothing and the log says so. 40 ms playout delay, the radio's keyer speed and its own
   sidetone. After an RF feedback cutoff it stays off until the lock has been on and off.
   The hub's service now sees `/dev/snd/seq` (`DeviceAllow`) instead of no devices.
   Checked on the Pi: virtual MIDI key → hub → real `ftx1-cwkey.py` with a stand-in port,
   360 line changes, median 0 ms off, only the very first dit 20 ms long. Not checked
   before the install: ALSA inside the service's sandbox.
4. Key events through the hub's WebSocket (`docs/cw-protocol.md`), for the Mac's Hub mode.
   **Built 2026-12-30 in hub 0.3.1, before part 2 at the user's request; keyed by the user
   the same day (HaliKey on the Mac, Hub mode). Not reported: locking transmit or pulling
   the key's plug while keyed.** The Mac opens `ws://<hub>:8765/cw-key` beside its usual connection;
   `HubCwKeyRelay` (Core) gates it like a client's PTT and passes it to `ftx1-cwkey`.
   Port 8534 needn't be open for it. The Windows app's hub does the same in Remote mode,
   not in Local mode; a Mac as the hub doesn't. Checked: hub tests (`HubCwKeyTests`), and
   the Swift driver compiled on Linux → real hub → real `ftx1-cwkey.py` with a stand-in
   port (60 ms elements within 1 ms). Apple's WebSocket class
   (`CWKeyWebSocketTransport`) couldn't run there; the Mac test covers it.

## Phase 4 design: rig-control parity (approved by the user 2026-12-30)

**Goal.** The Linux app does everything with the radio itself that the Windows app does.
Decoders, logbooks and APRS are phase 5, the SDR windows phase 6.

**What is there already.** Reading and setting is in Core and runs in the hub and the
Windows app today: `RigSession.Menu` (`RigMenuControls`), `.Filter`
(`RigFilterControls`, clarifier included), memory scan, TUNE, `MemoryListStore`,
`DeepSettingsCatalog`, `ProfileEngine`/`ProfileStore`, `RigStatusItem`, `WpsdFollower`
and `WpsdControl`. So phase 4 is mostly views. Not in Core yet: the waterfall's
`ScopeProcessor`, `AudioRecorder`, `TransmitHold` and the MENU grid's table of buttons.

**What it adds**

| | Contents | Where |
|---|---|---|
| MENU grid | all three pages, 28 places each | main window |
| Status lamps | the Windows strip's 18 | main window |
| TUNE | carrier at 15 W for up to 20 s | beside RF POWER |
| Filters | width, shift, contour/APF, N/W, notch, MAIN/SUB, Filter Function Display | main window |
| Clarifier | RX, TX, offset (MAIN only, as the radio has it) | with the filters |
| Memory | list, search, recall, scan, skip | own window; Scan and Skip in the main one |
| Deep Settings | the FM page's six SET-mode buttons | own window |
| Profiles | save, compare, apply, undo; the Mac's and Windows' files | own window |
| Hotspot | C4FM callsign and reflector in the boxes, WPSD Control Panel | boxes; own window |
| Scope | waterfall or oscilloscope of MAIN's audio, off by default | main window |
| Recording | RECORD and PLAY on the CW page | Recordings window |

APRS buttons on the FM page stay greyed until phase 5. Settings gains HOME frequencies,
the hotspot's address and login, and "Pause waterfall on TX".

**Main window.** Everything in one fixed layout would need about 1200 x 1000. Instead
**Scope, Filter and Menu are sections that open and close**, each with a button in the
top row, remembered. The middle scrolls as now; Enable Transmit and PTT stay in view. A
small Pi screen shows one at a time, a PC all three. At 1400 px and wider, Menu goes to
the right of the boxes instead of below them.

**One table for the MENU grid.** The Windows grid builds its buttons in 982 lines that
mix what a button is (number, name, value, range, what it sends, when it is greyed) with
WinUI. The first half moves to Core as `MenuCells`; both apps draw from it, as they do
with `VfoBox`. The Windows grid is rewired to it, so the user opens its three pages once.
The filter panel, Deep Settings and the other windows are written new and only call Core.

**Transmitting.** TUNE, MOX and ANT TUNE key the radio. They go through the app's
Enable Transmit and license (`TransmitGate`), as in Windows. Disconnecting or
closing the window ends both first. If the app dies or the link drops, nothing in the app
can unkey, and the Pi's watchdog only guards a transmission that has audio on port 8533,
as PTT does. So TUNE also sends silence there, as the Mac does through a hub: the Pi then
unkeys within about 1.5 s. MOX stays unprotected, as in the Windows app; the app sends MOX
off once the link is back.

**Scope.** Phase 3's measurement (70% of one of the Pi 4's cores at 21 rows/s) was off
screen and without the graphics chip. It is measured again on the Pi's desktop before
the view is built. Goal: at most 40% of a core on the Pi; if it takes more, fewer rows
per second there. It costs nothing while its section is closed.

**Connection modes** (user, 2026-12-30: Remote, Local and Hub in Settings, as in the Mac app).
Settings gets a Connection group; a change applies at the next Connect.
- **Remote**: as now. Also reaches a computer running `ftx1-hub`, once its ports are open.
- **Local** (step 7): the radio's USB on this computer.
  - rigctld: Core gets the Windows app's process controller and version check (start, adopt
    a running one, refuse one for another radio), with the paths and process handling per
    system. The package brings the hub's rigctld, built for x64 and arm64.
  - Audio: the radio's own card through ALSA, found by `RadioSoundCard`: stereo in for MAIN
    and SUB, and PTT's voice out. PTT unkeys without a watchdog on another computer, so a
    crash leaves the radio keyed until rigctld is stopped or the radio's own time-out ends
    it, as in Windows' Local mode. To look at: a small helper process that unkeys.
  - CW Key: the radio's second serial port directly, as in Windows. Linux raises RTS and
    DTR on opening, which would key the radio: solve and prove this on a stand-in port and
    then the dummy load first, or leave CW Key to `ftx1-hub` in this mode.
  - The user must be allowed to use serial ports (`dialout`); the app says so if not.
  - With `ftx1-hub` installed on the same computer, its services hold the radio's ports
    and sound card: the app says so and offers Remote with `127.0.0.1`.
- **Hub** (a phase of its own, after phase 4): port 8765, as the iPad does. Neither the
  Windows app nor Core has a client for it, only the hub side; the Mac uses the iPad's.
  `RigSession` works on a rigctld link, so a second kind of session is needed under every
  view. Written in Core, so Windows gets the mode too. What it gives over Remote: only
  8765 has to be open, and the hub's Enable Transmit guards the radio. What it costs: 8 kHz
  audio (no APRS decoding here, no scope above 4 kHz) and only what the protocol carries.

**Not in phase 4**
- **Color themes** (Glossy Black, Dusty Rose, Icy Mint) and the digit fonts: looks, not
  control. The app has Auto, Light and Dark. Phase 7 if wanted.
- Custom license table, digital S-meter: phase 7 likewise.

**Decided by the user 2026-12-30:** Local mode is phase 4's last step, and Hub mode follows
phase 4 for Windows and Linux together; sections in one window; color themes in phase 7.

**Steps**, each its own commits, with all tests and pictures in five languages, before the
next. The user tries each on the radio; steps 1 and 2 also need a look at Windows.
1. The sections; `MenuCells` in Core; MENU grid, status lamps, HOME. MOX and ANT TUNE
   into the dummy load.
2. Filters, Filter Function Display (without its spectrum) and clarifier; TUNE, dummy load.
   TUNE's silence for the watchdog goes in Core, for the Linux app only at first.
3. Memory list, scan and skip.
4. Deep Settings and Profiles.
5. Hotspot: boxes and WPSD Control Panel.
6. Measure, then the scope and the filter display's spectrum; recording. `ScopeProcessor`,
   `AudioRecorder` and `TransmitHold` move to Core, and the Windows recordings must still
   match.
7. Local mode, and Connection in Settings. Needs the radio's USB on a Linux computer for
   an evening.

**Tests.** As in phase 3: the real window against `FakeRigctld`, clicking each control
and checking what the radio was sent. For the grid one test walks every cell of the
table, so a button without a view or a command can't slip through. Nothing automated
touches the real radio.

### Step 1: MENU grid, status lamps, HOME (built 2026-12-30; not yet tried on the radio)

- **`MenuCells`** (Core, `Services/`) is the grid as a table: number, names, value, what
  a press or step sends, when it is greyed. `MenuHost` is what a button needs from its
  window (HOME, APRS lists, recordings, Deep Settings); one that is missing leaves its
  buttons greyed, so the Linux app's PLAY, RECORD, S.LIST/M.LIST and SETTING buttons are
  grey until their steps. The Windows `MenuGrid` draws the same table now, also for the
  Integrated View's transmit settings.
- **Linux**: `Controls/MenuGridView` and `Controls/StatusStripView`, `MainWindow.Menu.cs`.
  A MENU button in the top row opens the section, below the rest or beside it from
  1400 px; remembered. The lamps are always shown. HOME frequencies are in Settings and
  apply on Enter or when the field is left.
- **MOX on disconnect** (Core, so Windows and the hub too): disconnecting or closing now
  sends MOX off if this program switched it on (before, only PTT was ended), and a MOX
  that was on when the link dropped goes off once the link is back.
- **Tests**: `MenuCellsTests` presses or steps every button of the three pages against
  the fake radio and compares what was sent; `MenuGridTests` through the Linux window.
  959 shared tests pass on WSL, Windows and the Pi, the desktop's 49 on WSL (one skipped
  there) and the Pi, and the Windows recordings match. Two older tests that depended on
  timing failed on the Pi and were fixed (a fake microphone delivering from two threads
  at once, and a tuning test the fake radio could answer too fast for).

### Step 2: filters, clarifier, TUNE (built 2026-12-30; not yet tried on the radio)

- **FILTER**, a section like MENU (button in the top row, remembered in
  `ShowsFilter`), above MENU: `Controls/FilterView.cs`, `FilterDisplay.cs` (no
  spectrum until step 6) and `CommitSlider.cs`, over Core's `RigFilterControls`.
  Same rules as the Windows panel: a slider sends once it is let go, and moving
  CONTOUR/APF/NOTCH while off turns it on, frequency first. The clarifier is always
  MAIN's.
- **TUNE** is beside RF POWER: Core's `RigSession.Tune`, as in Windows.
- **TUNE's guard** (`TuneGuard`, `RigSessionOptions.OpenTuneLink`): silence to port
  8533 while the carrier is on, so `ftx1-txaudio.py` unkeys within about 2 s if the
  app dies, hangs or loses the network. The link is open before anything is changed or
  keyed, TUNE is refused without it, and it ends the carrier if it breaks. The rules
  are checked again after the link opens, since that can take seconds. **Only the
  Linux app sets it**; without it the Windows app's TUNE is as before. It doesn't
  guard while another program holds port 8533 (that service takes one at a time).
- Below 960 px the host box loses its caption, to make room for FILTER.
- **Tests**: `FilterTests` presses and moves every control through the window and
  compares what the fake radio got; five TUNE guard tests in `RigSessionTransmitTests`,
  one through the window. 964 shared tests pass on WSL, Windows and the Pi, and the
  Windows recordings match. Package 0.3.0.

### Step 3: memory list, scan, skip (built 2026-12-30; not yet tried on the radio)

- `MemoryListWindow.cs`, `MainWindow.Memory.cs`: **Mem List**, **Scan** and **Skip** beside
  CW Key. The list, its search, MAIN/SUB recall and the scan controls are the Windows
  window's, over Core's `MemoryListStore` and `RigSession.MemoryScan`; no Core change.
- The channels are kept in `~/.local/share/ftx1-remote/memory-channels.json`: read by
  itself the first time, then only on Refresh. Reading stops when the radio goes silent
  or the link drops.
- **Core fix**, so Windows and the hub too: a channel the radio didn't answer for was
  dropped from the list as if it were blank; now it keeps its last known entry.
- Only the rows on screen are built, so several hundred channels cost nothing.
- **Tests**: `MemoryTests` through the windows, `MemoryListStoreTests` for the fix. Found on
  the way: `HubLocalKeyTests` waited a fixed time for a mode the hub learns by polling
  (failed once on the Pi, reproduced with a slow poll); it now waits for the mode.

### Step 4: Deep Settings and Profiles (built 2026-12-30; not yet tried on the radio)

- `DeepSettingsWindow.cs`: the FM page's six SETTING buttons, one window at a time, from
  Core's `DeepSettingsCatalog`. As in Windows: only the tab shown is read, a change is
  sent at once, typed values on Enter or on leaving the field, resets and card or
  calibration items are only listed. The wheel always scrolls and never turns a value.
- `ProfilesWindow.cs`, `AskWindow.cs`: the **Profiles** button beside CW Key, over Core's
  `ProfileEngine` and `ProfileStore`. The files are in `~/.local/share/ftx1-remote/profiles`
  and are the Mac's and Windows'. Not while transmitting, tuning or scanning; keying the
  radio stops an apply before its next write.
- **Core fixes**, so Windows and the hub too:
  - A menu text with spaces was sent with rigctld's `W`, which splits at them. It now goes
    out as Profiles already did (`WriteMenuTextAsync`); an empty one as a space, since
    without a value the command is a read. A `;` is refused. The Mac still has the first
    fault (`RigctldClient.setMenuItem`).
  - Reading a profile from a radio that had gone silent gave an almost empty one, and
    "Update from Radio" put it in the good one's place. It now fails instead.
- **Tests**: `SettingWindowsTests` through the windows, `MenuItemTests` and `ProfileTests`
  for the fixes.

### Step 5: the hotspot (built 2026-12-30; not yet tried against the real one)

- **The boxes** show who is transmitting through the WPSD hotspot and its reflector on
  the side in C4FM (`VfoBox.Caller`/`Reflector`, filled by Core's `WpsdFollower`), and
  nothing while that side scans or in the split TX box. A long callsign shrinks; the
  frequency never moves.
- `WpsdWindow.cs`: the **WPSD** button beside CW Key, the Windows panel: link, unlink,
  Parrot, last heard, system actions. Opening it only reads; every system action asks
  first. Its words are shared through Core's `WpsdText`, except three that name a page of
  the Windows Settings.
- **Settings → WPSD hotspot**: address, whether to show the caller, admin user (empty =
  pi-star) and password. The password is not in `settings.json` but in `wpsd-password`
  beside it, unencrypted and readable by the user alone (`PrivateFile`): the Pi's desktop
  runs no keyring. It goes to the hotspot unencrypted, as WPSD has no HTTPS.
- **Tests**: `HotspotTests` against a stand-in (`FakeHotspot`).

### Step 6: the scope and recording (built 2026-12-30; not yet tried with the radio's audio)

- **Measured first**, on `raspberrypi`'s own desktop, which draws with the graphics chip:
  the real window with a stand-in radio and audio takes about 13% of a core with SCOPE and
  FILTER closed and about 28% with both open, at the full 21 rows a second (goal: 40% at
  most). Opening a section the first time costs a whole core for some seconds; that was a
  build compiled as it runs, and the package is compiled beforehand (not measured). Phase
  3's 70% was without the graphics chip; drawing by the processor alone took over a whole
  core here.
- **In Core now**: `ScopeProcessor`, `AudioRecorder`, `Recordings` (its folder can be
  set), `SdrAudioFileWriter`, `WaterfallPalette`, and `TransmitHold` on `RigPollTimer`,
  with the CW hold time passed in.
- **SCOPE section** (off by default): waterfall or oscilloscope, each with its own zoom.
  Closing it is the other apps' Off. The analysis runs while SCOPE *or* FILTER is open, so
  the filter display has its spectrum without the scope; Windows needs the scope on.
- **Settings → Pause waterfall on TX** (on). The CW hold is fixed at 1.5 s.
- **RECORD and PLAY** on the CW page. The files go to `recordings` in the app's data
  folder. `RecordingsWindow.cs` plays them on the receive audio's output, mixed over the
  radio's audio (`PlaybackMix`), because a sound card opened directly takes one stream
  only; with the radio connected or not, never on the radio's card, and quiet while PTT is
  held. Disconnect ends a recording.
- **Tests**: `ScopeTests`; in the shared tests `ScopeProcessorTests`, `TransmitHoldTests`
  and `RecordingsTests`, which this code had none of before.

### Step 7: the radio on this computer (built 2026-12-30; not yet tried with the radio)

**Settings → Connection**: Remote (as before) or Local (USB), taken at the next Connect.

- **rigctld**: `RigctldProcessController` and `RigctldBinary` are in Core now, with names
  and paths per system. `LocalRigctld` finds the radio's first port under
  `/dev/serial/by-id` (or takes the one chosen), starts the package's own rigctld with
  `post_write_delay=10` as on the hub, and starts it again when the cable was out or it
  died. One already running is used and never stopped; one for another radio is refused.
  A stale one is killed only if it holds the port (Windows kills all by name, as before).
  It says so when `ftx1-hub` has the radio, when the user isn't in `dialout`, and when no
  radio is plugged in.
- **The guard** (`RigGuard`, process name `ftx1-rig-guard`): measured on a stand-in radio,
  rigctld never unkeys when it ends, however it is ended. So the app starts itself a second
  time around rigctld and tells that process twice a second whether it has keyed the
  radio (PTT, TUNE, MOX). It sends PTT and MOX off when the app dies, hangs for 2.5 s
  while keyed, or rigctld dies while keyed (then through a new one). Beside a rigctld that
  was already running it does the same without owning it. It can't help if it is killed
  too, or the USB cable comes out.
- **Audio**: `LocalRadioAudio.cs`: MAIN and SUB from the radio's sound card, the voice into
  it. The card takes one program, so WSJT-X can't share it while the app is connected.
- **CW key**: `LinuxKeyLine`, RTS or DTR of the radio's second port. Linux raises both on
  opening a port, so arming can key the radio for an instant until the next call clears
  them, as `ftx1-cwkey` already does. **Dummy load first**: a pseudo-terminal has no such
  lines, so the keying itself is untested.
- **Package** 0.8.0 brings rigctld (`Vendor/linux/`), Hamlib's licenses and the source's
  address. Before a *release*, attach the Hamlib source as for the other apps.
- **Tests**: `LocalModeTests`, with the real rigctld and guard; the radio is a
  pseudo-terminal (`StandInRadio`).

## Phase 5 design: the audio modes (approved by the user 2026-12-30)

CW, RTTY/PSK, FT8/FT4, FreeDV and APRS in the Linux app, with logging: what the Windows
app's windows do, on the radio's MAIN and SUB sound, in Remote and Local mode.

**Measured first (2026-12-30)**: the neural CW decoder (ONNX Runtime 1.30) runs on Linux.
31 s of synthesized 20 WPM CW with light noise came out without a mistake on both machines,
from both decoders. Load, as part of one core:

| | this PC (WSL) | `raspberrypi` (Pi 4) |
|---|---|---|
| Neural | 3.4% | 20%, loads in 0.4 s |
| Classic | 1.1% | 2.7% |

So neural is the default on the Pi too. This also closes phase 1's last open check. FT8's
and FreeDV's were measured at the start of steps 3 and 5.

**What there is.** The demodulators, modulators and senders for RTTY/PSK, FT8/FT4, FreeDV
and APRS are in Core and tested on Linux and the Pi. Still in the Windows app: the CW
decoders and sender, the RTTY/PSK receiver, the PSK Reporter uploader, the logbooks and the
players for decoded speech and the CW monitor tone. They hang on Windows' UI timers and
sound devices; they move to Core behind the interfaces phase 1 made, unchanged otherwise.
The windows are written anew, as in phase 4.

**The windows**
- One window per mode, as in the other apps, opened from a **Modes** menu beside CW Key:
  five more buttons wouldn't fit a small screen.
- Sources are MAIN and SUB. The SDR comes with phase 6.
- Settings gains **Station** (callsign, grid), **Logbook** and **APRS**.
- A decoder costs nothing while its window is closed. APRS is the exception: it decodes in
  the background once it is switched on, as elsewhere.
- Decoding a WAV file (CW, RTTY/PSK, FreeDV) is in, from the Recordings window's folder.

**Transmit**: RTTY/PSK, FreeDV and APRS send their sound where PTT's voice goes: the Pi's port
8533, or the radio's own card in Local mode. So the same watchdog, or the guard process,
unkeys if the app dies. All pass the same Enable Transmit, band and License gate, and only
one of them, PTT or TUNE can transmit at a time. CW is sent by the radio's own keyer: if the
app dies, the radio finishes the line it has (50 characters at most), as with Windows. In
Local mode the guard will stop that too.

**Logbook.** HRD and Log4OM are Windows programs, so on Linux:
- **Wavelog**, as in the other apps: Log QSO, Retry, the frequency and mode for Wavelog's
  pages, and tuning from its spots. The token goes in a file only the user can read, like the
  hotspot password.
- **An ADIF file of the app's own** (`log.adi`), always written, so a QSO isn't lost when
  Wavelog can't be reached. "Worked before" is read from it; an existing log can be imported
  once from an ADIF export.

**The APRS map** is drawn by the app itself from OpenStreetMap's tiles. The Windows app shows
a web page for it, which on Linux needs a browser component that isn't on every system.
Whether the SDR's web pages need one is phase 6's question.

**Not in it**: FT8/FT4 transmit and the PSK signal browser (Windows has neither), a voice
keyer, and MAIN/SUB decoding at the same time in one window.

**Steps**, each with all tests, pictures in five languages, and a package:
1. CW receive, the Modes menu, Settings → Station, decoding files.
2. CW sending with macros and the monitor tone; the log, Wavelog, worked before. Dummy load.
3. FT8/FT4 and PSK Reporter. Nothing transmits.
4. RTTY/PSK, receive and send, with logging. Dummy load.
5. FreeDV, receive, send and FreeDV Reporter. Dummy load.
6. APRS: lists, map, beacon and messages.

**Tests**: the decoders' known recordings through the whole app (stand-in stream, resampler,
window), the senders decoded again by the receivers from what arrives at port 8533, the
keyer on the stand-in radio, and Wavelog and PSK Reporter against stand-ins. Code that moves
to Core also has to pass on Windows with the recordings unchanged. Automated tests send
nothing to the real sites and never key the real radio.

**Decided by the user 2026-12-30:** this order; Wavelog and the app's own ADIF file; the map
drawn by the app.

### Step 1: CW receive (built 2026-12-30, version 0.9.0; not yet tried on the radio)

- In Core: both CW decoders and `CwReceiver`, unchanged in how they decode. The receiver
  gets its settings, file reader and web-page capture handed in (`CwReceiverOptions`,
  `IWebSdrTap`); Windows still reads any format Media Foundation does, Linux WAV files.
- Core references only ONNX Runtime's .NET half. The native library (25 MB) and the model
  come with the programs that decode CW, not with the hub.
- **Modes → CW** (`CwWindow`, `MainWindow.Modes.cs`) and Settings → Station. The decoded
  text is kept in blocks of about 600 characters, so an update doesn't lay out hours of it:
  one text of 5,000 characters took 36 ms per update on this PC.
- Tests: `CwReceiverTests` (synthesized CW through both decoders, side, pause, files) and
  `CwTests` (the real window on the stand-in stream).

### Step 2: CW sending and the log (built 2026-12-30, version 0.10.0; not yet tried on the radio)

- In Core, used by the Windows app too: `CwSender`, the monitor tone (`CwMonitorTone`),
  `WorkedStationsStore`, `WavelogRadioReporter`, what a log pane does (`QsoLogging`), and what
  the sender, the log and Wavelog take from the radio (`RigSession.Logging.cs`). New:
  `AdifLog`, the app's own log file.
- **The CW window** has a Send and a Log QSO part, each of which can be put away: macros
  (Ctrl+1…9 fill the line), BK-IN, speed, keyer memory, Monitor, Esc to stop, Ctrl+L to log. A
  click on a decoded callsign makes it Their call; its colour says whether it was worked.
- **The log** is `~/.local/share/ftx1-remote/log.adi`, only ever added to. Settings → Logbook
  imports another ADIF file into it once, skipping what is there (call, minute, band), and
  has Wavelog's three switches. QSOs Wavelog didn't take can be sent again until the app is
  closed.
- **One transmission at a time**: the sender waits while PTT is held or TUNE runs, and those
  are refused while it keys. This is new on Windows as well, where tuning from Wavelog is now
  also refused while PTT is held.
- **Stopping**: closing the app, Disconnect and Enable Transmit off stop the radio's keyer
  first, then unkey. Lines still waiting are dropped when the connection is lost, so nothing
  starts sending by itself after a reconnect. In Local mode the guard process stops the keyer
  too if the app dies. In Remote mode a killed app leaves the radio to finish its line.
- The monitor tone is mixed into the sound that is already playing, since a sound card
  opened directly takes only one player.
- **Squelch** (2026-12-30, both apps): only in FM and C4FM. HF noise never falls quiet, so in SSB
  and CW it stayed shut: 40 m arrived at 0.105 and was heard only for 1.5 s after a swap.
- **No sound output** (0.10.2, 2026-12-31): with nothing to play on, PipeWire takes the sound for
  its "Dummy Output" and drops it, so a stalled output is never noticed. While the system default
  is used, `SoundServer` asks `wpctl` (or `pactl`) every 5 s and the audio line says so; the sound
  server moves the sound itself once there is an output. On the user's WSL PC the link to WSLg is
  a user service of its own, `wslg-sound-link` (`~/.config/wslg-sound-link`), which drops the link
  while WSLg's sound server doesn't answer. If it stays silent, that server is stuck behind
  `msrdc.exe` in Windows: end it there, and WSL starts it again.
- Tests: `LoggingTests` (shared), `CwSendTests` (the real window, the stand-in radio's keyer,
  a stand-in Wavelog). Nothing was sent to a real Wavelog.

### Step 3: FT8, FT4 and PSK Reporter (built 2026-12-31, version 0.11.0; not yet tried on the radio)

- **Load, measured first**: on the Raspberry Pi 4 a 15 s slot of FT8 takes about 50 ms of one
  core, a 7.5 s slot of FT4 about 70 ms. No reason to limit anything there.
- In Core, used by the Windows app too: `Ft8Store`, `PskReporterUploader` (settings, station
  and program name handed in, `PskReporterOptions`) and, new, `Ft8Receiver`, which joins a
  mode's decoder, its messages and the reports. The server's name is now looked up in the
  background: without a network that had held up the window.
- **Modes → FT8** and **FT4** (`Ft8Window`, one for each; both can be open): MAIN or SUB, no
  SDR yet (phase 6). Unlike on Windows it also says when no sound arrives and when the
  receiver isn't in USB or DATA-U.
- `ft8lib.so` ships in the package. The arm64 one comes from `Scripts/build-native-linux.sh ft8`
  run on a Raspberry Pi, copied to `Vendor/linux/aarch64/`.
- Tests: `PskReporterUploaderTests` and `Ft8WindowTests`, which plays a slot of FT4 at its
  time through the whole app, and has a PSK Reporter of its own.
- FT4 needs the computer's clock right to about half a second (FT8: one second). The app
  doesn't check it.

### Step 4: RTTY/PSK (built 2026-12-31, version 0.12.0; not yet tried on the radio)

- In Core, used by the Windows app too: `DigiReceiver` (settings, file reader and web-page
  capture handed in, like the CW one), click-to-tune with its snap, the radio's own tones, and,
  new, `DigiRigLink`, the sender's way to the radio.
- **The radio is keyed only once the sound has somewhere to go**, and unkeyed when that breaks
  or the radio stops answering. On Windows it had been keyed first; that is new there.
- **Modes → RTTY/PSK** (`DigiWindow`, `Controls/DigiStrip`, `DigiSendPane`): one signal at a
  time from MAIN, SUB or a WAV file. Sending goes out where the decoder listens. Closing the
  window is RX: the rest is sent, then the radio unkeys. Ctrl+T, Ctrl+R, Esc, Ctrl+1…9.
- The type box holds only what hasn't gone out; the sent text is above it. After TX or a macro
  the keyboard is in the box, so that Enter or space can't press a keying button again.
- **The log** gets RTTY, PSK31 or PSK63 and the signal's frequency (dial plus tone, minus in LSB)
  instead of the radio's USB and dial.
- **One transmission at a time**, as in step 2: PTT, TUNE, the CW sender and this one refuse each
  other. Enable Transmit off, Disconnect and closing the app stop it and unkey. The guard
  process covers it in Local mode.
- **Fixed on the way** (both apps): a poll's frequency that arrived just after a wheel step had
  been sent took the display back by that step until the next poll, and another notch then counted
  from there.
- Tests: `DigiRigLinkTests` (shared) and `DigiWindowTests`: what the window sends is decoded
  again from what arrives at the stand-in for port 8533.

### Step 5: FreeDV (built 2026-12-31, version 0.13.0; not yet tried on the radio)

**Measured first** on `raspberrypi`, with the off-air sample: receiving takes 16 to 17% of one
core (15 to 16% on noise alone), sending 5%. No throttling, 29 °C. The longest wait for 50 ms of
sound was 51 ms while receiving; the quarter of a second the player holds covers it.

- In Core, used by the Windows app too: `SenderRigLink` (keying, sound and the refusals, taken
  out of `DigiRigLink`), `FreeDvRigLink` (adds the band's sideband), `FreeDvSpeechQueue`, and
  tuning MAIN to a FreeDV Reporter station. So **on Windows FreeDV too now keys only once the
  sound has somewhere to go**, and stops when that breaks or the radio stops answering.
- **Modes → FreeDV** (`FreeDvWindow`): the voice goes into the radio's sound (`PlaybackMix`);
  the receiver it comes from is silent meanwhile, without touching its Mute. The microphone is
  PTT's. Closing the window ends the over properly, callsign included; Esc stops at once.
- **Space** talks while held, wherever the keyboard is in the window except a text box; its
  repeats don't start another over, and another window taking the keyboard ends it.
- **FreeDV Reporter** as on Windows: off at first, connected only while the window is open. It
  now says "Linux" there from this app.
- One transmission at a time, as in step 4, with FreeDV in it.
- Tests: `FreeDvRigLinkTests` (shared) and `FreeDvWindowTests`: the off-air sample played to the
  window, and what it sends decoded again with the callsign; the Reporter is a stand-in.

### Step 6: APRS (built 2026-12-31, version 0.14.0; not yet tried on the radio)

- Core got what was the Windows window's: `AprsRigLink` (which receiver, keying, sound),
  `AprsTexts`, the rule for which messages are listed (`AprsMessaging.Received`) and the APRS
  tags in the frequency boxes (`VfoBox`). The sender now **opens the sound first and keys only
  once it is open**, in the Windows app too.
- **Modes → APRS**: Stations (S.LIST), Messages (M.LIST), Map, Beacon Now. S.LIST and M.LIST on
  the MENU's FM page open the lists too. Settings → **APRS** applies at once.
- Decoding runs in the background once Settings → APRS → Decode APRS is on and MAIN or SUB is on
  the APRS frequency; no window has to be open. It is off at first, and so is transmitting.
- One transmission at a time, as in steps 4 and 5. Enable Transmit off, Disconnect, a lost link
  and closing the app stop a packet. **A message that isn't acknowledged yet, and the beacon at
  an interval, go on by themselves** once the radio is connected and Enable Transmit is on again.
- **Map** (`MapView`, `OsmTiles`): drawn by the app from openstreetmap.org's tiles; no browser.
  Tiles are asked for only while the map is open, two at a time, say "FTX1Remote-Linux/version"
  as the program, and are kept for a week or longer in `~/.cache/ftx1-remote/tiles` (at most
  100 MB). The tile server sees which area is looked at. Without the internet the stations
  still show, on kept tiles or on gray.
- Tests: `AprsTests` (packets in the fake radio's sound, what is sent decoded again, the map
  with painted tiles, the tile store against a stand-in server) and `AprsRigLinkTests`. No test
  asks a map server or keys a radio.

## Hub mode design (approved by the user 2026-12-30; built after phase 5)

A third choice in Settings → Connection, after Remote and Local: **Hub**. The Linux and
Windows apps connect to `ftx1-hub`, the Windows app or a Mac on port 8765, as the iPad does.

**What it is for.** Remote already reaches `ftx1-hub`, with better sound and everything the
app can do. Hub is for a radio whose computer runs the *Mac or Windows app*, for sharing
one radio with an iPad under one Enable Transmit, and where only 8765 is open.

| | Remote | Hub |
|---|---|---|
| Works with | rigctld and the Pi's services | `ftx1-hub`, the Windows app, a Mac |
| Sound | full, MAIN and SUB | up to 4 kHz |
| Enable Transmit | this app's own | the hub's, shared by everyone on it |
| APRS | decoded here | the hub's lists |
| Profiles | yes | no: the hub protocol doesn't carry them |
| CW key | yes | with `ftx1-hub` and the Windows app in Remote mode; not a Mac, nor Windows in Local mode |

**How it is built**, in Core for both apps:
- **`HubClient`**: the WebSocket link. It reconnects by itself, keeps keys, audio and
  unkeys in order, and pairs requests with answers (menu reads, CW keyer).
- **`RigSession` gets two kinds of link.** With a hub it doesn't poll: the hub's state goes
  into the same `RigState` the windows draw from. Each control's method then sends the hub's
  command in place of the CAT one. No window needs a second version. The hub already turns
  every command into these same methods, so one test can send all of them there and back
  and compare: a control without a command can't slip through.
- **A value just set** stays on screen until the hub confirms it, for 1 s at most, so an
  older push can't make a slider jump back. The iPad doesn't do this.
- **Sound** is raised from 8 kHz into the usual chain. It is held 0.6 s before it is played, as
  on the Mac, because it arrives in bursts. The hub does the MAIN/SUB swap, so the speaker
  button sets the hub's.

**Transmit**
- PTT, TUNE and MOX go through the hub's gate, and this app's License choice is checked
  too. The app unkeys only what it keyed itself, so an iPad's transmission isn't cut off.
- If the app dies or the network drops, the hub unkeys PTT and TUNE: at once when the
  connection closes, or after 1.5 s without sound. `ftx1-hub` and the Windows hub switch
  MOX off when no client is left; with another client still connected, or a Mac as the
  hub, MOX stays on.
- The CW key uses the hub's `/cw-key`, as the Mac does.

**Two small additions to the protocol**, both optional, so older apps and hubs go on working:
- *Why a command was refused.* Today the hub only logs it: an iPad's PTT press just does
  nothing.
- *Whether the radio answers the hub.* Today a switched-off radio looks connected.

The C# hub sends both and the Linux and Windows apps show them. The iPad and Mac apps
would need their own small change later, on the Mac.

**Not in it**: APRS transmit (it moves the TX side; the Mac doesn't either), Profiles, and
the Windows app being a hub for others while it is a client itself.

**Steps**, each with all tests, and tried by the user before the next is relied on:
1. `HubClient`, the session's second link and receive sound, in Core; the Linux app shows
   and controls the radio. Nothing transmits.
2. The rest without transmitting: MENU grid, filters, memory list and scan, Deep Settings.
   The two additions, and three lamp values (NAR, the VHF and UHF preamp) that the Mac hub
   sends and the C# hub leaves out.
3. Transmit in the Linux app: Enable Transmit, PTT, TUNE, MOX, CW key. Dummy load.
4. The Windows app: the mode in Settings, all of the above, and its FT8, CW, RTTY/PSK,
   FreeDV, SDR and Integrated View windows on the hub's sound and state; the Windows
   recordings must still match. Dummy load for its senders.

**Tests**: the real windows against the real `HubHost` in the same process, itself on the
stand-in radio, and the wire fixtures the Swift apps made. A Mac as hub can only be tried by
the user.

**Decided by the user 2026-12-30:** phase 5 first; both protocol additions; Windows as the
last step.

### Hub step 1: the link, the main window, receive sound (built 2026-12-31, version 0.15.0; tested by the user 2027-01-01)

- **Core**: `HubClient` (the WebSocket, `Services/Hub/`), `RigSession.Hub.cs` (the second link:
  `Hub` beside `Client`; every receive-side method sends the hub's command instead),
  `RigStateWireMapper.Apply` (the hub's state into `RigState`), `RigConnection.StartHub`,
  `HubAudioSource` (8 kHz into the usual 44.1 kHz blocks). `MonoResampler` is the hub encoder's
  resampler, now used in both directions.
- A value set here is shown at once and held against the hub's older states for 1 s. Steps of
  tuning go out at most every 100 ms, since the hub takes each one to the radio.
- What a dropped connection hadn't sent is forgotten, not sent later.
- **Quick split** sends SPLIT, and the TX frequency only once the hub says SPLIT is on.
- **Sound** is held 0.6 s before it plays (`IAudioSource.HoldSeconds`). The speaker button sets
  the hub's swap and leaves this app's own saved one alone.
- **Linux app**: Settings → Connection → Hub, with the same host field as Remote. The boxes,
  meters, band, power, V/M, SPLIT, swap, status lamps, scope and the receiving half of Modes
  work. New messages say when no hub answers or when it refuses this computer.
- **Off until step 2**: MENU, FILTER, Scan, memory list, Deep Settings, APRS lists. **Until
  step 3**: everything that transmits; PTT says so. Profiles never work through a hub.
- Tests: `HubClientTests` (every receive command to the fake radio and back, both sides
  compared; the Swift apps' state fixtures; drops and refusals; sound) and `HubModeTests` (the
  window on the real `HubRunner`).

### Hub step 2: the rest without transmitting (built 2026-12-31, Linux app 0.16.0 and hub 0.5.0; tested by the user 2027-01-01)

- **MENU and FILTER**: `RigMenuControls`/`RigFilterControls` have a `HubSend` beside their
  client. `SendAsync` takes the hub's command as a required argument, so a new control doesn't
  compile without one. What a control changes in `RigState` is worked out by comparing the
  state before and after, and held 1 s like the rest. The other side's filter is blank until
  the hub has read it. MOX on, ANT TUNE: still step 3.
- **The hub now reads every MENU page while a client is connected** (CW first, then FM, SSB).
  It used to read only the page its own window showed, and `ftx1-hub`, which has no window,
  only ever the SSB page, so an iPad's CW and FM pages mostly showed "—".
- **Memory list, scan, Deep Settings, APRS lists** are the hub's. Its lists are shown in place
  of this app's own, which are neither changed nor saved over (`ShowHubs` in both stores).
  Refresh asks the hub to read; that can't be stopped from here. No APRS is decoded or sent.
- **Why a command was refused**: `{"type":"command_refused","cmd":…,"reason":…,"code":…}` to the
  client that sent it, alone. `code` is `not_connected` or `transmit_locked`, which clients put
  in their own words; everything else is the hub's text. What the session or its controls say
  while a command runs counts too, such as a scan that can't start. The value goes back at once.
- **Whether the radio answers**: `radioAnswers` in the state. False shows the usual orange dot
  and dimmed boxes, with its own advice.
- `mainNarrowEnabled`, `vhfPreampEnabled`, `uhfPreampEnabled` are sent now, as the Mac does.
- **Needs hub 0.5.0** for the CW and FM pages, the reasons and the silent radio. With an older
  hub, or a Mac's, everything else works.
- The iPad and Mac apps ignore both additions (read in their code, not tried).

### Hub step 3: transmit in the Linux app (built 2027-01-01, version 0.17.0; tested by the user the same day, tests 13i–21)

- **Enable Transmit** is the hub's own, the same one the iPad's lock switches, so it applies to
  everyone on the hub (the button's hint says so). This app's own is separate, still off at
  every start, and back on the button after Disconnect.
- **PTT, TUNE, MOX, ANT TUNE**, and the RTTY/PSK and FreeDV senders go through `RigSession`'s
  usual methods, so their rules are unchanged. `_hubKeyed` marks what this app keyed: it sends
  sound and unkeys only then, and refuses to key over another client's transmission.
- **It ends here too** when anyone switches the hub's Enable Transmit off, when the hub refuses
  the key, when this app's License choice forbids it, and when the connection drops. Nothing
  starts again by itself. A MOX switched on here is switched off on Disconnect and, if the
  connection had dropped, once it is back.
- **Sound** follows the key command on the same connection, so none of it can arrive first. TUNE
  sends silence, so the hub unkeys within 1.5 s if the app hangs.
- **CW** uses the hub's keyer requests (`IRigCwKeyer`, the radio's own keyer or the hub's). A Mac
  hub lends its keyer to one sender at a time; the window then says who has it.
- **CW Key**: `CwKeyLink.cs` holds both ways to `ftx1-cwkey`, straight to it or through the hub's
  `/cw-key`.
- **Known limits**: if the connection drops during TUNE, the radio is unkeyed but stays in CW at
  15 W. A Mac as the hub gives no reasons for refusing and takes no CW key. APRS doesn't
  transmit through a hub.
- **Fixed on the way** (in the Linux app since 0.14.0): closing the window in the middle of an
  APRS packet could drop the unkey that was still waiting its turn. It failed 3 times in 4 on the
  Pi. In Remote mode `ftx1-txaudio` would have unkeyed by itself. The session now remembers that
  it may have the radio keyed until an unkey is answered (`_mayBeKeyed`), and closing waits for it.
- **The hub is unchanged** (0.5.0).

### Hub step 4: the Windows app (built 2027-01-01; only the stand-in radio keyed so far)

- **Settings → Connection → Hub**, with the hub's computer in its own setting. `RigConnection`
  keeps the link, as in the Linux app, and `MainWindow.HubClient.cs` is what the window shows of
  it. Remote and Local still connect as they did: the recordings match.
- **The same through the hub as in the Linux app**: controls, MENU grid, filters, memory list,
  Deep Settings, both receivers' sound, PTT, TUNE, CW, RTTY/PSK, FreeDV, FT8/FT4, CW Key, APRS
  lists. Also its SDR window and Integrated View, which follow and tune the radio through the
  session.
- **Not through the hub**: sending APRS, and Profiles; both say so.
- **This app isn't a hub for the iPad** while it is a client itself (Settings → Mobile says so);
  the iPad connects to the same hub instead.
- **Enable Transmit** shows and switches the hub's; this app's own is kept and comes back after
  Disconnect.
- **Closing** waits up to 1.5 s for the unkey to go out.
- **Checked** by working the real window against the real hub on the stand-in radio
  (`WindowsHubModeRun`, UI Automation): no hub, connecting, the lock both ways, TUNE for longer
  than the hub's silence limit, the hub gone and back, the radio silent and back, closing while
  keyed, opening every window, RTTY with its sound, Disconnect. Settings seen in all five
  languages.
- **Not checked there**: PTT with a microphone, CW and FreeDV sending, a CW key, tuning from the
  SDR windows, how it sounds.
- **Fixed on the way**: the Audio and Enable Transmit switches said "start time" instead of "on"
  in German, Spanish, French and Italian.

## Phase 6 design: the SDR windows (approved by the user 2027-01-01)

The Windows app's SDR window and Integrated View in the Linux app: the user's KiwiSDR and
RTL-SDR, public KiwiSDRs, and WebSDR and OpenWebRX pages, following and tuning the radio in
Remote, Local and Hub mode.

**Measured first (2027-01-01)**
- *RTL-SDR on the Pi 4*, signal processing alone, as part of one core: SSB 6%, FM 5%,
  broadcast FM 11%; the waterfall's spectrum 8% on the full width and 22% zoomed in. So at
  most about a third of a core, plus drawing.
- *Web pages*: Avalonia's own web view (`Avalonia.Controls.WebView` 12.1.2, MIT) on the
  system's WebKitGTK. On this PC and on the Pi's desktop a local test page opened inside a
  window, answered our scripts and sent messages back; the picture was checked on the Pi
  only. It takes about 260 MB more memory on the Pi. **A page's sound stays off** until it
  is clicked or a script starts it; the script was tried on the Pi, and worked. No real SDR
  page has been tried yet.

**What there is.** In Core and tested on Linux and the Pi: the Kiwi and RTL-SDR connections,
waterfall data, passband, rig link, the calculations behind the scope and 3D view, DX
cluster, DX labels, band plans, and the decoders' SDR source. Still in the Windows app:
`LocalSdrModel` (1,737 lines, what the native window does), its player, the station
directory, and the web window's `WebSdrFollowModel` and `SdrPageBridge`. They hang on Windows'
timers, settings, password store, sound and browser. They move to Core behind interfaces, as
the modes' receivers did in phase 5, and Windows is rewired to them. The views are written anew.

**The SDR window** (an **SDR** button in the main window's top row)
- *Native view*, as on Windows: flat waterfall, scope and 3D; band bar; click, drag and wheel
  tuning; passband; S-meter; Follow, Tune rig, Follow width, MAIN/SUB/Auto; Mute on TX; the
  receiver controls; Record; DX labels and cluster spots.
- *Favorites and Stations*: the KiwiSDR list, and its map on the app's own map (APRS has one).
- *Web pages*: WebSDR, OpenWebRX, and a Kiwi's own page if preferred.
- The decoders (CW, RTTY/PSK, FT8/FT4, FreeDV) get **SDR** as a source.
- Settings gains **SDR**: the Kiwi's address and password (in a file only the user can read,
  like the hotspot's), the RTL-SDR's address and correction, the DX cluster.
- The SDR's sound is mixed into the app's one output, as recordings are, and mutes the
  receiver it follows while it is heard. Nothing connects by itself; closing disconnects.
- In Hub mode the SDR is still reached from this computer directly, not through the hub.

**Integrated View** (receive on the SDR, transmit on the radio) uses the same view, and the
PTT, TUNE and gate the main window has.

**Recommended limits**
- *Web pages are optional.* WebKitGTK is a "recommended" package: apt normally installs it,
  but the app runs without it and then says what to install. The native view never needs it.
- *Web pages don't feed the decoders, and have no Record.* On Windows that takes a capture of
  the browser's sound and its downloads; neither comes with this web view. Every KiwiSDR
  and the RTL-SDR can do both natively.
- *3D view on the Pi*: measured before it is built. If everything together takes more than 40%
  of a core, it gets fewer rows a second there.
- *The WebSDR directory* (websdr.org) opens as a page inside the window; the app never reads
  its list, as agreed for the other apps.

**Steps**, each with all tests, pictures in five languages, and a package:
1. `LocalSdrModel` and its player in Core; the SDR window with the flat waterfall, sound,
   tuning, S-meter, Follow and Tune rig, for the Kiwi; Settings → SDR. On Windows the user
   opens the SDR window once, since its model moves.
2. RTL-SDR, band bar, receiver controls, passband, labels and spots, Record, and the decoders'
   SDR source with the Reporters.
3. Scope and 3D view; Favorites, station list and map.
4. Web pages. A real page of each kind first, with its sound.
5. Integrated View. Dummy load.

**Tests.** The real window against a stand-in Kiwi and a stand-in `rtl_tcp` in the same
process, checking what each was sent, and against the stand-in radio for the rig link. Public
receivers have few places, so nothing automated connects to one.

### Step 1: the SDR window with the KiwiSDR (built 2027-01-01, version 0.18.0; not yet tried with a real Kiwi)

- **Core** (`Services/Kiwi/`): `LocalSdrModel` from the Windows app. What belongs to an app
  comes in through `LocalSdrOptions`: settings and how to save them, the player (`ISdrPlayer`),
  the password, the callsign, the transmit hold. Also `LocalSdrData` (the settings, in the same
  JSON as before), `KiwiPlayQueue` (the sound waiting to be played), `SdrTexts`, and
  `OneShotTimer` in place of WinUI's timer. Windows' `KiwiAudioPlayer` is now only its output.
- **Linux app**: the **SDR** button opens `SdrWindow` (`MainWindow.Sdr.cs`): Connect, flat
  waterfall (`Controls/KiwiWaterfall.cs`: click, drag, wheel, the passband and its edges),
  zoom, volume and Mute, S-meter, frequency, steps and modes, Follow with Auto/MAIN/SUB, Follow
  width, Tune rig, Mute on TX. Dragging the passband was planned for step 2; it came with
  the waterfall.
- **Sound**: one more input of the app's mix (`RigAudio.StartSdr`), so it plays without the
  radio connected too. While it is heard the receiver it follows is silent, whatever that
  one's own Mute says, and comes back when the SDR is muted, disconnected or closed.
- **Settings → SDR**: address and password (`~/.config/ftx1-remote/kiwi-password`, readable by
  the user only).
- **Tests**: `SdrTests` on `StandInKiwi`, which plays a tone and sends rows with one carrier;
  `LocalSdrTests` for what both apps share.
- **Results**: Linux app 212 passed and 1 skipped on WSL; shared tests 1,087 on WSL, Windows and
  the Pi; on Windows also the recordings and the Hub mode run with the real app. Its SDR window
  was compiled but not opened.
- **On the Pi 4**, the whole app with a stand-in Kiwi: 25–39% of a core at 1000×680, 36%
  filling the screen, once .NET has finished compiling; over 100% for the first seconds after
  connecting. Measured without the radio connected.

### Step 2: RTL-SDR, band bar, labels, spots, Record, decoders (built 2027-01-01, version 0.19.0; not yet tried with a real SDR)

- **RTL-SDR**: Settings → SDR takes an `rtl_tcp` address and its frequency correction. With a
  Kiwi set up too, the SDR window has a picker; changing it while connected moves over at once.
  WFM only there.
- **Band bar**: what it shows is worked out in Core now (`KiwiBandBarLayout`) and drawn by each
  app; Windows' `KiwiBandBar` draws from it too.
- **DX Labels and Spots** (`Controls/SdrStrips.cs`): a click tunes, a right click shows what is
  known. The labels are the Kiwi's own; the spots come from the DX cluster in Settings → SDR,
  logged in to with the station's callsign only while Spots is on. Spots is off in each new
  window.
- **Receiver** (`SdrReceiverPanel`): AGC, noise blanker and filter of a Kiwi; gain, correction
  and FM squelch of an RTL-SDR.
- **Record** writes what the SDR sends, before volume and Mute, into the same Recordings.
- **Decoders**: CW, RTTY/PSK, FT8/FT4 and FreeDV have a third source, SDR, and say why nothing
  comes. They hear it muted, and without the radio. Only the user's own Kiwi's stations go to
  PSK Reporter and FreeDV Reporter: a public one isn't at this station. The user's own RTL-SDR
  counts as public there, as in the Windows app.
- **Pause waterfall on TX** is one setting, shown in the SDR window and in Settings.
- **Small windows**: the picture keeps at least 100 points; what doesn't fit below it scrolls.
- **Tests**: `StandInRtl` (one FM station) and `StandInCluster` (a DX cluster node) beside
  `StandInKiwi`, all in the test's own process; `KiwiBandBarLayoutTests` for both apps.
- **Results**: Linux app 219 passed and 1 skipped on WSL, 220 on the Pi; shared tests 1,090 on
  WSL, Windows and the Pi; on Windows also the recordings and the Hub mode run with the real
  app. Windows' SDR window was compiled but not opened, though its band bar's code changed.
- **On the Pi 4**, the whole app with stand-in SDRs: filling the screen, 28% of a core with
  the Kiwi and 43% with the RTL-SDR (41% at 1000×740), once .NET has finished compiling; about
  120% in the first seconds. Measured without the radio connected and with no sound output.

### Step 3: scope, 3D view, Favorites, station list and map (built 2027-01-01, version 0.20.0; not yet tried with a real SDR)

- **Pictures**: flat, scope, scope + flat, 3D, 3D + flat, chosen under them (3D + flat at first,
  as on Windows), with a divider to drag between two. All of them take the same mouse: click,
  drag, scroll, the passband's edges, and in the 3D view a click on a trace far back is on that
  signal. The scope goes on while the radio transmits; the others stand still. **3D…** has the
  depth, tilt, height and perspective.
- **The 3D view is held to a sixteenth of a core** (`SdrPanadapter.Share`), at most 1024 points
  wide: after each picture it rests fifteen times as long as that one took, so a slow computer
  shows fewer of them rather than falling behind.
- **Favorites**: the user's own receivers first, then the saved stations, and Manage Favorites…
  (names and order). The picker of step 2 is gone. An address can be typed too; the star saves it.
- **Nothing connects by being chosen**, only by Connect: public receivers have few places. Only
  from one own receiver to the other it still moves over at once. The saved Kiwi password goes
  only to the user's own Kiwi.
- **Stations…**: the public KiwiSDRs as a list (search, covers the radio's frequency, hide full,
  favorites only, sorted by any column) or on the map, where close ones share a circle that a
  click opens. Fetched only when that window opens and the kept list is over 30 minutes old, or
  by Refresh.
- **Not in the list**: KiwiSDRs behind a converter (above 30 MHz), which only their own web page
  can tune (step 4).
- **Shared code**: `KiwiSdrDirectory`, `SdrFavorites` and `KiwiStationList` are Core's, and the
  Windows app's SDR window uses them too.
- **Tests**: `StandInDirectory` for the station list and painted map tiles; no test asks the real
  list, map, a KiwiSDR or an RTL-SDR.
- **Results**: Linux app 224 passed and 1 skipped on WSL, 225 on the Pi; shared tests 1,095 on
  WSL, Windows and the Pi; on Windows also the recordings and the Hub mode run with the real app.
  After that the 3D view's share and the scope's line were changed, and only the SDR window's 22
  tests were run again (WSL and Pi). Windows' Stations and Favorites were compiled but not opened.
- **On the Pi 4**, filling the screen, with stand-in SDRs, no radio and no sound output, once
  .NET has finished compiling (after about 40 seconds): Kiwi flat 24% of a core (0.19.0
  measured the same way: 32%), scope + flat 36–39%, 3D + flat 34–37%; RTL-SDR 3D + flat 52%,
  over the 40% aimed for, much of it working out the signal from the dongle's raw samples. The
  3D view shows about six pictures a second there.

### Step 4: web pages (built 2027-01-01, version 0.21.0; not yet tried by the user)

- **A real page of each kind first**: a KiwiSDR, a WebSDR and an OpenWebRX, for some seconds
  each on this PC. Without a click they stay silent; the script that does what the page's own
  start button does works on all three. Tuning (WebSDR, OpenWebRX), reading and Mute work too,
  through the app's own code.
- **The web view** (`Controls/SdrPage.cs`, `Avalonia.Controls.WebView` over WebKitGTK) has
  three traits the code works around: it calls a page loaded, and successfully so, before its
  scripts have run and even when nobody answered, so the page itself is asked; taken out of a
  living window it ends the whole program, so once made it stays, hidden; an error page of a web
  server isn't told from a receiver's.
- **The SDR window** shows a WebSDR or OpenWebRX as its page, with Mute, Follow rig, Tune rig
  and Mute on TX under it (their own settings, not the native view's). A KiwiSDR has a **Native /
  Web page** choice, native at first. An address nothing is known about opens as a page and, if
  that turns out to be a KiwiSDR, goes over to the native view. A page follows and tunes MAIN.
- **Limits**, as designed: no Record, and the decoders don't hear a page. Its sound goes to
  the computer's default output, not the one chosen in Settings, and has no volume control here.
- **Stations…** has a **WebSDR** side: websdr.org as the page it is. Clicking a station there is
  the choice; the app doesn't read its list. With web pages available the KiwiSDR list has those
  behind a converter too.
- **Never into the radio**: on the computer the radio is plugged into, the system's default output
  can be the radio's own USB audio, its transmit input. On `raspberrypi` it is. So there a page
  opens only when the sound server says the default is another device, which is asked again every
  3 seconds while it plays; otherwise the window says what to change, and nothing opens.
- **Without WebKitGTK** (`Recommends: libwebkit2gtk-4.1-0`) the window names the package, and
  everything native works as before.
- **Shared code**: `WebSdrFollowModel`, `SdrPageBridge` and `WebSdrOrg` are Core's. What belongs to
  an app comes in through `IWebSdrSettings` and the bridge's `Script`; the Windows app is rewired.
- **Tests**: `WebSdrFollowTests` (the first for this model, for both apps) and the window's, on
  `StandInPage`, which answers the page scripts; the real web view was run by hand against
  local pages. No test opens a real receiver or websdr.org.
- **Results**: Linux app 229 passed and 1 skipped on WSL; shared tests 1,103 on WSL, Windows and the
  Pi; on Windows also the recordings and the Hub mode run with the real app. The Pi's full run, before
  the radio's sound check was added, passed 227 of 229; the two that failed were tests that acted at an
  instant they couldn't count on (FreeDV Reporter, an APRS message sent again). Both were corrected, and
  the 79 tests of every changed class then passed there. Windows' web pages were compiled but not opened.
- **On the Pi 4**, a local page with silent sound in the app's window: about 175 MB more memory and,
  after a minute, about 9% of a core for app and page together. A real receiver's page draws a
  waterfall and will take more; not measured. No WebKit process is left after closing.

### Step 5: Integrated View (built 2027-01-01, version 0.22.0; only the stand-in radio keyed so far)

- **Shared**: what the view does moved from the Windows window to Core's `IntegratedModel`:
  which receiver is used and when a band change moves to the other, Locked/Offset/Free, the offset,
  moving TX in Free, and why it is refused. Both apps' windows only show it and pass on clicks.
- **The window** (`IntegratedWindow`): the SDR window's native view, taken out of it as
  `SdrPanel`, with the link and MAIN's filter under it; on the right the transmit meter, band, mode,
  TUNE, RF POWER and the radio's settings for the mode it transmits in, which scroll, and Enable
  Transmit and PTT, which don't. It has no MAIN/SUB choice: the link moves MAIN.
- **The TX line** is on the waterfall, the scope and the 3D view, dashed while receiving. In Offset
  and Free it can be dragged, and Shift-click puts TX there. Alt-click, as on Windows, works too, but
  many Linux desktops keep it for moving windows.
- **PTT** is the main window's, with its microphone, gate and unkeying. New is that it knows which
  window pressed: one window losing the keyboard doesn't end the other's press. The space bar is
  PTT except in a text field. From here nothing is keyed over a transmission already running at the
  radio, as the release would end that one too.
- **One native session at a time** with the SDR window. Each of the two and the web page now
  holds the radio's sound silent for itself, so closing one doesn't bring it back under another.
- **Tests**: `IntegratedModelTests` (both apps) and the window's `IntegratedTests`, with the stand-in
  Kiwi, RTL-SDR and radio: link modes, dragging, PTT by mouse and space bar with each way of losing
  it, the lock, closing while keyed, taking turns, the band change, five languages at the smallest size.
- **Results**: Linux app 244 passed and 1 skipped on WSL; shared tests 1,109 on WSL, Windows
  and the Pi; the Hub mode run with the real Windows app 7 of 7. The recordings check failed on its
  first run, its message lost, and passed on the next three. The Pi's full run passed 238 of 243; the five were one
  test's language cases, which clicked before the window was drawn again. That and a second test
  that was too heavy for the Pi were corrected and then passed there. Windows' Integrated View was
  compiled but not opened.
- **On the Pi 4**, release build, maximized with 3D + flat and no radio connected: about 34% of a core,
  the same as the SDR window. With a radio connected it will take somewhat more; not measured.

## Phase 7 design: the release (approved by the user 2027-01-02)

`ftx1-remote` and `ftx1-hub` as public downloads beside the Mac and Windows apps, for x64 and
arm64, with a way to learn about updates, and docs for people who have only the download.

**Checked first (2027-01-02)**
- *The packages promise too much.* They claim Ubuntu 22.04 and Debian 12 (the hub: Debian 12),
  but `rigctld` and FreeDV's `ftx1rade.so` were built on a newer system and need glibc 2.38.
  Ubuntu 22.04 has 2.35, Debian 12 and the Raspberry Pi OS based on it 2.36. There the package
  installs, and then Local mode, FreeDV and the whole hub don't work. Debian 13 and Ubuntu
  24.04, all we have tested on, are fine. Everything else in the packages needs 2.28 or less.
- *`main` has 18 commits this branch lacks* (the iPad's new windows, 2026-12-30 and 31), and this
  branch 40 that `main` lacks. A trial merge conflicts only in `docs/localization-review.md`.
- *Releases so far*: one a version (`v0.17`) with the Mac's and Windows' files, Hamlib's and
  libusb's source and `build-rigctld.sh`. Windows looks there for a newer version and shows
  the page; the Mac installs its updates itself.

**Recommendations**
1. *One release, one number.* The next one, `v0.18`, carries the Mac, Windows and Linux files,
   and app and hub both become 0.18. Our test packages (0.22.0, hub 0.5.0) were never public;
   only a computer with a test version of the app needs `--allow-downgrades`, once.
2. *`linux-port` goes into `main` before the release.* `main` comes into this branch first, and
   everything is tested here; `swift test` and the three Apple apps are built on the Mac.
   The Mac and Windows apps changed much on this branch (Hub mode, the shared core), so 0.18
   is a big release for them too.
3. *Both programs are built against Ubuntu 22.04's C library*, in a throwaway copy of that
   system that needs no administrator rights. Then the claim holds. The build stops if any
   file needs more than the package says.
4. *Updates: tell, don't install*, as on Windows. Settings → About shows the version and checks
   GitHub at start (can be turned off); a newer release with a package for this kind of
   computer shows its notes, the download page and the command to install it. The checker
   moves to Core and Windows is rewired to it. The hub has no screen: its README says how to
   update. An apt repository, which would bring updates with the system's own, needs a
   signing key that you keep safe for years. It can come later without changing any of this.
5. *Looks*, which phase 4 left for now: the color themes (Glossy Black, Dusty Rose, Icy Mint),
   digit fonts and colors, the digital S-meter and the custom license table. The themes'
   definitions are in Core already, and license files move between all three apps.
6. *Linux is called "beta"* in the notes and on the website for its first release, as its
   transmit modes have been on the air least.

**Each release carries** the four `.deb` files, and, as now, Hamlib's source (the same 4.7.2 as
on the Mac), now with `build-rigctld-linux.sh` too. `Scripts/release-linux.sh` builds the
packages, checks them (versions, licenses, C library, rigctld's version and the FTX-1 in its
list, a start of each program), and prints checksums and the files to upload. It uploads
nothing; you publish the release, as before.

**Docs**: the README and the website (Linux beside Mac and Windows, with pictures), and the two
package READMEs: a Pi from nothing to an iPad connected, and the desktop app in Remote, Local
and Hub mode. The website's change is pushed to `main` only once the release is up.

**Steps**, each with all tests and a package:
1. `main` into `linux-port`; the builds for older systems. Checked by starting rigctld, the
   FreeDV library, the hub and the app inside Ubuntu 22.04 and Debian 12.
2. Looks. Pictures in five languages.
3. Settings → About and the update check. On Windows you open Settings → About once.
4. `release-linux.sh` and the docs.
5. A release candidate: installed from nothing and over a test version, on Debian 12 and 13 and
   Ubuntu 22.04 and 24.04; your laptop and `raspberrypi`. Then into `main`, and you publish.

**Before step 5, from you**: the open tests that transmit (dummy load) and those with a real SDR
in `docs/linux-phase4-tests.md`, and a look at the Windows app. What hasn't been tried by then is
named as untested in the notes.

**Not in this phase**: an apt repository, Flatpak, AppImage and RPM, 32-bit Pis, updates that
install themselves, APRS transmit and Profiles through a hub.

### Step 1: `main` merged, packages for older systems (built 2027-01-02, app 0.22.1 and hub 0.5.1)

- `main` (to `d9eea8a`) is merged into `linux-port`: Swift, docs and the Mac's build script only, no
  .NET, Pi or native source. **Not built here**: the Apple apps and `swift test` need the Mac.
- **`Scripts/in-old-linux.sh <command>`** runs a build inside Ubuntu 22.04 (glibc 2.35), unpacked
  into `~/.cache/ftx1-old-linux` and entered with bubblewrap, without administrator rights. `rigctld`,
  `ft8lib.so` and `ftx1rade.so` for the packages are built with it, arm64 on `raspberrypi`:
  `Scripts/in-old-linux.sh Scripts/build-rigctld-linux.sh releases/hamlib-4.7.2.tar.gz` and
  `Scripts/in-old-linux.sh Scripts/build-native-linux.sh`.
- **`Scripts/check-glibc.sh`** stops both package builds if a file needs more than the 2.35 they
  declare. It refuses the old libraries.
- **Hub install fixed**: `postinst` copied the example settings from `/usr/share/doc`, which
  slimmed-down systems leave out, and failed there. They are in `/usr/lib/ftx1-hub` now.
- **Clean installs** with apt, then rigctld, both libraries, the hub and the app's window (on a
  virtual screen, no radio, no sound): all work on Ubuntu
  22.04 and 24.04 and Debian 12 and 13 for x64, and on Ubuntu 22.04 and Debian 12 for arm64. The
  web pages' WebKitGTK wasn't installed there.
- Tests: Linux app 244 on WSL; shared 1,109 on WSL and on Windows, whose app builds; on the Pi the
  FT8 and FreeDV ones, as only those libraries changed.

### Step 2: looks (built 2027-01-02, app 0.23.0; not yet on the radio)

Settings → Appearance and Settings → License now offer what the Windows app has. All of it applies
at once, in every open window.

- **Themes** (`Appearance/Looks.cs`): Core's `ThemePresets` become a resource dictionary in the
  application under FluentTheme's own names (buttons, sliders, `SystemRegionBrush` for the window's
  background), plus `Vfo…` ones for the boxes. Auto, Default Light and Default Dark look as before.
  TX/RX tags, PTT, the meters, the status lamps and warnings aren't themed. Not themed either: the
  grey secondary text.
- **VFO digits**: Inter (as before), Monospace or 7-segment (DSEG7 Classic, in the package with its
  license), or the theme's; and the eight colors. Each digit keeps its place, so the wheel works
  the same in all three. The SDR window and Integrated View use them too.
- **S-meter**: lighted, unlighted or digital (`Controls/DigitalMeter.cs`), equally large.
- **License → Custom** (`LicenseForm.cs`): the table, a preset copied into it, JSON import and export
  in the format the Mac and Windows use. A preset's table is shown as well. An entry that isn't a
  frequency is refused and the last good one stays in force; an empty table blocks every transmission.
- **Settings file**: the theme is `ThemeName`. An older version's `Theme` is read once and no longer
  written: an older app would refuse a theme's name there, and with it the whole file.
- **Core** got what Windows had for itself: `Models/Appearance.cs` (the colors, the meter styles)
  and `Models/PrivilegeText.cs` (the table's text and its checks); Windows uses them.
- Not taken over: Windows' "Button value color" for the MENU grid, which the design didn't ask for.
- **Tests**: Linux app 254 on WSL and on the Pi (`LooksTests` is new), shared 1,121 on WSL, Windows and
  the Pi. On the Pi one Integrated View test failed once by reading a frequency between two reads of
  one poll; the test now waits, and passed six times there. Clean installs on Ubuntu 22.04 and Debian
  12, x64. The Windows app builds; its Settings weren't opened.

## Mac app as a hub client (started 2026-12-29)

User request: the Mac app can connect to a hub. Settings → rigctld →
Connection: **Hub** (`RigctldSettings.ConnectionMode.hub`, host
`rigctld.hubHost`, port 8765), applied after a restart like Local/Remote.
The Mac then opens no rigctld link and runs no WebSocket server.

- The link is the iPad's `RigClientViewModel` (`playsAudio: false`);
  `HubService+HubClient.swift` puts its state, memory list and APRS lists
  where the rig's own would go (the lists aren't saved over the Mac's),
  sends commands to the hub, and reconnects after a failure.
- `HubAudioFeed` turns the hub's 8 kHz MAIN/SUB audio into 44.1 kHz blocks
  for the usual pipeline (speakers, scope, decoders). Nothing above 4 kHz,
  and no local APRS decoding (the hub's lists are shown).
- Step 1 was receive and control; step 2 (below) added transmit.
- **Tried 2026-12-29** (Debug build against `ftx1-hub` on `raspberrypi`):
  state, meters, lamps, MENU values, audio trace and filter spectrum, a
  filter-side command both ways, the memory list, disconnect, retry with no
  hub there. **Not tried**: listening, decoding in the FT8/CW/RTTY/FreeDV
  windows, Deep Settings, tuning, APRS lists, a Windows or Mac hub.
- **Step 2, transmit (2026-12-29)**: PTT and the space bar (Integrated
  View) key through the hub and send this Mac's microphone (Settings →
  Audio → Transmit microphone); CW sending uses the hub's keyer requests;
  RTTY/PSK and FreeDV audio goes as 0x02 frames; TUNE sends silence so the
  hub's watchdog doesn't unkey it. Keys, audio and unkeys are sent in
  order (`RigClientViewModel.sendInOrder`). Enable Transmit is the hub's
  own, toggled from the Mac's Settings. The Mac's License choice is checked
  too; it only ever unkeys what this Mac keyed. MOX is switched off on
  Disconnect, but **stays on if the Mac quits or the link drops**, as from
  an iPad.
- **Checked** against a stand-in hub with no radio: Enable Transmit, TUNE
  (key, silent frames, unkey), a CW line, and PTT keying nothing before the
  microphone is allowed. **Not tried**: anything on a real hub or rig,
  voice audio, RTTY/PSK, FreeDV, MOX. Transmit audio crosses the same
  uneven network as receive, so listen for gaps.
- **Still not there**: APRS transmit (it moves the TX side), the
  Profiles window and Settings → Mobile.

Receive audio arrives in bursts over a slow network (measured 2026-12-29:
28 gaps over 150 ms a minute, up to 518 ms, none lost), so as a hub client
the Mac's players hold 0.6 s, refill after running dry, and apply the
squelch to each buffer rather than to the output.

Also changed for every mode (Swift apps, not Windows): with the SQL slider
at its bottom the squelch is off, so static is heard.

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
- The Pi's audio stream (:8532) served one client until phase 3's step 3. A hub on the radio's own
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
`global.json`, `Apps/Windows`, `Apps/FTX1Remote.Core`, `Apps/FTX1Remote.Hub`, `Sources/CFT8Lib`,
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

Sound in WSL: PipeWire has no card there. `~/.config/pipewire/pipewire.conf.d/` needs
a `libpipewire-module-pulse-tunnel` sink to `unix:/mnt/wslg/PulseServer` (set up on the
user's PC 2026-12-29 as `wslg-speakers.conf`). WSLg's own PulseAudio can get stuck
(seen the same day: no sound, clients hang on opening). To restart only that, from WSL:
`wsl.exe --system -d Ubuntu -u root pkill -9 pulseaudio`, then
`systemctl --user restart pipewire`.
The Windows microphone, only while it runs: `pipewire -c wslg-mic.conf` (same folder's
parent, a `source` tunnel to the same server; not tried with a real microphone yet).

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
  `CwKeyingDriverTests.KeysWithTheKeyedTimingAfterThePlayoutDelay`, and again
  on 2026-12-28 after phase 2's step 1: keyed 144 ms after the press instead
  of 80 to 130. **Cause not found.** Both times other work ran on the PC, but
  35 runs of it alone, 27 of them under load, all passed. The test now says
  whether its own threads were late: look at that if it fails again, as a
  late keyer would matter for CW Key. The same run's `FileLogTests` failure was a
  real, small bug, fixed after step 2: a log line was lost when the full
  `app.log` couldn't be moved aside.
- After `HubHost` (2026-12-28): 861 of 861 on WSL, Windows and the Pi; 17 of 17
  recordings, from the Windows app and with no window.
- After phase 2's step 1 (2026-12-28): 865 tests pass on WSL and the Pi, and on
  Windows apart from the CW Key test above, which failed once; 17 of 17
  recordings, both ways.
- After phase 2's step 2 (2026-12-28): 894 of 894 on WSL, Windows and the Pi; 17 of 17
  recordings from the Windows app, `HubRunner` and the `ftx1-hub` program (WSL). An
  earlier run found the stop breaking off when a client dropped at the same
  moment (two audio stops at once); fixed, with a test.
- After the move to .NET 10 (2026-12-29; Core, the Windows app and the tests): 895
  of 895 on WSL and Windows, 17 of 17 recordings from the Windows app, `HubRunner`
  and `ftx1-hub`. Also checked on Windows: a published copy starts and closes, the
  HRD log reader on a made-up log (`Microsoft.Data.Sqlite` went to 10.0.16), and
  the neural CW decoder on synthesized CW. The Pi's suite
  too, 895 of 895. Not yet: the app run by the user on the radio.
  - A published app carries the .NET patch its SDK came with: 10.0.12 from the
    PC's SDK 10.0.401. The user updated it to 10.0.405 (.NET 10.0.16) the same day;
    rebuilt, 895 of 895 on Windows and 17 of 17 recordings from the app. Check for
    an SDK update before each release.
- **Not tested**: transmitting APRS, RTTY/PSK and FreeDV since the code moved to Core.
  On Linux: the neural CW decoder, audio devices, serial ports, real CW keying
  timing, and the radio.

`7e0c474` changed code the Windows app uses (`NativeDlls.cs`,
`CwKeyThread.cs`, `FreeDvReceiver.cs`). On Windows the behaviour should be the
same: it builds and the tests pass there (2026-12-28). The CW Key window connected to a
HaliKey MIDI and was armed and disarmed in the evening's run; the user has also
used the HaliKey on Windows before.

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
