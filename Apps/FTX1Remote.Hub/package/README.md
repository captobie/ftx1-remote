# ftx1-hub

The hub for the FTX1 Remote iPad and iPhone apps, on a Raspberry Pi or a PC
with the FTX-1 on its USB: 64-bit Raspberry Pi OS, Debian 12 or 13, Ubuntu 22.04 or later.
No other PC or Mac has to run.

## Install

    sudo apt install ./ftx1-hub_VERSION_arm64.deb     # amd64 on a PC
    sudo nano /etc/ftx1-hub/hub.json        # set License, at least
    sudo systemctl restart ftx1-hub

In the app: **Desktop hub**, with this computer's name or address. It starts by
itself from then on. Transmit is locked after every start; the app's lock button
opens it.

## Day to day

    systemctl status 'ftx1-hub*'            # are all five running?
    journalctl -u 'ftx1-hub*' -f            # the log
    ftx1-hub --check                        # check the settings
    sudo systemctl stop ftx1-hub            # stop it; unkeys the radio first

An update is the same `apt install` with the newer file. `sudo apt remove
ftx1-hub` keeps the settings, `sudo apt purge ftx1-hub` deletes them too.

## What runs

- `ftx1-hub`: the hub, port 8765, for the home network and Tailscale.
- `ftx1-hub-rigctld`: Hamlib's rigctld, only while the radio's USB is plugged in.
- `ftx1-hub-audio`, `ftx1-hub-txaudio`: the radio's audio, both ways.
- `ftx1-hub-cwkey`: keys CW from the Windows and Mac apps' **CW Key** window, also
  only while the radio is plugged in.

The last four can be reached from this computer only, unless you open them (below).
If something else already uses port 4532, 8532, 8533 or 8534 here, stop that first.

## The Linux app, and Remote mode of the Windows and Mac apps

These use the radio directly, not through the hub. To let them, over Tailscale only:

    sudo ftx1-hub-ports open                # and "close" to undo it
    ftx1-hub-ports                          # which is it?

**These ports have no password and don't know the hub's transmit lock**: every device
that may reach this computer over your Tailscale network could then transmit. The
home network stays shut out. Opening or closing restarts the hub, so transmit is
locked again afterwards. An update keeps the setting.

## A HaliKey plugged into this computer

It keys the radio with no app open. In `/etc/ftx1-hub/hub.json` add
`"CwKey": "paddle"` (or `"straight"`; mind the comma before it), then
`sudo systemctl restart ftx1-hub`. Open the transmit lock in any app; it is locked
again after every restart. The radio has to be in CW, set as in the next section. Its own
sidetone is the one to listen to, and its keyer speed is used.

One key at a time: this one takes the radio at the first press and gives it back
after 5 s without one. While an app's **CW Key** is armed, this one does nothing.

## A CW key on another computer

In the Mac app: Hub mode with this computer's name, then **CW Key**. The hub's
transmit lock applies. Or, in the Windows or Mac app, open the ports (above) and
choose Remote mode with this computer's name, then **CW Key**. On the radio: CW SETTING → MODE CW → **PC KEYING**
to the line chosen in that window (RTS, unless you changed it), **RPTT SELECT** OFF.
