import contextlib
import hashlib
import importlib.util
import io
import json
from pathlib import Path
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch


spec = importlib.util.spec_from_file_location("gravar", Path(__file__).resolve().parents[1] / "firmware/gravar.py")
gravar = importlib.util.module_from_spec(spec)
spec.loader.exec_module(gravar)


class FlashLoggingTests(unittest.TestCase):
    def test_application_update_uses_only_app_offset(self):
        port = SimpleNamespace(device="COM18", description="USB serial", hwid="USB VID:PID=test")
        source, binary = b"test source", b"test application"
        with tempfile.TemporaryDirectory() as folder:
            here = Path(folder)
            (here / "bin").mkdir()
            (here / "DiagnosticoCAM").mkdir()
            (here / "bin/DiagnosticoCAM.bin").write_bytes(binary)
            (here / "DiagnosticoCAM/DiagnosticoCAM.ino").write_bytes(source)
            manifest = {"fonte_sha256": hashlib.sha256(source).hexdigest(),
                        "aplicacao": {"arquivo": "DiagnosticoCAM.bin", "offset": "0x10000",
                                      "sha256": hashlib.sha256(binary).hexdigest()}}
            (here / "bin/manifest.json").write_text(json.dumps(manifest), encoding="utf-8")
            with patch.object(gravar, "HERE", here), patch.object(gravar, "ports", return_value=[port]), \
                 patch.object(gravar, "esptool_command", return_value=["esptool"]), \
                 patch.object(gravar, "run_esptool", return_value=0) as run, \
                 patch.object(sys, "argv", ["gravar.py", "--port", "COM18", "--board", "ai-thinker", "--flash", "--app-only"]), \
                 contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(gravar.main(), 0)
                command = run.call_args.args[0]
                self.assertEqual(command[-2:], ["0x10000", str(here / "bin/DiagnosticoCAM.bin")])
                self.assertNotIn("0x0", command)

    def test_child_stdout_stderr_and_failure_code_are_preserved(self):
        output = io.StringIO()
        log = io.StringIO()
        code = "import sys; print('saida normal', flush=True); print('erro de teste', file=sys.stderr); sys.exit(3)"
        with contextlib.redirect_stdout(gravar.Tee(output, log)):
            result = gravar.run_esptool([sys.executable, "-c", code])
        self.assertEqual(result, 3)
        self.assertIn("saida normal", output.getvalue())
        self.assertIn("erro de teste", output.getvalue())
        self.assertEqual(output.getvalue(), log.getvalue())

    def test_invalid_firmware_hash_prevents_flash_command(self):
        port = SimpleNamespace(device="COM18", description="USB serial", hwid="USB VID:PID=test")
        with tempfile.TemporaryDirectory() as folder:
            here = Path(folder)
            (here / "bin").mkdir()
            (here / "bin/DiagnosticoCAM_completo.bin").write_bytes(b"invalid")
            (here / "bin/manifest.json").write_text(json.dumps({"sha256": "wrong"}), encoding="utf-8")
            with patch.object(gravar, "HERE", here), patch.object(gravar, "ports", return_value=[port]), \
                 patch.object(gravar, "esptool_command", return_value=["esptool"]), \
                 patch.object(gravar, "run_esptool") as run, \
                 patch.object(sys, "argv", ["gravar.py", "--port", "COM18", "--board", "ai-thinker", "--flash"]), \
                 contextlib.redirect_stdout(io.StringIO()):
                with self.assertRaisesRegex(RuntimeError, "hash"):
                    gravar.main()
                run.assert_not_called()


if __name__ == "__main__":
    unittest.main()
