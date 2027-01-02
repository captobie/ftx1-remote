# Radio checks for phases 4 and 5 of the Linux app

On `raspberrypi`'s desktop, with version 0.10.2
(`sudo apt install /tmp/ftx1-remote_0.10.2_arm64.deb`), Connection **Remote**, address
`127.0.0.1`. If something fails, note the number and what you saw; the log is in
`~/.local/share/ftx1-remote`.

**Passed so far** (reported by the user): 13g and 13h; 13i to 21 on a Linux laptop with version
0.17.0, 2027-01-01.

## Receiving: nothing here transmits

1. **MENU**: change a value on each of the three pages. The radio follows, and a change made
   at the radio shows up in the app.
2. **Lamps**: switch LOCK, NB and ATT at the radio. The lamps follow.
3. **HOME** goes to the frequency set in Settings.
4. **FILTER**: WIDTH, SHIFT, NOTCH, CONTOUR and N/W, once for MAIN and once for SUB.
5. **Clarifier**: RX CLAR on, move the offset, CLEAR.
6. **Mem List**: Refresh, search, pick a channel for MAIN and one for SUB.
7. **Scan** SUB, Skip, Stop. Afterwards TX is on the same side as before.
8. **Deep Settings** (FM page): compare a few values with the radio, change a harmless one
   and change it back. Give APRS BEACON TEXT a text with spaces.
9. **Profiles**: save one, change a few settings at the radio, Apply, Undo Last Apply.
10. **WPSD**: in Settings enter `100.75.175.9` and the admin password. A caller shows in the
    C4FM box; link a reflector, Parrot, unlink.
11. **SCOPE**: a signal is where it should be; the filter display shows it too.
12. **RECORD** a minute on the CW page, then PLAY it.
13. Sound, squelch, Mute, and the swap button.
13a. **Modes → CW**: tune MAIN to a CW signal; the text appears, about 3½ s behind with
    Neural. Try Classic, SUB, Rig Pitch, and Open Audio File with the recording of step 12.

13b. **Modes → FT8** on 14.074 USB: messages every 15 s, also with SUB. Then **FT4** on 14.080.
    Both windows open at once.
13c. **Upload to PSK Reporter** (needs callsign and grid in Settings → Station): after about 5
    minutes "sent" goes up; "View on PSK Reporter" shows the stations.
13d. **Modes → RTTY/PSK**: MAIN in USB or DATA-U on 14.070 (PSK31) or 14.080–14.090 (RTTY).
    Click a signal on the strip; its text appears. Try AFC off, Squelch, and SUB.

13e. **Modes → FreeDV** on 14.236 USB: when a station is received, its voice plays, MAIN's own
    sound stops, and its callsign appears after the over. **Report to FreeDV Reporter** lists
    you at qso.freedv.org; a double click on a station there tunes MAIN to it.
13f. Settings → APRS: Decode APRS on. SUB on 144.390 FM: its box says APRS, and the callsign for
    5 seconds after a packet. **Modes → APRS → Stations** and **Map** fill; the map's pictures
    load, dragging and the wheel work, a click on a station names it.

13g. Settings → Connection → **Hub**, host `raspberrypi`, Connect. The frequencies, modes and
    meters are the radio's, and the sound plays without gaps (muffled above 4 kHz). Tune with the
    wheel, change a mode, swap, and press the speaker button. With an iPad on the hub too, both
    show the same.
13h. Still on **Hub**, with hub 0.5.0 on `raspberrypi`: press a few buttons on each MENU page and
    move WIDTH, SHIFT and NOTCH, watching the radio. Open Mem List, recall a channel, scan and
    stop. Change something harmless in Deep Settings and back. Then switch the radio off: the
    window says that the hub's radio isn't answering, and recovers when it is on again. Set
    Connection back to Remote afterwards.

## Transmitting through the hub: dummy load, low power

Linux app 0.17.0, Settings → Connection → **Hub**, host `raspberrypi` (hub 0.5.0). Enable Transmit
is the hub's: an iPad's lock follows it. Switch it off when done.

13i. **PTT** with the microphone for about 10 s: the voice comes through without gaps, letting go
    unkeys. Then hold it and switch Enable Transmit off on the iPad: the radio unkeys.
13j. Hold PTT on the iPad: the Linux app shows it, and its own PTT refuses. Pressing it there must
    not cut the iPad off.
13k. **TUNE**: stop it by hand once, let it run its 20 s once. Mode and power come back.
13l. **TUNE**, then in a terminal `pkill -9 ftx1-remote`: the radio unkeys within about 2 s. It stays
    in CW at 15 W; set both back.
