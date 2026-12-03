import io
import json
from pathlib import Path
import queue
import tempfile
import threading
import time
import unittest
from unittest.mock import patch
import urllib.error

from PIL import Image

import camera_io


def jpeg():
    buffer = io.BytesIO()
    Image.new("RGB", (64, 48), "#47aada").save(buffer, "JPEG")
    return buffer.getvalue()


class Response(io.BytesIO):
    def __init__(self, data, content_type="image/jpeg", chunk=79):
        super().__init__(data)
        self.headers = {"Content-Type": content_type}
        self.chunk = chunk

    def read1(self, n):
        return super().read(min(n, self.chunk))


def opener(data, content_type="image/jpeg"):
    class Opener:
        def open(self, request, timeout):
            return Response(data, content_type)
    return Opener()


class CameraTests(unittest.TestCase):
    def test_capture_and_mjpeg_split_across_reads(self):
        for data, kind in ((jpeg(), "image/jpeg"),
                           (b"--boundary\r\nContent-Type: image/jpeg\r\n\r\n" + jpeg() + b"\r\n--boundary", "multipart/x-mixed-replace; boundary=boundary")):
            with self.subTest(kind=kind), patch("camera_io.urllib.request.build_opener", return_value=opener(data, kind)):
                frame = camera_io.fetch_frame("http://camera/capture")
                self.assertEqual(frame.image.size, (64, 48))
                self.assertEqual(frame.jpeg, jpeg())

    def test_http_200_html_does_not_pass(self):
        with patch("camera_io.urllib.request.build_opener", return_value=opener(b"<html>Router</html>", "text/html")):
            with self.assertRaisesRegex(camera_io.CameraError, "não enviou JPEG"):
                camera_io.fetch_frame("http://camera/")

    def test_truncated_or_corrupt_jpeg_does_not_pass(self):
        for data in (jpeg()[:-20], b"\xff\xd8garbage\xff\xd9"):
            with self.subTest(data=data[:20]), patch("camera_io.urllib.request.build_opener", return_value=opener(data)):
                with self.assertRaises(camera_io.CameraError):
                    camera_io.fetch_frame("http://camera/capture")

    def test_network_permission_is_not_reported_as_camera_defect(self):
        error = urllib.error.URLError(PermissionError(13, "denied"))
        with patch("camera_io.urllib.request.OpenerDirector.open", side_effect=error):
            with self.assertRaises(camera_io.NetworkBlocked):
                camera_io.fetch_frame("http://192.168.1.2/capture")
        with patch("camera_io.socket.create_connection", side_effect=PermissionError(13, "denied")):
            with self.assertRaises(camera_io.NetworkBlocked):
                camera_io.scan_network("192.168.1.0/30", lambda url: None, lambda a, b: None)

    def test_wrong_subnet_rejected_before_sockets(self):
        with patch("camera_io.socket.create_connection") as connect:
            for subnet in ("0.0.0.0/0", "8.8.8.0/24", "192.168.0.0/16", "::1/128"):
                with self.subTest(subnet=subnet), self.assertRaises(ValueError):
                    camera_io.scan_network(subnet, lambda url: None, lambda a, b: None)
            connect.assert_not_called()

    def test_stream_size_and_time_are_bounded(self):
        with patch("camera_io.MAX_FRAME", 50), patch("camera_io.urllib.request.build_opener", return_value=opener(b"z" * 200)):
            with self.assertRaisesRegex(camera_io.CameraError, "incompleto"):
                camera_io.fetch_frame("http://camera/stream")
        with patch("camera_io.urllib.request.build_opener", return_value=opener(b"z")), patch("camera_io.time.monotonic", side_effect=[0, 3]):
            with self.assertRaisesRegex(camera_io.CameraError, "Tempo limite"):
                camera_io.fetch_frame("http://camera/stream", timeout=2)

    def test_urls_preserve_custom_path(self):
        self.assertEqual(camera_io.capture_url("192.168.1.2"), "http://192.168.1.2/capture")
        self.assertEqual(camera_io.capture_url("http://cam.local/"), "http://cam.local/capture")
        self.assertEqual(camera_io.capture_url("192.168.1.2:81/stream"), "http://192.168.1.2:81/stream")
        self.assertEqual(camera_io.capture_url("HTTP://CAM.local:80/"), "http://cam.local/capture")
        self.assertEqual(camera_io.capture_url("https://cam.local:443/capture"), "https://cam.local/capture")
        for address in ("", "ftp://host", "http://user:pass@host", "http://host:99999"):
            with self.assertRaises(ValueError):
                camera_io.capture_url(address)


