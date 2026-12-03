"""Inspecao com camera na ferramenta. Leia README_INSPECAO.md antes de usar."""
import datetime as dt
import json
import math
from pathlib import Path
import queue
import sys
import threading
import time
import tkinter as tk
from tkinter import filedialog, messagebox, ttk

import cv2
import numpy as np
import pyrealsense2 as rs
from PIL import Image, ImageTk

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
import ur5_comum as ur

BASE = Path(__file__).resolve().parent / "sessions" / "inspecoes"


def validar_poses(poses):
    if not isinstance(poses, list) or not poses:
        raise ValueError("Add at least one pose.")
    for q in poses:
        if (not isinstance(q, list) or len(q) != 6 or
                any(isinstance(x, bool) or not isinstance(x, (int, float)) or
                    not math.isfinite(x) or abs(x) > 2 * math.pi for x in q)):
            raise ValueError("Each pose must contain six finite joint angles in radians, between -2π and 2π.")


class App:
    def __init__(self, root):
        self.root = root
        root.title("UR5 inspection · RealSense")
        self.poses = []
        self.capturas = []
        self.home = None
        self.fila = queue.Queue()
        self.lock = threading.Lock()
        self.envio_lock = threading.Lock()
        self.frame = None
        self.frame_time = 0
        self.camera_erro = None
        self.encerrar = threading.Event()
        self.parar = threading.Event()
        self.executando = False
        self.ip_ativo = None
        self.thread_freio = None
        self.video = None
        self.ip = tk.StringVar(value=ur.UR_IP)
        self.modo = tk.StringVar(value="Photos")
        self.status = tk.StringVar(value="Opening camera...")
        self.vel = tk.StringVar(value="0.15")
        self.pausa = tk.StringVar(value="1.5")
        self.contagem = tk.StringVar(value="15")
        self.punho_min = tk.StringVar(value="-120")
        self.punho_max = tk.StringVar(value="-30")
        self.punho_passo = tk.StringVar(value="30")
        self.base_passo = tk.StringVar(value="30")
        self.montar()
        threading.Thread(target=self.camera, daemon=True).start()
        root.protocol("WM_DELETE_WINDOW", self.fechar)
        root.after(100, self.atualizar)

    def montar(self):
        painel = ttk.Frame(self.root, padding=10)
        painel.pack(fill="both", expand=True)
        self.preview = ttk.Label(painel, text="Waiting for camera image", anchor="center")
        self.preview.grid(row=0, column=0, rowspan=12, padx=(0, 12), sticky="nsew")
        lado = ttk.Frame(painel)
        lado.grid(row=0, column=1, rowspan=12, sticky="nsew")
        painel.columnconfigure(0, weight=1)
        painel.rowconfigure(0, weight=1)
        for rotulo, var in (("Robot IP", self.ip), ("Speed (rad/s, max. 0.2)", self.vel),
                            ("Wait after stopping (s)", self.pausa), ("Countdown before motion (s)", self.contagem)):
            ttk.Label(lado, text=rotulo).pack(anchor="w")
            ttk.Entry(lado, textvariable=var).pack(fill="x", pady=(0, 5))
        ttk.Label(lado, text="Capture mode").pack(anchor="w")
        ttk.Combobox(lado, textvariable=self.modo, values=("Photos", "Video"), state="readonly").pack(fill="x")
        opcoes = ttk.LabelFrame(lado, text="Dome angles (degrees)", padding=4)
        opcoes.pack(fill="x", pady=4)
        for col, (titulo, var) in enumerate((("Wrist 1 min", self.punho_min), ("Wrist 1 max", self.punho_max),
                                             ("Wrist 1 step", self.punho_passo), ("Base step", self.base_passo))):
            ttk.Label(opcoes, text=titulo).grid(row=0, column=col, padx=2)
            ttk.Entry(opcoes, textvariable=var, width=9).grid(row=1, column=col, padx=2)
        ttk.Label(lado, text="Taught poses (execution order)").pack(anchor="w", pady=(10, 0))
        self.lista = tk.Listbox(lado, width=45, height=9)
        self.lista.pack(fill="both", expand=True)
        for titulo, comando in (("Set current pose as home", self.definir_home), ("Generate dome plan", self.gerar_domo),
                               ("Add current pose", self.adicionar), ("Remove selected pose", self.remover),
                               ("Save poses", self.salvar), ("Load poses", self.carregar),
                               ("Start capture", self.iniciar)):
            ttk.Button(lado, text=titulo, command=comando).pack(fill="x", pady=2)
        tk.Button(lado, text="STOP ROBOT", command=self.stop, bg="#c62828", fg="white",
                  activebackground="#8e1b1b", activeforeground="white",
                  font=("TkDefaultFont", 14, "bold"), height=2).pack(fill="x", pady=8)
        ttk.Label(lado, text="Network stop: use the physical emergency stop in danger.",
                  wraplength=300).pack(anchor="w")
        ttk.Label(painel, textvariable=self.status, wraplength=800).grid(row=12, column=0, columnspan=2, sticky="w", pady=(8, 0))

    def camera(self):
        pipe = rs.pipeline()
        started = False
        try:
            cfg = rs.config()
            cfg.enable_stream(rs.stream.color, 640, 480, rs.format.bgr8, 30)
            pipe.start(cfg)
            started = True
            while not self.encerrar.is_set():
                frames = pipe.wait_for_frames(2000)
                color = frames.get_color_frame()
                if not color:
                    continue
                imagem = np.asanyarray(color.get_data()).copy()
                with self.lock:
                    self.frame = imagem
                    self.frame_time = time.monotonic()
                    if self.video is not None:
                        self.video.write(imagem)
        except Exception as exc:
            with self.lock:
                self.camera_erro = str(exc)
            self.parar.set()
            self.fila.put(f"Camera error: {exc}")
        finally:
            if started:
                pipe.stop()

    def atualizar(self):
        try:
            while True:
                self.status.set(self.fila.get_nowait())
        except queue.Empty:
            pass
        with self.lock:
            frame = None if self.frame is None else self.frame.copy()
        if frame is not None:
            image = Image.fromarray(cv2.cvtColor(frame, cv2.COLOR_BGR2RGB))
            image.thumbnail((640, 480))
            self.photo = ImageTk.PhotoImage(image)
            self.preview.configure(image=self.photo, text="")
        self.root.after(100, self.atualizar)

    def atualizar_lista(self):
        self.lista.delete(0, tk.END)
        for i, q in enumerate(self.poses, 1):
            tipo = "PHOTO" if self.capturas[i - 1] else "MOVE"
            self.lista.insert(tk.END, f"{i:03d} {tipo}: " + ", ".join(f"{math.degrees(x):.1f}°" for x in q))

    def definir_home(self):
        if self.executando:
            return
        try:
            q = ur.ler_juntas(self.ip.get().strip())
            validar_poses([q])
            self.home = q
            self.status.set("Home saved from current robot pose.")
        except Exception as exc:
            messagebox.showerror("Robot", str(exc))

    def gerar_domo(self):
        if self.executando:
            return
        try:
            if self.home is None:
                raise ValueError("First move the robot to home and select Set current pose as home.")
            home = self.home[:]
            if abs(home[0]) > math.radians(2):
                raise ValueError("Home base must be within 2 degrees of 0 for this plan.")
            try:
                minimo, maximo = int(self.punho_min.get()), int(self.punho_max.get())
                passo_punho, passo_base = int(self.punho_passo.get()), int(self.base_passo.get())
            except ValueError:
                raise ValueError("Dome angles and intervals must be whole numbers in degrees.")
            if not -360 <= minimo <= maximo <= 360:
                raise ValueError("Wrist 1 limits must be within -360 to 360 degrees, with min <= max.")
            if not 1 <= passo_punho <= 360 or not 1 <= passo_base <= 360:
                raise ValueError("Angle intervals must be between 1 and 360 degrees.")
            angulos_punho = list(range(minimo, maximo + 1, passo_punho))
            if angulos_punho[-1] != maximo:
                angulos_punho.append(maximo)
            angulos_base = list(range(passo_base, 360, passo_base))
            if len(angulos_punho) * (len(angulos_base) + 1) > 5000:
                raise ValueError("Plan exceeds 5000 capture positions; increase the angle intervals.")
            q = home[:]
            plano, fotos = [], []
            def passo(q, foto=False):
                plano.append(q[:])
                fotos.append(foto)
            passo(home)
            q[4] = home[4] + math.radians(90)
            passo(q)
            for angulo in angulos_punho:
                q[3] = math.radians(angulo)
                q[0] = 0.0
                passo(q, True)
                for base in angulos_base + [360]:
                    q[0] = math.radians(base)
                    passo(q, base < 360)
                q[0] = 0.0
                passo(q)
            q[3] = home[3]
            passo(q)
            q[4] = home[4]
            passo(q)
            passo(home)
            validar_poses(plano)
            self.poses, self.capturas = plano, fotos
            self.atualizar_lista()
            self.status.set(f"Dome draft: {len(plano)} moves, {sum(fotos)} photos. Review all paths and cable turns.")
        except Exception as exc:
            messagebox.showerror("Cannot generate plan", str(exc))

    def adicionar(self):
        if self.executando:
            return
        try:
            q = ur.ler_juntas(self.ip.get().strip())
            validar_poses([q])
            self.poses.append(q)
            self.capturas.append(True)
            self.atualizar_lista()
        except Exception as exc:
            messagebox.showerror("Robot", str(exc))

    def remover(self):
        if not self.executando and self.lista.curselection():
            indice = self.lista.curselection()[0]
            del self.poses[indice]
            del self.capturas[indice]
            self.atualizar_lista()

    def salvar(self):
        if self.executando:
            return
        nome = filedialog.asksaveasfilename(defaultextension=".json", filetypes=[("JSON", "*.json")])
        if nome:
            Path(nome).write_text(json.dumps({"juntas_rad": self.poses, "capturas": self.capturas}, indent=2), encoding="utf-8")

    def carregar(self):
        if self.executando:
            return
        nome = filedialog.askopenfilename(filetypes=[("JSON", "*.json")])
        if nome:
            try:
                dados = json.loads(Path(nome).read_text(encoding="utf-8"))
                poses = dados["juntas_rad"]
                validar_poses(poses)
                capturas = dados.get("capturas", [True] * len(poses))
                if not isinstance(capturas, list) or len(capturas) != len(poses) or any(type(v) is not bool for v in capturas):
                    raise ValueError("Invalid capture flags.")
                self.poses = poses
                self.capturas = capturas
                self.atualizar_lista()
            except Exception as exc:
                messagebox.showerror("Invalid file", str(exc))

    def iniciar(self):
        if self.executando:
            return
        try:
            validar_poses(self.poses)
            vel, pausa = float(self.vel.get()), float(self.pausa.get())
            contagem = int(self.contagem.get())
            if not 0 <= contagem <= 300:
                raise ValueError("Countdown must be between 0 and 300 seconds.")
            if not math.isfinite(vel) or not 0 < vel <= 0.2 or not math.isfinite(pausa) or not 0 <= pausa <= 30:
                raise ValueError("Speed must be greater than 0 and at most 0.2 rad/s; wait must be between 0 and 30 s.")
            with self.lock:
                if self.camera_erro or self.frame is None or time.monotonic() - self.frame_time > 2:
                    raise ValueError("Camera unavailable or no recent frames.")
            ip, modo = self.ip.get().strip(), self.modo.get()
            pronto, motivo = ur.verificar_pronto(ip)
            if pronto is not True:
                raise ValueError("Robot is not ready or its status is unavailable. Controller detail: " + motivo)
            if not messagebox.askokcancel("Confirm motion", "The robot will move through the poses in order. Confirm that the entire path, mount and cable are clear and the physical emergency stop is accessible."):
                return
            self.parar.clear()
            self.executando = True
            self.ip_ativo = ip
            threading.Thread(target=self.executar, args=(ip, modo, vel, pausa, [q[:] for q in self.poses], self.capturas[:], contagem), daemon=True).start()
        except Exception as exc:
            messagebox.showerror("Unable to start", str(exc))

    def frear(self, ip):
        try:
            ur.enviar_script("def parar_inspecao():\n  stopj(1.0)\nend\n", ip, silencioso=True, espera=0)
        except Exception as exc:
            self.fila.put(f"Failed to send stop: {exc}. Use the physical stop.")

    def stop(self):
        self.parar.set()
        ip = self.ip_ativo if self.executando else self.ip.get().strip()
        def freio():
            with self.envio_lock:
                self.frear(ip)
        if self.thread_freio is None or not self.thread_freio.is_alive():
            self.thread_freio = threading.Thread(target=freio, daemon=True)
            self.thread_freio.start()
        self.status.set("Stop requested; use physical emergency stop in danger.")

    def executar(self, ip, modo, vel, pausa, poses, capturas, contagem):
        pasta = None
        registros = []
        resultado = "interrupted"
        try:
            BASE.mkdir(parents=True, exist_ok=True)
            pasta = BASE / dt.datetime.now().strftime("%Y%m%d_%H%M%S_%f")
            pasta.mkdir()
            for restante in range(contagem, 0, -1):
                self.fila.put(f"Starting motion in {restante} s. Leave the scene now.")
                if self.parar.wait(1):
                    return
            with ur.LeitorRT(ip, timeout=3) as leitor:
                for i, alvo in enumerate(poses, 1):
                    if self.parar.is_set():
                        break
                    pronto, motivo = ur.verificar_pronto(ip)
                    if pronto is not True:
                        raise RuntimeError("Robot is not ready or its status is unavailable. Controller detail: " + motivo)
                    self.fila.put(f"Moving to pose {i}/{len(poses)}...")
                    with self.envio_lock:
                        if self.parar.is_set():
                            break
                        script = f"def inspecao():\n  movej([{ur.formatar_juntas(alvo)}], a=0.2, v={vel:.4f})\nend\n"
                        ur.enviar_script(script, ip, silencioso=True, espera=0)
                    inicio = time.monotonic()
                    estavel = None
                    while not self.parar.is_set():
                        estado = leitor.ler()
                        agora = time.monotonic()
                        with self.lock:
                            if self.camera_erro or agora - self.frame_time > 3:
                                raise RuntimeError("Camera stopped providing frames.")
                        erro = max(abs(a - b) for a, b in zip(estado["q"], alvo))
                        if erro < 0.01:
                            estavel = estavel or agora
                            if agora - estavel >= 1.0:
                                break
                        else:
                            estavel = None
                        if agora - inicio > 180:
                            raise TimeoutError("Robot did not reach the pose within 180 s.")
                    if self.parar.is_set() or self.parar.wait(pausa):
                        break
                    pronto, motivo = ur.verificar_pronto(ip)
                    if pronto is not True:
                        raise RuntimeError("Robot is not ready or its status is unavailable. Controller detail: " + motivo)
                    estado = leitor.ler()
                    if max(abs(a - b) for a, b in zip(estado["q"], alvo)) >= 0.01:
                        raise RuntimeError("Robot moved away from the pose before capture.")
                    if modo == "Video" and i == 1:
                        writer = cv2.VideoWriter(str(pasta / "video.mp4"), cv2.VideoWriter_fourcc(*"mp4v"), 30, (640, 480))
                        if not writer.isOpened():
                            writer.release()
                            raise RuntimeError("Unable to open MP4 file.")
                        with self.lock:
                            self.video = writer
                    if not capturas[i - 1]:
                        continue
                    with self.lock:
                        if self.camera_erro or time.monotonic() - self.frame_time > 2:
                            raise RuntimeError("No recent camera frame available for capture.")
                        frame = self.frame.copy()
                    nome = None
                    if modo == "Photos":
                        nome = f"foto_{i:03d}.png"
                        if not cv2.imwrite(str(pasta / nome), frame):
                            raise RuntimeError("Failed to save photo.")
                    registros.append({"indice": i, "arquivo": nome, "hora": dt.datetime.now().astimezone().isoformat(), "juntas_rad": estado["q"], "tcp": estado["tcp"]})
                    self.fila.put(f"Pose {i}/{len(poses)} captured.")
                else:
                    resultado = "completed"
        except Exception as exc:
            resultado = f"error: {exc}"
            self.parar.set()
            with self.envio_lock:
                self.frear(ip)
        finally:
            if self.parar.is_set():
                with self.envio_lock:
                    self.frear(ip)
            if self.thread_freio is not None:
                self.thread_freio.join()
                self.thread_freio = None
            with self.lock:
                if self.video is not None:
                    self.video.release()
                    self.video = None
            if pasta:
                try:
                    (pasta / "meta.json").write_text(json.dumps({"resultado": resultado, "modo": modo, "ip": ip, "poses_planejadas_rad": poses, "capturas": capturas, "registros": registros}, indent=2, ensure_ascii=False), encoding="utf-8")
                except Exception as exc:
                    resultado += f"; failed to save metadata: {exc}"
            self.executando = False
            self.fila.put(f"Capture {resultado}. Folder: {pasta}")

    def fechar(self):
        if self.executando:
            self.stop()
            self.status.set("Waiting for capture to finish...")
            self.root.after(200, self.fechar_quando_pronto)
        else:
            self.encerrar.set()
            self.root.destroy()

    def fechar_quando_pronto(self):
        if self.executando:
            self.root.after(200, self.fechar_quando_pronto)
        else:
            self.encerrar.set()
            self.root.destroy()


if __name__ == "__main__":
    janela = tk.Tk()
    App(janela)
    janela.mainloop()
