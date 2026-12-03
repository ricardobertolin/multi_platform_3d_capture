import contextlib
import io
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

from PIL import Image
from camera_io import Frame, NetworkBlocked
import testar_cameras


class RunnerTests(unittest.TestCase):
    def test_six_cameras_can_be_tested_together(self):
        picture = Image.new("RGB", (64, 48), "blue")
        data = io.BytesIO()
        picture.save(data, "JPEG")
        args = ["testar_cameras.py", "--seconds", "1"]
        for i in range(6):
            args.extend(["--url", f"192.168.1.{i + 10}"])
        with tempfile.TemporaryDirectory() as folder, \
             patch.object(testar_cameras, "BASE", Path(folder)), \
             patch.object(sys, "argv", args), \
             patch.object(testar_cameras, "fetch_frame", return_value=Frame(data.getvalue(), picture, 12)), \
             patch.object(testar_cameras, "status", return_value={"camera_ok": True}), \
             contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(testar_cameras.main(), 0)
            path = next(Path(folder).glob("relatorios/*/resultado.json"))
            report = json.loads(path.read_text(encoding="utf-8"))
            self.assertEqual(len(report["cameras"]), 6)
            self.assertTrue(all(c["imagem_confirmada"] for c in report["cameras"]))

    def run_case(self, folder, effect=None, frame=None):
        with patch.object(testar_cameras, "BASE", Path(folder)), \
             patch.object(sys, "argv", ["testar_cameras.py", "--url", "192.168.1.2", "--seconds", "1"]), \
             patch.object(testar_cameras, "fetch_frame", side_effect=effect, return_value=frame), \
             patch.object(testar_cameras, "status", return_value={"camera_ok": True}), \
             contextlib.redirect_stdout(io.StringIO()):
            code = testar_cameras.main()
        path = next(Path(folder).glob("relatorios/*/resultado.json"))
        return code, path, json.loads(path.read_text(encoding="utf-8"))

    def test_report_and_photos_for_valid_camera(self):
        picture = Image.new("RGB", (64, 48), "blue")
        data = io.BytesIO()
        picture.save(data, "JPEG")
        with tempfile.TemporaryDirectory() as folder:
            code, path, report = self.run_case(folder, frame=Frame(data.getvalue(), picture, 12))
            self.assertEqual(code, 0)
            camera = report["cameras"][0]
            self.assertTrue(camera["imagem_confirmada"])
            self.assertGreater(camera["quadros_validos"], 0)
            for name in camera["fotos"]:
                with Image.open(path.parent / name) as saved:
                    self.assertEqual(saved.size, (64, 48))
                    saved.verify()

    def test_permission_failure_creates_report_without_claiming_image(self):
        with tempfile.TemporaryDirectory() as folder:
            code, path, report = self.run_case(folder, effect=NetworkBlocked("Teste de permissão"))
            self.assertEqual(code, 2)
            camera = report["cameras"][0]
            self.assertTrue(camera["acesso_bloqueado"])
            self.assertFalse(camera["imagem_confirmada"])
            self.assertEqual(camera["quadros_validos"], 0)
            self.assertEqual(list(path.parent.glob("*.jpg")), [])


if __name__ == "__main__":
    unittest.main()
