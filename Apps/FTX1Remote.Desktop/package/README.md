# FTX1 Remote for Linux

Controls a Yaesu FTX-1 whose USB is connected to another computer (or this one):
a Raspberry Pi with the `ftx1-hub` package, for example.

## Install

    sudo apt install ./ftx1-remote_VERSION_ARCH.deb     # amd64: a PC, arm64: a Raspberry Pi

For Debian 12 and 13, Raspberry Pi OS and Ubuntu 22.04 or later. Start **FTX1 Remote**
from the applications menu, type the name or address of the radio's computer, Connect.

- With `ftx1-hub` there, first open its ports once: `sudo ftx1-hub-ports open`. They
  answer over Tailscale only, or on that computer itself (address `127.0.0.1`).
- PTT uses this computer's microphone. On the radio, MOD SOURCE has to be USB or AUTO.
- On the radio's own computer, choose an output device and a microphone in Settings: the
  system defaults could be the radio's own USB audio.
- **CW Key**: a HaliKey, or the Arduino interface. The Arduino needs you to be allowed to
  use serial ports: `sudo usermod -aG dialout $USER`, then log in again.
- Enable Transmit is off at every start.

Settings are in `~/.config/ftx1-remote`, the log in `~/.local/share/ftx1-remote`. Neither
is removed with the package.
