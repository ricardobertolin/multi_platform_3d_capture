"""Teste HTTP de bancada sem interface gráfica; salva JPEG e relatório JSON."""
import argparse
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime
import json
from pathlib import Path
import time
import urllib.parse
import urllib.request

from camera_io import CameraError, NetworkBlocked, capture_url, fetch_frame

BASE = Path(__file__).resolve().parent


def status(url):
    parsed = urllib.parse.urlsplit(url)
    address = urllib.parse.urlunsplit((parsed.scheme, parsed.netloc, "/status", "", ""))
    try:
        opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
        with opener.open(address, timeout=2.5) as response:
            return json.loads(response.read(8193))
    except Exception as exc:
        return {"status_indisponivel": str(exc)}


def test_camera(index, url, seconds, folder):
    result = {"camera": index + 1, "url": url, "quadros_validos": 0, "falhas": 0,
              "ultimo_erro": None, "fotos": [], "latencia_media_ms": None,
              "acesso_bloqueado": False, "imagem_confirmada": False}
    print(f"Câmera {index + 1}: {url}", flush=True)
    started = time.monotonic()
    latencies = []
    first_status = None
    while time.monotonic() - started < seconds:
        tick = time.monotonic()
        try:
            frame = fetch_frame(url, timeout=min(2.5, max(0.1, seconds - (tick - started))))
            result["quadros_validos"] += 1
            result["imagem_confirmada"] = True
            result["resolucao"] = list(frame.image.size)
            latencies.append(frame.elapsed_ms)
            if result["quadros_validos"] == 1:
                first_status = status(url)
                path = folder / f"camera_{index + 1}_primeira.jpg"
                path.write_bytes(frame.jpeg)
                result["fotos"].append(path.name)
                print(f"Câmera {index + 1}: JPEG válido, {frame.image.width}x{frame.image.height}.", flush=True)
            last = folder / f"camera_{index + 1}_ultima.jpg"
            last.write_bytes(frame.jpeg)
        except CameraError as exc:
            result["falhas"] += 1
            result["ultimo_erro"] = str(exc)
            if isinstance(exc, NetworkBlocked):
                result["acesso_bloqueado"] = True
                print(f"Câmera {index + 1}: {exc}", flush=True)
                break
        time.sleep(max(0, min(0.5 - (time.monotonic() - tick), seconds - (time.monotonic() - started))))
    result["duracao_segundos"] = round(time.monotonic() - started, 2)
    if latencies:
        result["latencia_media_ms"] = round(sum(latencies) / len(latencies), 1)
        result["status_inicial"] = first_status
        result["status_final"] = status(url)
        result["fotos"].append(f"camera_{index + 1}_ultima.jpg")
    print(f"Câmera {index + 1}: {result['quadros_validos']} imagens válidas / {result['falhas']} falhas.", flush=True)
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--url", action="append", help="IP ou URL; repita para cada câmera")
    parser.add_argument("--seconds", type=float, default=30)
    args = parser.parse_args()
    if not 1 <= args.seconds <= 300:
        parser.error("Use duração entre 1 e 300 segundos.")
    if args.url:
        addresses = args.url
    else:
        config = json.loads((BASE / "config.json").read_text(encoding="utf-8"))
        addresses = [item for item in config.get("cameras", []) if isinstance(item, str) and item.strip()]
    if not addresses:
        parser.error("Configure pelo menos uma câmera em config.json ou informe --url.")
    urls = [capture_url(address) for address in addresses]
    if len(set(urls)) != len(urls):
        parser.error("Há endereços de câmera repetidos.")
    folder = BASE / "relatorios" / f"teste_http_{datetime.now():%Y%m%d_%H%M%S_%f}"
    folder.mkdir(parents=True, exist_ok=True)
    with ThreadPoolExecutor(max_workers=len(urls)) as pool:
        futures = [pool.submit(test_camera, i, url, args.seconds, folder) for i, url in enumerate(urls)]
        results = [future.result() for future in futures]
    report = {"gerado_em": datetime.now().astimezone().isoformat(timespec="seconds"), "cameras": results,
              "nota": "JPEG decodificado confirma captura naquele momento. Ausência de resposta não comprova defeito. Taxa limitada a 2 imagens/s por câmera."}
    path = folder / "resultado.json"
    path.write_text(json.dumps(report, indent=2, ensure_ascii=False), encoding="utf-8")
    print(f"\nRelatório: {path}")
    return 0 if all(item["imagem_confirmada"] and not item["falhas"] for item in results) else 2


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except (OSError, ValueError, CameraError) as exc:
        print(f"Erro: {exc}")
        raise SystemExit(2)