13m. **MOX** on, then Disconnect: MOX goes off. **ANT TUNE** runs.
13n. Modes → CW (radio in CW, BK-IN on): send a line, and stop another halfway.
13o. Modes → RTTY/PSK (DATA-U) and FreeDV: a short transmission each, sound without gaps.
13p. **CW Key**, with a key at this computer: it says "Hub", keys with the right timing, and stops when
    Enable Transmit goes off.

## Transmitting: dummy load, low power

14. **PTT** with the microphone: the voice comes through, letting go unkeys.
15. **PTT** held with the mouse: the scope's waterfall pauses.
16. **TUNE**: stop it by hand once, let it run its 20 s once. Mode and power come back.
17. **TUNE**, then in a terminal `pkill -9 ftx1-remote`: the radio unkeys within about 2 s.
18. **MOX** on, then Disconnect: MOX goes off.
19. **ANT TUNE** runs.
20. **Split**: transmits on the TX frequency.
21. **CW Key**: arm, send, disarm. Pull the key's USB plug while holding it down: the radio
    unkeys.

21a. **Modes → CW**, MAIN in CW, BK-IN on: type a line and press Enter; the radio sends it. Send a
    long one (over 50 characters), and stop one half-way with Esc. Turn Monitor on.
21b. While it sends: PTT and TUNE are refused.
21c. While it sends a long line: close the app. The radio stops at once.
21d. **Log QSO** for a made-up call: it is in `~/.local/share/ftx1-remote/log.adi`. With Wavelog
    set up in Settings → Logbook, use Test first; a logged QSO is a real entry there.

21e. **Modes → RTTY/PSK**, MAIN in DATA-U. If the window warns about MOD SOURCE, set that on the
    radio to USB. Press TX, type a line, press RX: the radio transmits until the line and a
    short tail are out, then unkeys. Look at ALC and set Level so it hardly moves.
