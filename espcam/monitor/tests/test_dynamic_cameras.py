"""Exercise dynamic panels with real Tk and isolated settings; no camera network traffic."""
import json
from pathlib import Path
import tempfile
import tkinter as tk
import unittest
from unittest.mock import patch

from PIL import Image
from camera_io import Frame
import monitor


class DynamicCameraTests(unittest.TestCase):
    def setUp(self):
        self.folder = tempfile.TemporaryDirectory()
        self.addCleanup(self.folder.cleanup)
        self.base = Path(self.folder.name)
        self.base_patch = patch.object(monitor, "BASE", self.base)
        self.base_patch.start()
        self.addCleanup(self.base_patch.stop)
        try:
            self.root = tk.Tk()
        except tk.TclError as exc:
            self.skipTest(str(exc))
        self.root.withdraw()
        self.app = monitor.Monitor(self.root)
        self.addCleanup(self.app.close)

    def test_more_than_four_persist_and_reload_in_order(self):
        self.app.remove_camera(self.app.cameras[0])
        urls = [f"http://192.168.1.{i}/capture" for i in range(10, 18)]
        for url in urls:
            self.app.add_camera(url)
        self.assertEqual(len(self.app.cameras), 8)
        self.app.remove_camera(self.app.cameras[2])
        urls.pop(2)
        self.assertEqual([c.index for c in self.app.cameras], list(range(7)))
        self.assertEqual(json.loads((self.base / "config.json").read_text())["cameras"], urls)
        other_root = tk.Tk()
        other_root.withdraw()
        try:
            other = monitor.Monitor(other_root)
            self.assertEqual([c.address.get() for c in other.cameras], urls)
            self.assertTrue(other.light_correction.get())
        finally:
            other.close()

    def test_removal_while_running_discards_events_without_affecting_other_panel(self):
        first = self.app.cameras[0]
        second = self.app.add_camera("192.168.1.11")
        frame = Frame(b"jpeg", Image.new("RGB", (64, 48)), 10)
        self.app.running = True
        generation = first.generation
        self.app.post(("frame", first, generation, frame))
        self.app.remove_camera(first)
        replacement = self.app.add_camera("192.168.1.12")
        with patch("monitor.fetch_frame", return_value=frame):
            self.assertTrue(self.app.connect_camera(second))
            self.app.post(("frame", second, second.generation, frame))
            self.app.poll()
            self.assertGreater(second.frames, 0)
            self.assertEqual(replacement.frames, 0)
            self.assertEqual(first.frames, 0)
            second_generation = second.generation
            self.assertTrue(self.app.connect_camera(replacement))
            self.assertEqual(second.generation, second_generation)
            self.app.remove_camera(replacement)
            self.assertFalse(second.stop_event.is_set())
            self.app.stop()

    def test_discovery_adds_extra_panels_without_default_port_duplicates(self):
        self.app.cameras[0].address.set("192.168.1.10")
        self.app.scanning = True
        urls = [f"http://192.168.1.{i}:80/capture" for i in range(10, 17)]
        self.app.post(("scan_done", urls, False))
        self.app.poll()
        self.assertEqual(len(self.app.cameras), 7)
        self.assertFalse(self.app.scanning)
        self.assertEqual(self.app.summary.get(), "0 / 7 com imagem atual")
        self.app.post(("scan_done", urls, False))
        self.app.poll()
        self.assertEqual(len(self.app.cameras), 7)

    def test_empty_configuration_and_test_lock(self):
        camera = self.app.cameras[0]
        self.app.timer = "test-timer"
        self.assertIsNone(self.app.add_camera())
        self.app.remove_camera(camera)
        self.assertEqual(self.app.cameras, [camera])
        self.app.timer = None
        self.app.remove_camera(camera)
        self.app.poll()
        self.assertEqual(self.app.summary.get(), "0 / 0 com imagem atual")
        self.assertEqual(json.loads((self.base / "config.json").read_text())["cameras"], [])

    def test_scroll_area_grows_for_many_cameras(self):
        self.root.deiconify()
        for _ in range(7):
            self.app.add_camera()
        self.root.update()
        bounds = tuple(map(float, self.app.viewport.cget("scrollregion").split()))
        self.assertGreater(bounds[3], self.app.viewport.winfo_height())
        self.app.viewport.yview_moveto(1)
        self.assertGreater(self.app.viewport.yview()[0], 0)
