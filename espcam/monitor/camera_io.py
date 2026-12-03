"""Comunicação HTTP com câmeras; não exige OpenCV nem acesso à internet."""
from __future__ import annotations

import concurrent.futures
import io
import ipaddress
import socket
import threading
import time
import urllib.error
import urllib.parse
import urllib.request
from dataclasses import dataclass

from PIL import Image

MAX_FRAME = 2 * 1024 * 1024


class CameraError(Exception):
    pass


class NetworkBlocked(CameraError):
    pass


@dataclass
class Frame:
    jpeg: bytes
    image: Image.Image
    elapsed_ms: float


def capture_url(address: str) -> str:
    address = address.strip()
    if not address:
        raise ValueError("Informe o IP ou a URL da câmera.")
    if "://" not in address:
        address = "http://" + address
    p = urllib.parse.urlsplit(address)
    if p.scheme not in ("http", "https") or not p.hostname:
        raise ValueError("Use um IP ou uma URL HTTP/HTTPS.")
    try:
        p.port
    except ValueError as exc:
        raise ValueError("Porta inválida.") from exc
    if p.username or p.password or p.fragment:
        raise ValueError("Use uma URL sem usuário, senha ou fragmento.")
    path = p.path if p.path not in ("", "/") else "/capture"
    host = f"[{p.hostname}]" if ":" in p.hostname else p.hostname
    port = p.port
    netloc = host if port is None or (p.scheme, port) in (("http", 80), ("https", 443)) else f"{host}:{port}"
    return urllib.parse.urlunsplit((p.scheme, netloc, path, p.query, ""))


def network_denied(exc: BaseException) -> bool:
    visited = set()
    while exc is not None and id(exc) not in visited:
        visited.add(id(exc))
        if isinstance(exc, PermissionError) or getattr(exc, "winerror", None) in (5, 10013):
            return True
        exc = getattr(exc, "reason", None) or getattr(exc, "__cause__", None)
    return False


def fetch_frame(url: str, timeout: float = 2.5) -> Frame:
    """Obtém um JPEG, inclusive o primeiro quadro de um MJPEG /stream.

    Desativa proxies para que os IPs locais sejam acessados diretamente.
    Limita tamanho e tempo de leitura, inclusive para streams intermináveis.
    """
    started = time.monotonic()
    deadline = started + timeout
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
    request = urllib.request.Request(url, headers={"User-Agent": "ESP32CAM-Test/1.0", "Cache-Control": "no-cache"})
    try:
        with opener.open(request, timeout=timeout) as response:
            content_type = response.headers.get("Content-Type", "").lower()
            if not any(t in content_type for t in ("image/jpeg", "multipart/x-mixed-replace", "application/octet-stream")):
                raise CameraError("HTTP respondeu, mas não enviou JPEG. Confira o caminho /capture ou /stream.")
            buf = bytearray()
            reader = getattr(response, "read1", response.read)
            while len(buf) < MAX_FRAME:
                if time.monotonic() > deadline:
                    raise CameraError("Tempo limite ao receber a imagem.")
                chunk = reader(min(16384, MAX_FRAME - len(buf)))
                if not chunk:
                    break
                buf.extend(chunk)
                start = buf.find(b"\xff\xd8")
                end = buf.find(b"\xff\xd9", max(start + 2, 0))
                if start >= 0 and end > start:
                    jpeg = bytes(buf[start:end + 2])
                    with Image.open(io.BytesIO(jpeg)) as source:
                        if source.format != "JPEG" or source.width * source.height > 4_000_000:
                            raise CameraError("Formato ou resolução de imagem incompatível.")
                        source.load()  # Uma resposta HTTP 200 não prova que há imagem válida.
                        decoded = source.convert("RGB")
                    return Frame(jpeg, decoded, (time.monotonic() - started) * 1000)
            raise CameraError("JPEG incompleto, corrompido ou maior que 2 MB.")
    except CameraError:
        raise
    except Exception as exc:
        if network_denied(exc):
            raise NetworkBlocked("Acesso à rede bloqueado pelo Windows/ambiente (erro de permissão).") from exc
        if isinstance(exc, urllib.error.HTTPError):
            raise CameraError(f"HTTP {exc.code}: confira o endereço e o programa da placa.") from exc
        if isinstance(exc, (TimeoutError, socket.timeout)):
            raise CameraError("Sem resposta no tempo limite; confira IP, Wi-Fi e alimentação.") from exc
        if isinstance(exc, urllib.error.URLError):
            raise CameraError(f"Não conectou: {exc.reason}") from exc
        raise CameraError(f"Falha ao receber/decodificar imagem: {exc}") from exc


def local_addresses() -> list[str]:
    try:
        return sorted({ip for ip in socket.gethostbyname_ex(socket.gethostname())[2]
                       if not ip.startswith(("127.", "169.254."))})
    except OSError:
        return []


def default_subnet() -> str:
    addresses = local_addresses()
    return str(ipaddress.ip_network(addresses[0] + "/24", strict=False)) if addresses else "192.168.1.0/24"


def scan_network(subnet: str, found, progress, cancel: threading.Event | None = None) -> list[str]:
    """Busca endpoints JPEG em IPv4 privado, no máximo 254 hosts.

    A faixa /24 sugerida pode ser editada. Não identifica fabricante pelo IP.
    """
    network = ipaddress.ip_network(subnet.strip(), strict=False)
    private_ranges = [ipaddress.ip_network(s) for s in ("10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16")]
    if network.version != 4 or network.prefixlen < 24 or not any(network.subnet_of(n) for n in private_ranges):
        raise ValueError("Use uma faixa IPv4 privada com até 254 endereços, por exemplo 192.168.100.0/24.")
    cancel = cancel if cancel is not None else threading.Event()
    results = []

    def probe(host):
        for port, path in ((80, "/capture"), (81, "/stream")):
            if cancel.is_set():
                return None
            try:
                with socket.create_connection((str(host), port), timeout=0.35):
                    pass
                url = f"http://{host}:{port}{path}"
                fetch_frame(url, timeout=1.2)
                return url
            except Exception as exc:
                if network_denied(exc) or isinstance(exc, NetworkBlocked):
                    cancel.set()
                    raise NetworkBlocked("Busca interrompida: o ambiente bloqueou o acesso à rede. Não é diagnóstico de defeito das câmeras.") from exc
        return None

    hosts = list(network.hosts())
    with concurrent.futures.ThreadPoolExecutor(max_workers=24) as pool:
        futures = [pool.submit(probe, host) for host in hosts]
        for count, future in enumerate(concurrent.futures.as_completed(futures), 1):
            result = future.result()
            if result:
                results.append(result)
                found(result)
            progress(count, len(hosts))
    return sorted(results)
