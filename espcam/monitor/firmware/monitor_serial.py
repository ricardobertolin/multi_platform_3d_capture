"""Escuta o boot da ESP32 sem gravar e sem acionar DTR/RTS."""
import argparse
from datetime import datetime
from pathlib import Path
import sys
import time

import serial


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--port", required=True)
    parser.add_argument("--seconds", type=float, default=45)
    args = parser.parse_args()
    if not 1 <= args.seconds <= 300:
        parser.error("Duração deve estar entre 1 e 300 segundos.")
    folder = Path(__file__).resolve().parent / "logs"
    folder.mkdir(exist_ok=True)
    stem = f"serial_{datetime.now():%Y%m%d_%H%M%S_%f}"
    path = folder / (stem + ".log")
    total = 0
    port = serial.Serial(port=None, baudrate=115200, timeout=0.2, rtscts=False, dsrdtr=False)
    port.dtr = False
    port.rts = False
    port.port = args.port
    with path.open("w", encoding="utf-8") as log, (folder / (stem + ".bin")).open("wb") as raw:
        def write(message):
            print(message, flush=True)
            log.write(message + "\n")
            log.flush()
        try:
            port.open()
            write(f"{datetime.now().astimezone().isoformat(timespec='seconds')} | {args.port} | 115200 baud")
            write(f"Log: {path}")
            write(f"Monitor aberto por {args.seconds:g} s. Ao reiniciar: IO0 em GND entra em gravacao; IO0 livre executa o firmware.")
            start = time.monotonic()
            while time.monotonic() - start < args.seconds:
                # Aguarda até o timeout de 200 ms para agrupar o texto do boot.
                chunk = port.read(4096)
                if chunk:
                    total += len(chunk)
                    raw.write(chunk)
                    raw.flush()
                    write(f"[+{time.monotonic() - start:.2f}s] {chunk.decode('utf-8', errors='backslashreplace')}")
            write(f"Monitor encerrado. Bytes recebidos: {total}. Porta liberada.")
            if not total:
                write("Sem dados no intervalo. Se RESET não foi acionado, a ausência de dados não permite concluir se a ligação está correta.")
            return 0
        except (OSError, serial.SerialException) as exc:
            write(f"Erro ao monitorar: {exc}")
            return 2
        except KeyboardInterrupt:
            write(f"Monitor interrompido. Bytes recebidos: {total}.")
            return 130
        finally:
            port.close()


if __name__ == "__main__":
    sys.exit(main())
