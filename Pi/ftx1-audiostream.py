#!/usr/bin/env python3
"""Captures the FTX-1's audio-out (via the Pi's USB sound card) and streams
it as raw interleaved-stereo 16-bit little-endian PCM at 44100Hz to every
connected client: the Mac and Windows apps in Remote mode, the iPad and iPhone
on Pi direct, the Linux app, ftx1-hub (RemoteAudioStreamClient.swift/.cs).

Several clients at once (2026-12-29; until then one, and the others waited):
one capture, opened for the first client and closed after the last. Each client
has its own thread and a queue of QUEUE_SECONDS; one that can't keep up loses its
oldest audio, in whole periods so its channels stay in step, and one that takes
nothing for SEND_TIMEOUT is dropped. Neither holds up the others. If the capture
fails (the radio's USB unplugged), all are disconnected; the apps try again.

Stereo, not mono (2026-09-18): the FTX-1's USB audio-out is genuinely
stereo whenever dual-VFO display is active — Main on the left channel, Sub
on the right, confirmed directly against this hardware (arecord -D hw:1,0
-c 2, plus a channel-swap test — see the Main/Sub audio-isolation notes in
the repo's CLAUDE.md). CHANNELS was 1 here previously, which forced
asound-ftx1.conf's dsnoop slave to negotiate mono against genuinely
2-channel hardware — that negotiation turned out to *sum* both channels
together rather than cleanly picking one (confirmed by hearing two
simultaneous signals in the app's old "mono" remote audio), so this wasn't
just "losing Sub," it was actively wrong for Main too. Each PCM frame below
is now 4 bytes: left (Main) sample, then right (Sub) sample, each 16-bit
signed LE — RemoteAudioStreamClient.swift de-interleaves them.

Deliberately dumb: no framing, no compression, no negotiation. This is a
dedicated audio-only connection, so unlike the Mac->iPad relay (see
FTX1Core's AudioStreamFormat, fixed at 8kHz — a deliberately different,
lower-bandwidth wire format for that separate hop) there's no shared
constant to match here, just this file and RemoteAudioStreamClient's own
default agreeing on the number directly.

44100Hz, not 8kHz: raised 2026-09-07 after 8kHz (the original choice, kept
deliberately low-bandwidth) turned out to leave AFSKDemodulator too little
timing resolution to reliably decode APRS (~6.7 samples/bit at 8kHz vs ~37
at 44100Hz for 1200-baud Bell 202 — see AFSKDemodulator.swift's
bitPhaseIncrement). 44100 specifically matches Direwolf's own AFSK
demodulation rate on this exact hardware (see /etc/direwolf.conf), already
proven to decode real APRS traffic — same physical audio, same demodulation
task, high confidence the same rate works here too. Raises Pi->Mac bandwidth
from ~16KB/s to ~86KB/s, trivial for any real network link. The 2026-09-18
mono->stereo change above doubles that again, to ~172KB/s — still trivial
for the same reason.

Shares the physical capture device with Direwolf (which also captures it,
for APRS decode) via the "ftx1_shared" ALSA device defined in
asound-ftx1.conf — confirmed on 2026-09-07 that opening the raw
"plughw:1,0" directly, which this used before, genuinely conflicts with
Direwolf's own already-open handle ("Device or resource busy"), not just a
theoretical risk. See asound-ftx1.conf for the dsnoop/plug setup this
depends on; that file must be installed and both direwolf.conf's ADEVICE
and this script's DEVICE below must point at "ftx1_shared" together, or
this goes right back to the same conflict.

The "plug" layer in "ftx1_shared" handles any sample-rate conversion needed
to reach 44100Hz here, independent of whatever rate Direwolf's own reader of
the same shared device asks for (also 44100 in practice, but not a
requirement — plug would handle it either way) — so this script still
doesn't need its own resampler.
"""
import collections
import os
import socket
import threading

import alsaaudio

DEVICE = os.environ.get("FTX1_AUDIO_DEVICE", "ftx1_shared")
SAMPLE_RATE = 44100
CHANNELS = 2
PERIOD_SIZE = 1024  # frames per ALSA read, ~23ms at 44100Hz
PORT = int(os.environ.get("FTX1_AUDIO_PORT", "8532"))
# 127.0.0.1 where only this computer may connect (the ftx1-hub package).
BIND = os.environ.get("FTX1_BIND", "0.0.0.0")


