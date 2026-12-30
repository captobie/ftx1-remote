"""ftx1-audiostream.py's clients, with a stand-in for the sound card."""
import importlib.util
import pathlib
import socket
import struct
import sys
import threading
import time
import types
import unittest


class FakeCapture:
    """Numbered periods: every sample of one holds its number."""

    def __init__(self, module, interval):
        self.size = module.PERIOD_SIZE * module.CHANNELS
        self.interval = interval
        self.number = 0
        self.error = None
        self.closed = False

    def read(self):
        time.sleep(self.interval)
        if self.error:
            raise self.error
        self.number += 1
        return self.size // 2, struct.pack("<h", self.number % 30000) * self.size

    def close(self):
        self.closed = True


def load():
    alsa = types.ModuleType("alsaaudio")
    alsa.ALSAAudioError = type("ALSAAudioError", (Exception,), {})
    sys.modules["alsaaudio"] = alsa
    path = pathlib.Path(__file__).resolve().parent.parent / "ftx1-audiostream.py"
    spec = importlib.util.spec_from_file_location("ftx1_audiostream", path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


class AudioStreamTests(unittest.TestCase):
    def setUp(self):
        self.module = load()
        self.logged = []
        self.module.log = self.logged.append
        self.interval = 0.002
        self.captures = []
        self.open_error = None
        self.module.open_capture = self.open_capture
        self.streamer = self.module.Streamer()
        self.period = self.module.PERIOD_SIZE * self.module.CHANNELS * 2

    def open_capture(self):
        if self.open_error:
            raise self.open_error
        self.captures.append(FakeCapture(self.module, self.interval))
        return self.captures[-1]

    def connect(self, name="a"):
        client, server = socket.socketpair()
        client.settimeout(5)
        self.addCleanup(client.close)
        self.streamer.add(server, name)
        return client

    def receive(self, client, periods):
        """The numbers of the next periods, each checked to be whole."""
        numbers = []
        for _ in range(periods):
            data = b""
            while len(data) < self.period:
                piece = client.recv(self.period - len(data))
                if not piece:
                    return numbers
                data += piece
            samples = set(struct.unpack(f"<{self.period // 2}h", data))
            self.assertEqual(len(samples), 1, "a period arrived in pieces of two")
            numbers.append(samples.pop())
        return numbers

    def wait_for(self, condition):
        end = time.monotonic() + 5
        while not condition():
            self.assertLess(time.monotonic(), end, "waited too long")
            time.sleep(0.005)

    def test_two_clients_hear_the_same_from_one_capture(self):
        first, second = self.connect("a"), self.connect("b")
        a, b = self.receive(first, 50), self.receive(second, 50)
        self.assertEqual(a, list(range(a[0], a[0] + 50)))
        self.assertEqual(b, list(range(b[0], b[0] + 50)))
        self.assertEqual(len(self.captures), 1)

    def test_one_leaving_does_not_disturb_the_other(self):
        first, second = self.connect("a"), self.connect("b")
        before = self.receive(second, 5)
        first.close()
        after = self.receive(second, 60)
        self.assertEqual(before + after, list(range(before[0], before[0] + 65)))

    def test_the_capture_closes_after_the_last_and_opens_again(self):
        client = self.connect()
        self.receive(client, 3)
        client.close()
        self.wait_for(lambda: self.captures[0].closed and not self.streamer._capturing)
        self.assertEqual(len(self.receive(self.connect(), 3)), 3)
        self.assertEqual(len(self.captures), 2)

    def test_a_slow_client_skips_and_the_other_does_not(self):
        self.interval = 0.0005
        self.module.QUEUE_PERIODS = 10
        slow, quick = self.connect("slow"), self.connect("quick")
        numbers = self.receive(quick, 400)
        self.assertEqual(numbers, list(range(numbers[0], numbers[0] + 400)))
        late = self.receive(slow, 150)
        self.assertEqual(late, sorted(late))
        self.assertGreater(late[-1] - late[0], 150)
        self.assertTrue(any("slow is slow" in line for line in self.logged))

    def test_a_client_that_takes_nothing_is_dropped(self):
        self.module.SEND_TIMEOUT = 0.2
        self.connect("stuck")
        quick = self.connect("quick")
        self.receive(quick, 300)
        self.wait_for(lambda: len(self.streamer._clients) == 1)
        self.assertEqual(len(self.receive(quick, 5)), 5)

    def test_a_failed_capture_ends_everyone_and_the_next_client_starts_anew(self):
        first, second = self.connect("a"), self.connect("b")
        self.receive(first, 2)
        self.captures[0].error = sys.modules["alsaaudio"].ALSAAudioError("No such device")
        self.receive(first, 10_000)
        self.receive(second, 10_000)
        self.assertTrue(self.captures[0].closed)
        self.open_error = sys.modules["alsaaudio"].ALSAAudioError("still gone")
        self.assertEqual(self.receive(self.connect("c"), 1), [])
        self.open_error = None
        self.assertEqual(len(self.receive(self.connect("d"), 3)), 3)

    def test_too_many_clients_are_refused(self):
        self.module.MAX_CLIENTS = 2
        self.connect("a"), self.connect("b")
        self.assertEqual(self.connect("c").recv(1), b"")

    def test_clients_coming_and_going_are_always_served(self):
        # The capture ends and starts again around them.
        def visit(name):
            for _ in range(40):
                client = self.connect(name)
                self.assertEqual(len(self.receive(client, 1)), 1)
                client.close()
        failures = []
        def guarded(name):
            try:
                visit(name)
            except Exception as exc:  # shown by the assertion below
                failures.append(repr(exc))
        threads = [threading.Thread(target=guarded, args=(n,)) for n in "abc"]
        for thread in threads:
            thread.start()
        for thread in threads:
            thread.join(30)
        self.assertEqual(failures, [])
        self.wait_for(lambda: not self.streamer._capturing)
        self.assertTrue(all(c.closed for c in self.captures))


if __name__ == "__main__":
    unittest.main()
