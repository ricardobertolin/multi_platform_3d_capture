"""Grava um binário previamente compilado em uma ESP32-CAM AI Thinker."""
import argparse
from contextlib import redirect_stderr, redirect_stdout
from datetime import datetime
import hashlib
import importlib.util
import json
from pathlib import Path
import re
import subprocess
import sys

HERE = Path(__file__).resolve().parent


class Tee:
    def __init__(self, terminal, log):
        self.terminal, self.log = terminal, log

    def write(self, value):
        self.terminal.write(value)
        self.log.write(value)
        self.flush()
        return len(value)

    def flush(self):
        self.terminal.flush()
        self.log.flush()


def run_esptool(command):
    """A saída do subprocesso passa pelo Tee para ficar no console e no log."""
    print("Comando:", subprocess.list2cmdline(command), flush=True)
    with subprocess.Popen(command, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                          text=True, encoding="utf-8", errors="replace", bufsize=1) as process:
        for line in process.stdout:
            print(line, end="", flush=True)
        return process.wait()


def esptool_command():
    if importlib.util.find_spec("esptool"):
        return [sys.executable, "-m", "esptool"]
    installed = Path.home() / "AppData/Local/Arduino15/packages/esp32/tools/esptool_py"
    tools = sorted(installed.glob("*/esptool.exe"))
    if tools:
        return [str(tools[-1])]
    raise RuntimeError("esptool não encontrado. Instale com: python -m pip install esptool pyserial")