class InterfaceTests(unittest.TestCase):
    def test_four_workers_recover_without_graphical_display(self):
        """Exercita os leitores reais e o descarte de eventos após Parar sem Tk."""
        from unittest.mock import Mock
        import monitor
        app = monitor.Monitor.__new__(monitor.Monitor)
        app.root = Mock()
        app.running = app.scanning = app.closing = False
        app.timer = None
        app.events = queue.Queue(maxsize=128)
        app.scan_cancel = threading.Event()
        app.note = Mock()
        app.summary = Mock()
        app.light_correction = Mock(get=lambda: True)
        app.subnet = Mock(get=lambda: "192.168.1.0/24")
        app.save_settings = Mock()
        app.update_controls = Mock()
        app.cameras = []
        for i in range(4):
            panel = monitor.CameraPanel.__new__(monitor.CameraPanel)
            panel.app, panel.index = app, i
            panel.stop_event = threading.Event()
            panel.generation = 0
            panel.reset()
            panel.address = Mock(get=lambda i=i: f"192.168.1.{10 + i}")
            for field in ("entry", "state", "detail", "metrics"):
                setattr(panel, field, Mock())
            panel.draw = Mock()
            app.cameras.append(panel)
        response = camera_io.Frame(jpeg(), Image.new("RGB", (64, 48)), 10)
        calls = {}
        lock = threading.Lock()

        def fetch(url):
            with lock:
                calls[url] = calls.get(url, 0) + 1
                count = calls[url]
            if count == 1:
                raise camera_io.CameraError("Falha simulada")
            return response

        with patch("monitor.fetch_frame", side_effect=fetch):
            try:
                self.assertTrue(app.connect())
                deadline = time.monotonic() + 4
                while time.monotonic() < deadline and not all(c.frames for c in app.cameras):
                    app.poll()
                    time.sleep(0.02)
                self.assertTrue(all(c.frames and c.failures for c in app.cameras))
                self.assertEqual(len(calls), 4)
                self.assertTrue(all(c["imagem_atual"] for c in app.report()["cameras"]))
                generation, before = app.cameras[0].generation, app.cameras[0].frames
                app.stop()
                app.post(("frame", app.cameras[0], generation, response))
                app.poll()
                self.assertEqual(app.cameras[0].frames, before)
                self.assertFalse(any(c.current_ok for c in app.cameras))
            finally:
                app.stop()

    def test_four_readers_recover_and_stop_without_stale_events(self):
        import tkinter as tk
        import monitor
        try:
            root = tk.Tk()
        except tk.TclError as exc:
            self.skipTest(f"Tk não pode iniciar neste ambiente: {exc}")
        root.withdraw()
        with tempfile.TemporaryDirectory() as folder, patch.object(monitor, "BASE", Path(folder)):
            (Path(folder) / "config.json").write_text(json.dumps({"cameras": [""] * 4}), encoding="utf-8")
            app = monitor.Monitor(root)
        response = camera_io.Frame(jpeg(), Image.new("RGB", (64, 48)), 10)
        calls = {}
        lock = threading.Lock()

        def fetch(url):
            with lock:
                calls[url] = calls.get(url, 0) + 1
                count = calls[url]
            if count == 1:
                raise camera_io.CameraError("Falha simulada")
            return response

        try:
            for i, camera in enumerate(app.cameras):
                camera.address.set(f"192.168.1.{10 + i}")
            with patch("monitor.fetch_frame", side_effect=fetch), patch.object(app, "save_settings"):
                self.assertTrue(app.connect())
                deadline = time.monotonic() + 4
                while time.monotonic() < deadline and not all(c.frames > 0 for c in app.cameras):
                    root.update()
                    time.sleep(0.02)
                self.assertTrue(all(c.frames >= 1 and c.failures >= 1 for c in app.cameras))
                self.assertEqual(len(calls), 4)
                self.assertTrue(all(c["imagem_atual"] for c in app.report()["cameras"]))
                generation = app.cameras[0].generation
                before = app.cameras[0].frames
                app.stop()
                app.post(("frame", app.cameras[0], generation, response))
                app.poll()
                self.assertEqual(app.cameras[0].frames, before)
                self.assertFalse(any(c.current_ok for c in app.cameras))
        finally:
            with patch.object(app, "save_settings"):
                app.close()


if __name__ == "__main__":
    unittest.main()