MAX_CLIENTS = 8  # ~172 KB/s each
QUEUE_SECONDS = 2
QUEUE_PERIODS = QUEUE_SECONDS * SAMPLE_RATE // PERIOD_SIZE
SEND_TIMEOUT = 10  # seconds


def log(message):
    print(f"ftx1-audiostream: {message}", flush=True)


def open_capture():
    return alsaaudio.PCM(
        alsaaudio.PCM_CAPTURE,
        alsaaudio.PCM_NORMAL,
        device=DEVICE,
        channels=CHANNELS,
        rate=SAMPLE_RATE,
        format=alsaaudio.PCM_FORMAT_S16_LE,
        periodsize=PERIOD_SIZE,
    )


class Client:
    """One connection: a queue the capture fills and a thread that empties it."""

    def __init__(self, sock, addr, on_gone):
        self.sock = sock
        self.addr = addr
        self._on_gone = on_gone
        self._queue = collections.deque()
        self._changed = threading.Condition()
        self._end = None  # why it ends, once it does
        self._dropped = 0
        sock.settimeout(SEND_TIMEOUT)

    def start(self):
        threading.Thread(target=self._send, daemon=True).start()

    def push(self, data):
        with self._changed:
            if len(self._queue) >= QUEUE_PERIODS:
                self._queue.popleft()
                self._dropped += 1
            self._queue.append(data)
            self._changed.notify()

    def end(self, reason):
        with self._changed:
            self._end = self._end or reason
            self._changed.notify()

    def _send(self):
        try:
            while True:
                with self._changed:
                    while not self._queue and self._end is None:
                        self._changed.wait()
                    if self._end is not None:
                        reason = self._end
                        break
                    data = self._queue.popleft()
                    dropped, self._dropped = self._dropped, 0
                if dropped:
                    log(f"{self.addr} is slow: skipped {dropped * PERIOD_SIZE / SAMPLE_RATE:.1f} s")
                self.sock.sendall(data)
        except OSError as exc:
            reason = str(exc)
        self._on_gone(self)
        self.sock.close()
        log(f"client {self.addr} disconnected ({reason})")


class Streamer:
    """The clients, and the capture that runs while there are any."""

    def __init__(self):
        self._lock = threading.Lock()
        self._clients = []
        self._capturing = False

    def add(self, sock, addr):
        client = Client(sock, addr, self._remove)
        with self._lock:
            if len(self._clients) >= MAX_CLIENTS:
                log(f"refused {addr}: already {MAX_CLIENTS} clients")
                sock.close()
                return
            self._clients.append(client)
            log(f"client connected from {addr} ({len(self._clients)} now)")
            client.start()
            if not self._capturing:
                self._capturing = True
                threading.Thread(target=self._capture, daemon=True).start()

    def _remove(self, client):
        with self._lock:
            if client in self._clients:
                self._clients.remove(client)

    def _capture(self):
        capture = None
        reason = None
        try:
            capture = open_capture()
            while True:
                length, data = capture.read()
                with self._lock:
                    clients = list(self._clients)
                if not clients:
                    break
                if length > 0:
                    for client in clients:
                        client.push(data)
        except Exception as exc:
            # Usually an ALSAAudioError: a missing or busy device. It ends
            # these connections, never the service.
            reason = str(exc)
        finally:
            if capture is not None:
                capture.close()
            # After a failure everyone goes. After a normal end only a client that
            # came during the close can be here, and it gets a new capture.
            with self._lock:
                clients = list(self._clients) if reason is not None else []
                for client in clients:
                    self._clients.remove(client)
                self._capturing = bool(self._clients)
                if self._capturing:
                    threading.Thread(target=self._capture, daemon=True).start()
            for client in clients:
                client.end(reason)


def main():
    server = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    server.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    server.bind((BIND, PORT))
    server.listen(MAX_CLIENTS)
    log(f"listening on {BIND}:{PORT}")

    streamer = Streamer()
    while True:
        streamer.add(*server.accept())


if __name__ == "__main__":
    try:
        main()
    except KeyboardInterrupt:
        pass
