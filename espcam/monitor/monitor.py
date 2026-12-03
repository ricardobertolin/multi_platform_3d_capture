"""Monitor de bancada para ESP32-CAM. Interface nativa, somente rede local."""
from __future__ import annotations

import argparse
from collections import deque
from datetime import datetime
import json
from pathlib import Path
import queue
import subprocess
import threading
import time
import tkinter as tk
from tkinter import filedialog, messagebox, ttk
import webbrowser

from PIL import Image, ImageTk

from camera_io import CameraError, NetworkBlocked, capture_url, default_subnet, fetch_frame, local_addresses, scan_network
from image_adjustments import lift_shadows

BASE = Path(__file__).resolve().parent
BG, PANEL, INK, MUTED = "#101826", "#192538", "#edf4ff", "#a6b8ce"
GREEN, RED, AMBER = "#77e1ac", "#ff9b9b", "#ffd285"


def now():
    return datetime.now().astimezone().isoformat(timespec="seconds")


class CameraPanel:
    def __init__(self, app, index):
        self.app, self.index = app, index
        self.stop_event = threading.Event()
        self.generation = 0
        self.reset()
        self.box = ttk.Frame(app.grid, padding=12, style="Panel.TFrame")
        self.box.grid(row=index // 2, column=index % 2, padx=6, pady=6, sticky="nsew")
        header = ttk.Frame(self.box, style="Panel.TFrame")
        header.pack(fill="x")
        self.title = ttk.Label(header, text=f"CÂMERA {index + 1:02}", style="Panel.TLabel", font=("Segoe UI", 12, "bold"))
        self.title.pack(side="left")
        self.state = tk.Label(header, text="AGUARDANDO IP", bg=PANEL, fg=MUTED, font=("Segoe UI", 10, "bold"))
        self.state.pack(side="right")
        self.address = tk.StringVar()
        self.entry = ttk.Entry(self.box, textvariable=self.address)
        self.entry.pack(fill="x", pady=(10, 8))
        self.canvas = tk.Canvas(self.box, bg="#0b121e", height=160, width=320, highlightthickness=0)
        self.canvas.pack(fill="both", expand=True)
        self.canvas.bind("<Configure>", lambda event: self.draw())
        self.metrics = ttk.Label(self.box, text="Nenhuma imagem recebida", style="Panel.TLabel")
        self.metrics.pack(anchor="w", pady=(8, 2))
        self.detail = ttk.Label(self.box, text="Informe o IP da placa ou use Buscar na rede.", wraplength=475, style="Muted.TLabel")
        self.detail.pack(anchor="w")
        buttons = ttk.Frame(self.box, style="Panel.TFrame")
        buttons.pack(fill="x", pady=(8, 0))
        self.connect_button = ttk.Button(buttons, text="Conectar", command=lambda: app.connect_camera(self))
        self.connect_button.pack(side="left", padx=(0, 8))
        ttk.Button(buttons, text="Salvar foto", command=self.snapshot).pack(side="left")
        ttk.Button(buttons, text="Abrir câmera", command=self.open_camera).pack(side="left", padx=8)
        self.remove_button = ttk.Button(buttons, text="Remover", command=lambda: app.remove_camera(self))
        self.remove_button.pack(side="right")
        self.draw()

    def reset(self):
        self.url = ""
        self.frames = self.failures = 0
        self.latencies = deque(maxlen=120)
        self.arrivals = deque(maxlen=60)
        self.last_jpeg = self.last_image = self.photo = None
        self.last_seen = self.last_error = None
        self.last_tick = 0
        self.current_ok = False
        self.started_at = None

    def start(self, url):
        self.stop()
        self.reset()
        self.url = url
        self.started_at = now() if url else None
        self.metrics.configure(text="Nenhuma imagem recebida")
        self.entry.configure(state="disabled" if url else "normal")
        self.state.configure(text="CONECTANDO" if url else "SEM IP", fg=AMBER if url else MUTED)
        self.detail.configure(text="Solicitando JPEG…" if url else "Informe o IP desta placa para testá-la.")
        self.draw()
        if not url:
            return
        self.stop_event = threading.Event()
        stop, generation = self.stop_event, self.generation

        def worker():
            while not stop.is_set():
                tick = time.monotonic()
                try:
                    frame = fetch_frame(url)
                    if not stop.is_set():
                        self.app.post(("frame", self, generation, frame))
                    wait = max(0, 0.5 - (time.monotonic() - tick))
                except CameraError as exc:
                    if not stop.is_set():
                        self.app.post(("error", self, generation, str(exc)))
                    wait = 2
                    if isinstance(exc, NetworkBlocked):
                        return
                if stop.wait(wait):
                    return
        threading.Thread(target=worker, daemon=True).start()

    def stop(self):
        self.stop_event.set()
        self.generation += 1

    def update(self, kind, value):
        if kind == "frame":
            self.frames += 1
            self.last_jpeg, self.last_image = value.jpeg, value.image
            self.last_seen, self.last_tick = now(), time.monotonic()
            self.latencies.append(value.elapsed_ms)
            self.arrivals.append(self.last_tick)
            self.current_ok = True
            self.state.configure(text="IMAGEM OK", fg=GREEN)
            self.detail.configure(text=f"Última imagem: {self.last_seen[11:19]} · {len(value.jpeg) / 1024:.0f} KB")
            self.draw()
        else:
            self.failures += 1
            self.current_ok = False
            self.last_error = value
            self.state.configure(text="SEM IMAGEM", fg=RED)
            self.detail.configure(text=value)
            self.draw()
        fps = ((len(self.arrivals) - 1) / (self.arrivals[-1] - self.arrivals[0])
               if len(self.arrivals) > 1 and self.arrivals[-1] > self.arrivals[0] else 0)
        size = f"{self.last_image.width}×{self.last_image.height}" if self.last_image else "—"
        latency = f"{sum(self.latencies) / len(self.latencies):.0f} ms" if self.latencies else "—"
        self.metrics.configure(text=f"{size}  ·  {fps:.1f} imagens/s  ·  {latency}  ·  {self.frames} OK / {self.failures} falhas")

    def draw(self):
        self.canvas.delete("all")
        width, height = max(20, self.canvas.winfo_width()), max(20, self.canvas.winfo_height())
        if self.last_image:
            preview = lift_shadows(self.last_image) if self.app.light_correction.get() else self.last_image.copy()
            preview.thumbnail((width, height), Image.Resampling.LANCZOS)
            self.photo = ImageTk.PhotoImage(preview)
            self.canvas.create_image(width // 2, height // 2, image=self.photo)
            if not self.current_ok:
                self.canvas.create_rectangle(0, 0, width, 30, fill="#6c2026", outline="")
                self.canvas.create_text(width // 2, 15, text="ÚLTIMA IMAGEM RECEBIDA — SEM ATUALIZAÇÃO", fill="white")
        else:
            self.canvas.create_text(width // 2, height // 2, text="Aguardando imagem da câmera", fill=MUTED, font=("Segoe UI", 12))

    def snapshot(self):
        if self.last_jpeg is None or time.monotonic() - self.last_tick > 5 or not self.current_ok:
            messagebox.showinfo("Sem imagem atual", "Conecte a câmera e aguarde uma imagem válida antes de salvar.")
            return
        folder = BASE / "capturas"
        folder.mkdir(exist_ok=True)
        path = folder / f"camera_{self.index + 1}_{datetime.now():%Y%m%d_%H%M%S_%f}.jpg"
        try:
            if self.app.light_correction.get():
                lift_shadows(self.last_image).save(path, "JPEG", quality=95, subsampling=0)
                self.app.note.set(f"Foto salva com clareamento: {path.name}")
            else:
                path.write_bytes(self.last_jpeg)
                self.app.note.set(f"Foto original salva: {path.name}")
        except OSError as exc:
            messagebox.showerror("Não foi possível salvar a foto", str(exc))

    def open_camera(self):
        try:
            from urllib.parse import urlsplit
            p = urlsplit(capture_url(self.address.get()))
            webbrowser.open(f"{p.scheme}://{p.netloc}/")
        except ValueError as exc:
            messagebox.showinfo("Endereço", str(exc))

    def report(self):
        return {"camera": self.index + 1, "url": self.url, "inicio": self.started_at,
                "quadros_validos": self.frames, "falhas_de_leitura": self.failures,
                "imagem_atual": self.current_ok and time.monotonic() - self.last_tick < 5,
                "ultima_imagem": self.last_seen, "ultimo_erro": self.last_error,
                "latencia_media_ultimos_120_ms": round(sum(self.latencies) / len(self.latencies), 1) if self.latencies else None,
                "resolucao": list(self.last_image.size) if self.last_image else None,
                "resultado": ("JPEG recebido e decodificado" if self.frames else
                              "Sem imagem válida; funcionamento do hardware ainda não confirmado" if self.url else "Não configurada")}


class Monitor:
    def __init__(self, root):
        self.root = root
        self.running = self.scanning = self.closing = False
        self.timer = None
        self.poll_task = self.layout_task = self.reveal_task = None
        self.events = queue.Queue(maxsize=128)
        self.scan_cancel = threading.Event()
        self.scan_results = []
        self.light_correction = tk.BooleanVar(master=root, value=True)
        root.title("ESP32-CAM · Monitor de câmeras")
        root.geometry("1160x850")
        root.minsize(960, 750)
        root.configure(bg=BG)
        style = ttk.Style(root)
        style.theme_use("clam")
        style.configure("TFrame", background=BG)
        style.configure("TLabel", background=BG, foreground=INK, font=("Segoe UI", 10))
        style.configure("Panel.TFrame", background=PANEL)
        style.configure("Panel.TLabel", background=PANEL, foreground=INK)
        style.configure("Muted.TLabel", background=PANEL, foreground=MUTED)
        style.configure("TButton", font=("Segoe UI", 10), padding=(10, 6))
        style.configure("TEntry", padding=6)
        style.configure("TCheckbutton", background=BG, foreground=INK, font=("Segoe UI", 10))
        outer = ttk.Frame(root, padding=16)
        outer.pack(fill="both", expand=True)
        ttk.Label(outer, text="ESP32-CAM  /  BANCADA", font=("Segoe UI", 20, "bold")).pack(anchor="w")
        ttk.Label(outer, text="Câmeras por Wi-Fi · adicione conforme precisar · até 2 imagens/s por câmera").pack(anchor="w", pady=(2, 12))
        toolbar = ttk.Frame(outer)
        toolbar.pack(fill="x")
        ttk.Label(toolbar, text="Faixa da rede:").pack(side="left")
        self.subnet = tk.StringVar(value=default_subnet())
        self.subnet_entry = ttk.Entry(toolbar, textvariable=self.subnet, width=23)
        self.subnet_entry.pack(side="left", padx=8)
        self.scan_button = ttk.Button(toolbar, text="Buscar na rede", command=self.scan)
        self.scan_button.pack(side="left")
        self.add_button = ttk.Button(toolbar, text="+ Adicionar câmera", command=self.add_camera)
        self.add_button.pack(side="left", padx=8)
        ttk.Checkbutton(toolbar, text="Clarear imagem", variable=self.light_correction,
                        command=self.toggle_light_correction).pack(side="left", padx=12)
        ttk.Button(toolbar, text="Diagnóstico do PC", command=self.diagnostics).pack(side="right")
        controls = ttk.Frame(outer)
        controls.pack(fill="x", pady=10)
        self.connect_button = ttk.Button(controls, text="Conectar / atualizar", command=self.connect)
        self.connect_button.pack(side="left")
        self.test_button = ttk.Button(controls, text="Teste de 30 segundos", command=self.timed_test)
        self.test_button.pack(side="left", padx=8)
        ttk.Button(controls, text="Parar", command=self.stop).pack(side="left")
        ttk.Button(controls, text="Exportar relatório", command=self.export).pack(side="left", padx=8)
        self.summary = tk.StringVar(value="0 / 0 com imagem atual")
        ttk.Label(controls, textvariable=self.summary, font=("Segoe UI", 11, "bold")).pack(side="right")
        viewport = ttk.Frame(outer)
        viewport.pack(fill="both", expand=True)
        self.viewport = tk.Canvas(viewport, bg=BG, highlightthickness=0)
        scrollbar = ttk.Scrollbar(viewport, orient="vertical", command=self.viewport.yview)
        scrollbar.pack(side="right", fill="y")
        self.viewport.pack(side="left", fill="both", expand=True)
        self.viewport.configure(yscrollcommand=scrollbar.set)
        self.grid = ttk.Frame(self.viewport)
        self.grid_window = self.viewport.create_window(0, 0, window=self.grid, anchor="nw")
        self.grid.bind("<Configure>", self.resize_grid)
        self.viewport.bind("<Configure>", self.resize_grid)
        root.bind("<MouseWheel>", self.scroll_cameras, add="+")
        for i in range(2):
            self.grid.columnconfigure(i, weight=1, uniform="camera")
        self.cameras = []
        self.layout_rows = 0
        self.empty_label = ttk.Label(self.grid, text="Clique em + Adicionar câmera ou Buscar na rede para começar.")
        self.note = tk.StringVar(value="Alimentação não conecta a placa: é necessário firmware de câmera e Wi-Fi configurado.")
        ttk.Label(outer, textvariable=self.note, wraplength=1090).pack(anchor="w", pady=(10, 0))
        self.load_settings()
        root.protocol("WM_DELETE_WINDOW", self.close)
        self.poll_task = root.after(100, self.poll)

    def post(self, event):
        try:
            self.events.put_nowait(event)
        except queue.Full:
            # A interface retoma com os eventos mais recentes após diálogos modais.
            try:
                self.events.get_nowait()
            except queue.Empty:
                pass
            try:
                self.events.put_nowait(event)
            except queue.Full:
                pass

    def load_settings(self):
        urls = [""]
        try:
            config = json.loads((BASE / "config.json").read_text(encoding="utf-8"))
            if not isinstance(config, dict):
                config = {}
            if isinstance(config.get("cameras"), list):
                urls = [url for url in config["cameras"] if isinstance(url, str)]
            if isinstance(config.get("subnet"), str):
                self.subnet.set(config["subnet"])
            if isinstance(config.get("clarear_imagem"), bool):
                self.light_correction.set(config["clarear_imagem"])
        except (OSError, ValueError):
            pass
        for url in urls:
            self.add_camera(url, persist=False)
        self.layout_cameras()

    def resize_grid(self, event=None):
        if self.layout_task is not None:
            self.root.after_cancel(self.layout_task)
        self.layout_task = None
        width = max(1, self.viewport.winfo_width())
        height = max(self.viewport.winfo_height(), self.grid.winfo_reqheight())
        self.viewport.itemconfigure(self.grid_window, width=width, height=height)
        self.viewport.configure(scrollregion=(0, 0, width, height))

    def scroll_cameras(self, event):
        if self.viewport.winfo_containing(event.x_root, event.y_root) is not None:
            # Only scroll when the pointer is inside the camera area.
            widget = self.root.winfo_containing(event.x_root, event.y_root)
            if widget and str(widget).startswith(str(self.viewport)):
                self.viewport.yview_scroll(-int(event.delta / 120), "units")

    def layout_cameras(self):
        for row in range(self.layout_rows):
            self.grid.rowconfigure(row, weight=0, minsize=0, uniform="")
        self.layout_rows = (len(self.cameras) + 1) // 2
        self.empty_label.grid_forget()
        for index, camera in enumerate(self.cameras):
            camera.index = index
            camera.title.configure(text=f"CÂMERA {index + 1:02}")
            camera.box.grid(row=index // 2, column=index % 2, sticky="nsew", padx=6, pady=6)
        for row in range(self.layout_rows):
            self.grid.rowconfigure(row, weight=1, uniform="camera")
        if not self.cameras:
            self.empty_label.grid(row=0, column=0, columnspan=2, pady=30)
        if self.layout_task is not None:
            self.root.after_cancel(self.layout_task)
        self.layout_task = self.root.after_idle(self.resize_grid)

    def configuration_locked(self):
        if self.scanning or self.timer is not None:
            self.note.set("Aguarde a busca ou o teste terminar; clique em Parar para cancelar.")
            return True
        return False

    def update_controls(self):
        state = "disabled" if self.scanning or self.timer is not None else "normal"
        self.add_button.configure(state=state)
        for camera in self.cameras:
            camera.remove_button.configure(state=state)
            camera.connect_button.configure(state=state)

    def add_camera(self, address="", persist=True):
        if persist and self.configuration_locked():
            return None
        camera = CameraPanel(self, len(self.cameras))
        camera.address.set(address)
        self.cameras.append(camera)
        self.layout_cameras()
        if persist:
            self.save_settings()
            self.note.set("Informe o IP da nova câmera e use Conectar no próprio painel.")
            camera.entry.focus_set()
            if self.reveal_task is not None:
                self.root.after_cancel(self.reveal_task)
            self.reveal_task = self.root.after_idle(self.reveal_last_camera)
        return camera

    def reveal_last_camera(self):
        self.reveal_task = None
        self.resize_grid()
        self.viewport.yview_moveto(1.0)

    def remove_camera(self, camera):
        if self.configuration_locked() or camera not in self.cameras:
            return
        camera.stop()
        self.cameras.remove(camera)
        camera.box.destroy()
        self.layout_cameras()
        self.running = any(c.url and not c.stop_event.is_set() for c in self.cameras)
        self.save_settings()
        self.note.set("Câmera removida do monitor. A placa continua ligada normalmente.")

    def connect_camera(self, camera):
        if self.configuration_locked() or camera not in self.cameras:
            return False
        try:
            url = capture_url(camera.address.get())
            for other in self.cameras:
                if other is not camera and other.address.get().strip() and capture_url(other.address.get()) == url:
                    raise ValueError("Este endereço já está em outro painel.")
        except ValueError as exc:
            messagebox.showinfo("Configuração da câmera", str(exc))
            return False
        camera.address.set(url)
        camera.start(url)
        self.running = True
        self.save_settings()
        self.note.set(f"Conectando câmera {camera.index + 1}; as outras leituras continuam.")
        return True

    def save_settings(self):
        try:
            data = {"subnet": self.subnet.get(), "cameras": [c.address.get() for c in self.cameras],
                    "clarear_imagem": self.light_correction.get()}
            (BASE / "config.json").write_text(json.dumps(data, indent=2, ensure_ascii=False), encoding="utf-8")
        except OSError as exc:
            self.note.set(f"Não foi possível salvar os endereços: {exc}")

    def toggle_light_correction(self):
        for camera in self.cameras:
            camera.draw()
        self.save_settings()
        self.note.set("Clareamento suave aplicado no PC." if self.light_correction.get()
                      else "Exibindo a imagem original da câmera.")

    def connect(self):
        if self.scanning:
            self.note.set("Aguarde a busca terminar ou clique em Parar.")
            return False
        try:
            urls = [capture_url(c.address.get()) if c.address.get().strip() else "" for c in self.cameras]
            active = [url for url in urls if url]
            if not active:
                raise ValueError("Informe pelo menos um IP, ou use Buscar na rede.")
            if len(active) != len(set(active)):
                raise ValueError("Há endereços repetidos. Cada painel deve apontar para uma câmera diferente.")
        except ValueError as exc:
            messagebox.showinfo("Configuração das câmeras", str(exc))
            return False
        self.stop()
        self.running = True
        for camera, url in zip(self.cameras, urls):
            camera.start(url)
        self.save_settings()
        self.note.set("Lendo as câmeras em paralelo. Sem resposta não confirma defeito; confira rede, IP e firmware.")
        return True

    def stop(self):
        if self.timer is not None:
            self.root.after_cancel(self.timer)
            self.timer = None
        self.scan_cancel.set()
        self.running = False
        for camera in self.cameras:
            camera.stop()
            camera.entry.configure(state="normal")
            camera.current_ok = False
            camera.state.configure(text="PARADA" if camera.url else "SEM IP", fg=MUTED)
            camera.draw()
        self.note.set("Leitura parada. As estatísticas permanecem disponíveis para exportação.")
        self.update_controls()

    def timed_test(self):
        if self.connect():
            count = sum(bool(c.url) for c in self.cameras)
            self.note.set(f"Teste em andamento: {count} câmeras configuradas serão observadas por 30 segundos.")
            self.timer = self.root.after(30_000, self.finish_test)
            self.update_controls()

    def finish_test(self):
        self.timer = None
        # Fotografa os estados antes de Parar, que marca as imagens como paradas.
        data = self.report()
        self.stop()
        folder = BASE / "relatorios"
        try:
            folder.mkdir(exist_ok=True)
            path = folder / f"teste_{datetime.now():%Y%m%d_%H%M%S}.json"
            path.write_text(json.dumps(data, indent=2, ensure_ascii=False), encoding="utf-8")
            ok = sum(c["quadros_validos"] > 0 for c in data["cameras"])
            configured = sum(bool(c["url"]) for c in data["cameras"])
            self.note.set(f"Teste concluído: {ok}/{configured} câmeras configuradas enviaram JPEG válido. Relatório: {path.name}")
        except OSError as exc:
            messagebox.showerror("Falha ao salvar relatório", str(exc))

    def scan(self):
        if self.scanning or self.running:
            self.note.set("Clique em Parar antes de iniciar outra busca.")
            return
        self.scanning = True
        self.scan_results = []
        self.scan_cancel = threading.Event()
        cancel, subnet = self.scan_cancel, self.subnet.get()
        self.scan_button.configure(state="disabled")
        self.subnet_entry.configure(state="disabled")
        self.update_controls()
        self.note.set(f"Buscando imagens JPEG em {subnet}…")

        def worker():
            try:
                results = scan_network(subnet, lambda url: self.post(("found", url)),
                                       lambda n, total: self.post(("progress", n, total)), cancel)
                self.post(("scan_done", results, cancel.is_set()))
            except Exception as exc:
                self.post(("scan_error", str(exc)))
        threading.Thread(target=worker, daemon=True).start()

    def poll(self):
        if self.closing:
            return
        if getattr(self, "poll_task", None) is not None:
            self.root.after_cancel(self.poll_task)
        self.poll_task = None
        for _ in range(128):
            try:
                event = self.events.get_nowait()
            except queue.Empty:
                break
            kind = event[0]
            if kind in ("frame", "error"):
                _, camera, generation, value = event
                if self.running and camera in self.cameras and generation == camera.generation:
                    camera.update(kind, value)
            elif kind == "found":
                if event[1] not in self.scan_results:
                    self.scan_results.append(event[1])
            elif kind == "progress":
                self.note.set(f"Busca: {event[1]}/{event[2]} endereços · {len(self.scan_results)} endpoints JPEG encontrados")
            elif kind == "diagnostic":
                _, window, widget, output = event
                if window.winfo_exists():
                    widget.configure(state="normal")
                    widget.insert("end", output)
                    widget.configure(state="disabled")
            elif kind in ("scan_done", "scan_error"):
                self.scanning = False
                self.scan_button.configure(state="normal")
                self.subnet_entry.configure(state="normal")
                self.update_controls()
                if kind == "scan_error":
                    self.note.set(event[1])
                else:
                    existing = set()
                    for camera in self.cameras:
                        if camera.address.get().strip():
                            try:
                                existing.add(capture_url(camera.address.get()))
                            except ValueError:
                                pass
                    empty = [c for c in self.cameras if not c.address.get().strip()]
                    for url in event[1]:
                        url = capture_url(url)
                        if url not in existing:
                            if empty:
                                empty.pop(0).address.set(url)
                            else:
                                self.add_camera(url, persist=False)
                            existing.add(url)
                    self.save_settings()
                    if event[2]:
                        self.note.set("Busca cancelada. Os endereços encontrados até aqui foram preservados.")
                    elif event[1]:
                        self.note.set(f"{len(event[1])} endpoints JPEG encontrados. Clique em Conectar para verificar as imagens.")
                    else:
                        self.note.set("Nenhuma câmera JPEG encontrada nesta faixa. Verifique firmware e Wi-Fi; isso não confirma defeito.")
        current = 0
        for camera in self.cameras:
            if camera.current_ok and time.monotonic() - camera.last_tick > 5:
                camera.current_ok = False
                camera.state.configure(text="SEM ATUALIZAÇÃO", fg=AMBER)
                camera.draw()
            current += bool(camera.current_ok)
        self.summary.set(f"{current} / {len(self.cameras)} com imagem atual")
        self.poll_task = self.root.after(100, self.poll)

    def report(self):
        return {"gerado_em": now(), "ipv4_pc": local_addresses(), "faixa_busca": self.subnet.get(),
                "clareamento_no_pc": self.light_correction.get(),
                "nota": "JPEG válido confirma captura/transmissão naquele momento. Ausência de imagem não comprova defeito. Taxa limitada a 2 imagens/s por câmera por este aplicativo.",
                "cameras": [c.report() for c in self.cameras]}

    def export(self):
        path = filedialog.asksaveasfilename(title="Salvar relatório de teste", defaultextension=".json",
                                          initialfile=f"teste_esp32cam_{datetime.now():%Y%m%d_%H%M%S}.json",
                                          filetypes=[("Relatório JSON", "*.json")])
        if path:
            try:
                Path(path).write_text(json.dumps(self.report(), indent=2, ensure_ascii=False), encoding="utf-8")
                self.note.set(f"Relatório salvo: {path}")
            except OSError as exc:
                messagebox.showerror("Falha ao salvar relatório", str(exc))

    def diagnostics(self):
        window = tk.Toplevel(self.root)
        window.title("Conexão das ESP32-CAM")
        window.geometry("800x600")
        text = tk.Text(window, wrap="word", padx=16, pady=16)
        text.pack(fill="both", expand=True)
        text.insert("end", "IPv4 do PC: " + ", ".join(local_addresses()) + "\n\n"
                    "1. As placas precisam de firmware de câmera, não apenas alimentação.\n"
                    "2. Conecte as câmeras ao mesmo Wi-Fi de 2,4 GHz. O PC pode usar cabo no mesmo roteador.\n"
                    "3. Alternativa: hotspot móvel do Windows em 2,4 GHz, com as placas conectadas a ele.\n"
                    "4. Um único adaptador Wi-Fi normalmente não conecta o PC a várias redes AP distintas ao mesmo tempo.\n"
                    "5. A busca exige /capture na porta 80 ou /stream na porta 81. Outros endpoints podem ser informados manualmente.\n"
                    "6. Bluetooth não é usado por este programa.\n\n"
                    "Consulte README.md e firmware/ para preparar placas sem firmware.\n\nConfiguração do Windows:\n")
        text.configure(state="disabled")

        def collect():
            try:
                result = subprocess.run(["ipconfig"], capture_output=True, timeout=10,
                                        creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
                output = result.stdout.decode("oem" if __import__("os").name == "nt" else "utf-8", errors="replace")
            except (OSError, subprocess.TimeoutExpired) as exc:
                output = str(exc)
            self.post(("diagnostic", window, text, output))
        threading.Thread(target=collect, daemon=True).start()

    def close(self):
        self.closing = True
        self.stop()
        self.save_settings()
        for task in (self.poll_task, self.layout_task, self.reveal_task):
            if task is not None:
                self.root.after_cancel(task)
        self.root.destroy()


def main():
    parser = argparse.ArgumentParser(description="Teste local de ESP32-CAM")
    parser.add_argument("--scan", action="store_true", help="Busca na rede sem abrir a interface")
    parser.add_argument("--subnet", default=default_subnet())
    parser.add_argument("--probe", help="Obtém e valida uma imagem de um IP/URL")
    parser.add_argument("--connect", action="store_true", help="Abrir a interface e conectar aos endereços salvos")
    args = parser.parse_args()
    if args.scan:
        try:
            urls = scan_network(args.subnet, print, lambda n, total: None)
            print(f"{len(urls)} endpoints JPEG encontrados.")
        except (ValueError, CameraError) as exc:
            print(str(exc))
            return 2
        return 0
    if args.probe:
        try:
            frame = fetch_frame(capture_url(args.probe))
            print(f"JPEG válido: {frame.image.width}x{frame.image.height}, {frame.elapsed_ms:.0f} ms")
            return 0
        except (ValueError, CameraError) as exc:
            print(str(exc))
            return 2
    try:
        root = tk.Tk()
    except tk.TclError as exc:
        print("Não foi possível iniciar a interface gráfica Tcl/Tk.")
        print("Execute iniciar.bat diretamente no Windows. Se persistir, repare a instalação do Python incluindo Tcl/Tk.")
        print(str(exc))
        return 2
    app = Monitor(root)
    if args.connect:
        root.after(200, app.connect)
    root.mainloop()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
