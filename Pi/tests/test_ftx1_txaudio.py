"""ftx1-txaudio.py's playback, with a stand-in for the sound card."""
import importlib.util
import pathlib
import socket
import sys
import threading
import time
import types
import unittest


class FakePCM:
    def __init__(self):
        self.played = b""
        self.fail_at = None
        self.writes = 0

    def write(self, data):
        self.writes += 1
        if self.writes == self.fail_at:
            raise sys.modules["alsaaudio"].ALSAAudioError("Broken pipe")
        self.played += data

    def drain(self):
        pass

    def close(self):
        pass


def load():
    alsa = types.ModuleType("alsaaudio")
    alsa.ALSAAudioError = type("ALSAAudioError", (Exception,), {})
    sys.modules["alsaaudio"] = alsa
    path = pathlib.Path(__file__).resolve().parent.parent / "ftx1-txaudio.py"
    spec = importlib.util.spec_from_file_location("ftx1_txaudio", path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    module.log = lambda message: None
    return module


class TXAudioTests(unittest.TestCase):
    def setUp(self):
        self.module = load()
        self.pcm = FakePCM()
        self.module.open_playback = lambda: self.pcm
        self.client, server = socket.socketpair()
        self.thread = threading.Thread(target=self.module.play_client, args=(server,))
        self.thread.start()
        self.addCleanup(server.close)

    def finish(self):
        self.client.close()
        self.thread.join(5)
        self.assertFalse(self.thread.is_alive())

    def test_a_late_piece_is_played_at_once(self):
        # 100 ms pieces, as the iPad sends them; the third 150 ms late.
        self.client.sendall(b"\x01" * 3200)
        time.sleep(0.25)
        self.client.sendall(b"\x02" * 1600)
        time.sleep(0.05)
        self.assertEqual(len(self.pcm.played), 4800)
        self.finish()

    def test_an_underrun_loses_nothing(self):
        self.pcm.fail_at = 11  # the first write after the first 200 ms
        first, later = b"\x01" * 3200, b"\x02" * 3200
        self.client.sendall(first)
        time.sleep(0.05)
        self.client.sendall(later)
        self.finish()
        self.assertEqual(self.pcm.played, first + later)


if __name__ == "__main__":
    unittest.main()