def ports():
    try:
        from serial.tools import list_ports
        return list(list_ports.comports())
    except ImportError:
        return []


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--port", help="Porta COM do conversor USB-TTL; não é selecionada automaticamente")
    parser.add_argument("--board", choices=["ai-thinker"], help="Modelo compatível com a pinagem do firmware")
    parser.add_argument("--flash", action="store_true", help="Gravar o firmware na placa conectada")
    parser.add_argument("--diagnose", action="store_true", help="Identificar a ESP32 sem gravar a memória flash")
    parser.add_argument("--baud", type=int, default=115200, choices=[9600, 19200, 57600, 115200], help="Velocidade serial")
    parser.add_argument("--trace", action="store_true", help="Registrar os bytes de comunicação do esptool")
    parser.add_argument("--app-only", action="store_true", help="Atualizar somente a aplicação, preservando o Wi-Fi; exige a partição Huge APP deste projeto já gravada")
    args = parser.parse_args()
    available = ports()
    print("Portas seriais:")
    for port in available:
        print(f"  {port.device}: {port.description}")
    if not available:
        print("  Nenhuma porta encontrada. Conecte o USB-TTL e verifique o driver.")
    if args.flash and args.diagnose:
        parser.error("Use --flash ou --diagnose, uma operação por vez.")
    if args.app_only and not args.flash:
        parser.error("--app-only exige --flash.")
    if not args.flash and not args.diagnose:
        print("\nPara gravar: python gravar.py --port COMx --board ai-thinker --flash")
        print("Use somente em ESP32-CAM AI Thinker / ESP32 clássico / OV2640.")
        print("IO0 em GND durante reset; sinais UART em 3,3 V; GND comum.")
        print("Diagnóstico sem gravar: python gravar.py --port COMx --diagnose")
        return 0
    if not args.port or not re.fullmatch(r"COM[1-9][0-9]*", args.port, re.IGNORECASE):
        parser.error("Informe uma porta --port COMx válida.")
    if args.flash and args.board != "ai-thinker":
        parser.error("Para gravar, informe --board ai-thinker.")
    selected = next((p for p in available if p.device.upper() == args.port.upper()), None)
    if selected is None:
        raise RuntimeError("A porta escolhida não aparece no Windows. Confira a conexão USB e o driver.")
    if args.port.upper() == "COM1" and not any(word in (selected.description + " " + str(selected.hwid)).lower() for word in ("usb", "ftdi", "ch340", "cp210")):
        raise RuntimeError("COM1 parece ser a porta serial interna do PC. Escolha a porta do conversor USB-TTL.")
    print(f"Porta selecionada: {selected.device} | {selected.description} | {selected.hwid}")
    base_command = [*esptool_command(), "--chip", "esp32", "--port", args.port, "--baud", str(args.baud),
                    "--before", "no-reset", "--after", "no-reset"]
    if args.trace:
        base_command.append("--trace")
    if args.diagnose:
        print("Identificando a placa; sem gravação de flash. IO0 deve estar em GND durante o RESET.")
        code = run_esptool([*base_command, "chip-id"])
        print(f"Código de saída do diagnóstico: {code}")
        return code
    manifest = json.loads((HERE / "bin/manifest.json").read_text(encoding="utf-8"))
    if args.app_only:
        application = manifest.get("aplicacao")
        if not application or application.get("offset") != "0x10000" or application.get("arquivo") != "DiagnosticoCAM.bin":
            raise RuntimeError("Manifesto sem aplicação compatível; recompile antes de atualizar.")
        binary = HERE / "bin/DiagnosticoCAM.bin"
        expected_hash, offset = application["sha256"], "0x10000"
        print("Atualização da aplicação na partição Huge APP; memória NVS do Wi-Fi preservada.")
    else:
        binary = HERE / "bin/DiagnosticoCAM_completo.bin"
        expected_hash, offset = manifest["sha256"], "0x0"
    if hashlib.sha256(binary.read_bytes()).hexdigest() != expected_hash:
        raise RuntimeError("O hash do firmware não confere com o manifesto. Recompile antes de gravar.")
    source = HERE / "DiagnosticoCAM/DiagnosticoCAM.ino"
    if hashlib.sha256(source.read_bytes()).hexdigest() != manifest["fonte_sha256"]:
        raise RuntimeError("O código-fonte mudou desde a compilação. Recompile antes de gravar.")
    command = [*base_command, "write-flash", "--flash-mode", "dio",
               "--flash-freq", "40m", "--flash-size", "4MB", offset, str(binary)]
    print(f"\nGravando ESP32-CAM AI Thinker na {args.port}; o programa anterior será substituído.", flush=True)
    code = run_esptool(command)
    print(f"Código de saída do esptool: {code}")
    if code:
        print("\nGravação falhou. Confira IO0-GND, reset/alimentação, TX/RX cruzados e GND comum.")
        return code
    print("\nGravação concluída e verificada pelo esptool.")
    print("Desligue a placa, remova IO0-GND e religue para executar a câmera.")
    if args.app_only:
        print("O Wi-Fi salvo foi preservado. Acompanhe o IP pelo monitor serial ou pelo roteador.")
    else:
        print("Conecte ao Wi-Fi ESPCAM-SETUP-... (senha esp32cam123) e abra http://192.168.4.1")
    return 0


if __name__ == "__main__":
    def invoke():
        try:
            return main()
        except (OSError, ValueError, RuntimeError) as exc:
            print(f"Erro: {exc}")
            return 2
        except KeyboardInterrupt:
            print("Operação interrompida pelo usuário.")
            return 130

    if any(flag in sys.argv for flag in ("--flash", "--diagnose")):
        folder = HERE / "logs"
        folder.mkdir(exist_ok=True)
        action = "gravacao" if "--flash" in sys.argv else "diagnostico"
        log_path = folder / f"{action}_{datetime.now():%Y%m%d_%H%M%S_%f}.log"
        with log_path.open("w", encoding="utf-8") as log:
            with redirect_stdout(Tee(sys.stdout, log)), redirect_stderr(Tee(sys.stderr, log)):
                print(f"Início: {datetime.now().astimezone().isoformat(timespec='seconds')}")
                print(f"Log: {log_path}")
                code = invoke()
                print(f"Fim: {datetime.now().astimezone().isoformat(timespec='seconds')} | código {code}")
        raise SystemExit(code)
    raise SystemExit(invoke())