21f. The same with a second receiver (a KiwiSDR's own page will do) decoding it: RTTY, then
    BPSK31. Nothing missing at the start or the end.
21g. While it sends: PTT and TUNE are refused, Esc stops at once. Send again and close the app:
    the radio unkeys at once. Closing only the window sends the rest first.
21h. **Log QSO** there: the log has RTTY or PSK31 and the signal's own frequency.

21i. **Modes → FreeDV** on 14.236 USB, MOD SOURCE on USB. Press TX, talk, press RX: the radio
    unkeys after a short tail. Then the same holding the space bar, also in several short
    overs. Look at ALC and set Level. Closing the app while it sends unkeys at once.
21j. The same with a second receiver decoding it (the FreeDV app, or this window on a recording
    of it): the voice has no gaps, and your callsign shows after the over.

21k. APRS, dummy load: Settings → APRS → Transmit on, with a position. Enable Transmit on, MAIN on
    20 m, SUB on 144.390 FM with MOD SOURCE on USB. **Modes → APRS → Beacon Now**: the radio
    switches to SUB, sends about a second, and goes back to MAIN.
21l. On the antenna: a beacon shows on aprs.fi, and a message to another station says Delivered.
    A message from it is acknowledged. Beacons are public, with your position.
21m. During a beacon PTT is refused; Enable Transmit off ends it at once.

## The SDR window (Linux app 0.18.0)

Nothing here transmits except 21r. Close the Kiwi in the other apps first, or it may be full.

21n. Settings → **SDR**: your Kiwi's address, and its password if it has one. **SDR** button →
    Connect: waterfall and sound, MAIN silent. Mute there brings MAIN back; so does closing.
21o. Turn the radio's dial and change its mode: the SDR follows. Click, drag and scroll in the
    waterfall, type a frequency, press a mode: the radio follows.
21p. Zoom in and drag the passband's edges; the sound gets narrower or wider. Reset.
21q. Leave it playing for half an hour: no gaps, and no growing delay against the radio.
21r. Dummy load: PTT. The SDR is silent and its waterfall stands still until just after.

From 0.19.0 on, also without transmitting:

21s. The band bar over the waterfall, and DX Labels: click one, right-click one. Spots (needs your
    callsign in Settings → Station): click one.
21t. Receiver: AGC off and Manual gain, a noise blanker, a noise filter; each can be heard.
21u. Record for a minute with the SDR muted, then play it from Recordings.
21v. Settings → SDR: `raspberrypi` as the rtl_tcp address, and the correction you use on the Mac.
    Favorites → RTL-SDR: a 2 m repeater in FM, a broadcast station in WFM, the FM squelch. No other app may
    have the dongle. Back to the KiwiSDR without pressing Connect.
21w. With the SDR muted, decode it (source **SDR**) in CW, FT8, RTTY/PSK or FreeDV.

From 0.20.0 on, also without transmitting:

21x. The list under the picture: each of the five views. Drag the line between two; **3D…**, its
    sliders; click a signal in the 3D view and in the scope.
21y. **Stations…**: search, a click on a heading, the map (click a circle with a number), a star.
    Use Station, then Connect: it plays, and the radio follows it or not as set.
21z. Favorites: back to MyKiwiSDR, Manage Favorites… (a name, the order). Type an address.

From 0.21.0 on, also without transmitting:

21aa. **Stations… → WebSDR**: click a station, then Connect. The page plays by itself, MAIN is
    silent, and both tune each other. Mute brings MAIN back; so do Disconnect and closing.
21ab. Your KiwiSDR with **Web page** instead of Native, and back. Type an OpenWebRX's address if
    you have one. (A public one may change its band for everyone listening: leave Follow rig off there.)
21ac. Dummy load: PTT with a WebSDR playing. It goes quiet until just after.
21ad. On `raspberrypi` itself: a web page is refused at first, as the system's default output there is
    the radio's USB audio. Choose Headphones or HDMI with a click on the desktop's loudspeaker; then it plays there.

From 0.22.0 on, **Integrated** (the button is there once Settings → SDR has a KiwiSDR or RTL-SDR).
Without transmitting:

21ae. Connect: the SDR plays, MAIN is silent, and tuning either moves the other. Band and Mode on the right.
21af. **Offset**, **Free**: drag the red TX line, and Shift-click. TX = RX.
21ag. With both SDRs set up: Auto changes to the RTL-SDR when the radio goes to 2 m, and back.
21ah. Connect the SDR window too: this one's session ends and says so.

Dummy load, low power:

21ai. Enable Transmit, PTT with the mouse, then with the space bar: voice comes through, letting go unkeys.
21aj. Hold the space bar and click the main window: it unkeys.
21ak. TUNE, and its second press. MIC GAIN and RF POWER here change the radio's.
21al. Offset +1 kHz: the radio transmits 1 kHz above what you hear.

## Windows app: a short look, as code was moved

22. MENU pages, Filter, TUNE (dummy load), Deep Settings, Profiles, WPSD, the scope and a
    short recording; in the CW window decoding, sending a line and Log QSO; RTTY/PSK and FreeDV, receiving and sending; APRS lists, a beacon and a message; Wavelog; FT8 and FT4 with PSK Reporter. The SDR window with the Kiwi
    (and the RTL-SDR, and Integrated View): sound, tuning both ways, the band bar, DX labels and spots, Stations (list, map and websdr.org) and Favorites, and a web page of each kind: tuning both ways, Mute, a short Record. Integrated View also in the dummy load: PTT, the space bar, Offset and Free. Local mode if the radio is ever on the PC again.

## Looks and license (app 0.23.0)

21am. Settings → Appearance: each theme, with the SDR window or a mode window open beside it. The
    7-segment digits, and the wheel over them. The digital S-meter while receiving.
21an. Dummy load: the digital S-meter while transmitting (PO and SWR), and TX/PTT still red.
21ao. Settings → License → a US class → Copy to Custom…: take the current band's row out, and PTT is
    refused with the reason; put it back with Add Segment. Export, and import the file on the
    Windows PC or the Mac.
21ap. Windows: Settings → Appearance and License look as before (their code moved).

## Windows app through the hub

Settings → Connection → **Hub**, `raspberrypi`. Nothing before 22e transmits.

22a. Connect: frequency, both receivers' sound, volume and squelch, the scope. Tune, change band and
    mode, swap, V/M, a MENU button, a filter control.
22b. Mem List shows the hub's channels; FM page → a Deep Settings page reads its values.
22c. CW, FT8 and RTTY/PSK decode; the SDR window follows the radio and tunes it; Integrated View.
22d. Restart the hub (`sudo systemctl restart ftx1-hub`): the app says so and comes back by itself,
    with sound. Settings → Connection → Remote works as before.

Dummy load, low power:

22e. Enable Transmit here switches the iPad's lock too, and the other way round.
22f. PTT with the PC's microphone: voice comes through, letting go unkeys.
22g. TUNE: the carrier stays until pressed again or 20 s.
22h. CW: a line, and a long one stopped with Esc. CW Key: arm, send, disarm.
22i. RTTY/PSK and FreeDV: an over each, ending by itself after RX.
22j. Close the app during a CW line or an RTTY over: the radio unkeys at once.

## Another evening: the radio's USB on a Linux computer without the hub

23. Settings → Connection → **Local (USB)**, Connect: frequency, both receivers' sound.
24. Pull the USB cable while receiving and put it back: the app finds the radio again.
25. Dummy load: PTT; then PTT held and, from another terminal, `pkill -9 ftx1-remote`: the
    radio unkeys.
26. Dummy load: CW Key. Watch for a short blip on arming.
