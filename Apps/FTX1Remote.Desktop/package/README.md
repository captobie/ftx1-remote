# FTX1 Remote for Linux

Controls a Yaesu FTX-1 on this computer's USB, or on another computer's: a Raspberry Pi
with the `ftx1-hub` package, for example.

## Install

    sudo apt install ./ftx1-remote_VERSION_ARCH.deb     # amd64: a PC, arm64: a Raspberry Pi

For Debian 12 and 13, Raspberry Pi OS and Ubuntu 22.04 or later. Start **FTX1 Remote**
from the applications menu.

**The radio on another computer** (Remote): type that computer's name or address, Connect.

- With `ftx1-hub` there, first open its ports once: `sudo ftx1-hub-ports open`. They
  answer over Tailscale only, or on that computer itself (address `127.0.0.1`).

**The radio on this computer's USB** (Local): choose that in Settings → Connection, then
Connect.

- You have to be allowed to use serial ports, once: `sudo usermod -aG dialout $USER`, then
  log out and in again.
- The app brings its own rigctld and runs it while connected, on port 4532 of this
  computer only: WSJT-X and others can use it there. One that is already running is used
  and left alone.
- If the app dies while transmitting, a small helper (`ftx1-rig-guard`) unkeys the radio.
- The CW key uses the radio's second USB port. Arming it can key the radio for an instant,
  as Linux raises the port's lines on opening it.
- With `ftx1-hub` on this computer, use Remote with the address `127.0.0.1` instead.

**Both**

- PTT uses this computer's microphone. On the radio, MOD SOURCE has to be USB or AUTO.
- On the radio's own computer, choose an output device and a microphone in Settings: the
  system defaults could be the radio's own USB audio.
- **CW Key**: a HaliKey, or the Arduino interface, which needs the permission for serial
  ports above.
- **Modes → CW** decodes CW from MAIN, SUB or a WAV file, while its window is open, and sends
  with the radio's own keyer. BK-IN has to be on. Sending overwrites the keyer memory chosen
  there (1 at first). If the app is killed, the radio finishes the line it has.
- **Modes → FT8** and **FT4** decode those from MAIN or SUB while their windows are open; both
  can be. They don't transmit. The computer's clock has to be right: to about a second for
  FT8, half a second for FT4. **Upload to PSK Reporter** (off at first) sends the callsigns
  heard, with yours and your grid square, to the public site pskreporter.info.
- **Modes → RTTY/PSK** decodes RTTY, BPSK31 and BPSK63 from MAIN, SUB or a WAV file: click a
  signal on the strip. TX sends what is typed while it is typed, on the same frequency; RX
  sends the rest and unkeys; Esc stops at once. The radio has to be in USB, LSB or DATA-U with
  MOD SOURCE on USB.
- **Modes → FreeDV** plays digital voice (RADE V1) from MAIN, SUB or a WAV file and lists the
  callsigns heard. TX, or the space bar held down, sends the microphone's voice, with your
  callsign at the end. LSB below 10 MHz, USB or DATA-U above, with MOD SOURCE on USB.
  **Report to FreeDV Reporter** (off at first) shows your callsign, grid square, frequency and
  what you hear on the public site qso.freedv.org while the window is open.
- **Modes → APRS** lists the stations and messages decoded on the APRS frequency, and shows the
  stations on a map. Turn it on in Settings → APRS; it then runs in the background. Beacons and
  messages have their own switch there. They show your callsign and position to everyone, on
  public maps too. The map's pictures come from openstreetmap.org, which sees the area you look
  at; they are kept in `~/.cache/ftx1-remote`.
- **SDR** plays your own KiwiSDR or RTL-SDR (Settings → SDR), a public KiwiSDR, or the web page of
  a WebSDR or OpenWebRX; it can follow the radio and tune it, and nothing connects until you press
  Connect. Web pages need the package `libwebkit2gtk-4.1-0`, which apt normally installs along.
  They play on the system's default output, and not at all while that is the radio's USB audio.
  The KiwiSDR list comes from rx.linkfanel.net and the
  WebSDRs' from websdr.org, each only when you open it. A KiwiSDR sees your callsign, if set.
- **Integrated** (there once Settings → SDR has a receiver of yours) receives on the SDR and
  transmits on the radio. Shift-click the waterfall or drag the red TX line to transmit beside
  what you hear. The space bar is PTT while that window has the keyboard.
- **Log QSO** adds to `~/.local/share/ftx1-remote/log.adi`, and to Wavelog if it is set up in
  Settings → Logbook.
- **Settings → License** limits transmitting to your license: a US class, an ITU region, or your own
  table. Settings → Appearance has themes, digits and S-meters to choose from.
- Enable Transmit is off at every start.

Settings are in `~/.config/ftx1-remote`, the log in `~/.local/share/ftx1-remote`. Neither
is removed with the package.

Map data © OpenStreetMap contributors, https://www.openstreetmap.org/copyright.
