"""Inspecao com camera na ferramenta. Leia README_INSPECAO.md antes de usar."""
import copy
import datetime as dt
import json
import math
from pathlib import Path
import queue
import shutil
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
import perfil_camera as pc
import ur5_comum as ur

BASE = Path(__file__).resolve().parent / "sessions" / "inspecoes"

MODO_FOTOS = "Photos"
MODO_CLIPES = "Clips (.db3 per stop)"
MODO_VIDEO = "Video (continuous MP4)"
MODOS = (MODO_FOTOS, MODO_CLIPES, MODO_VIDEO)

# Campos editaveis do perfil: (grupo, campo, rotulo, tipo, escolhas).
# Tipos: bool, int, float, float_opt (vazio = nulo) e escolha.
CAMPOS_PERFIL = (
    ("Depth stream", (
        ("depth", "ativo", "Enabled", "bool", None),
        ("depth", "largura", "Width", "int", None),
        ("depth", "altura", "Height", "int", None),
        ("depth", "fps", "FPS", "int", None),
    )),
    ("Color stream", (
        ("cor", "ativo", "Enabled", "bool", None),
        ("cor", "largura", "Width", "int", None),
        ("cor", "altura", "Height", "int", None),
        ("cor", "fps", "FPS", "int", None),
        ("cor", "formato", "Format", "escolha", tuple(sorted(pc.FORMATOS_COR))),
    )),
    ("Infrared stream", (
        ("infravermelho", "ativo", "Enabled", "bool", None),
        ("infravermelho", "indice", "Imager (1 left, 2 right)", "int", None),
        ("infravermelho", "largura", "Width", "int", None),
        ("infravermelho", "altura", "Height", "int", None),
        ("infravermelho", "fps", "FPS", "int", None),
    )),
    ("Motion module (IMU)", (
        ("imu", "ativo", "Enabled", "bool", None),
        ("imu", "accel_hz", "Accelerometer (Hz)", "int", None),
        ("imu", "gyro_hz", "Gyroscope (Hz)", "int", None),
    )),
    ("Stereo module options", (
        ("opcoes_depth", "visual_preset", "Visual preset", "escolha",
         tuple(sorted(pc.PRESETS))),
        ("opcoes_depth", "emissor", "IR emitter (laser) on", "bool", None),
        ("opcoes_depth", "laser_power", "Laser power (0 to 360)", "float", None),
        ("opcoes_depth", "auto_exposure", "Auto exposure", "bool", None),
        ("opcoes_depth", "exposicao_us", "Manual exposure (us)", "float_opt", None),
    )),
    ("Color options", (
        ("opcoes_cor", "auto_exposure", "Auto exposure", "bool", None),
        ("opcoes_cor", "exposicao_us", "Manual exposure (us)", "float_opt", None),
        ("opcoes_cor", "auto_white_balance", "Auto white balance", "bool", None),
        ("opcoes_cor", "power_line_frequency", "Power line frequency", "escolha",
         tuple(pc.REDE_ELETRICA)),
    )),
    ("Depth auto-exposure ROI", (
        ("roi_depth", "ativo", "Use ROI", "bool", None),
        ("roi_depth", "min_x", "min x", "int", None),
        ("roi_depth", "max_x", "max x", "int", None),
        ("roi_depth", "min_y", "min y", "int", None),
        ("roi_depth", "max_y", "max y", "int", None),
    )),
    ("Recording per stop", (
        ("gravacao", "descartar_s", "Settle before recording (s)", "float", None),
        ("gravacao", "duracao_s", "Clip length (s)", "float", None),
    )),
)


def validar_poses(poses):
    if not isinstance(poses, list) or not poses:
        raise ValueError("Add at least one pose.")
    for q in poses:
        if (not isinstance(q, list) or len(q) != 6 or
                any(isinstance(x, bool) or not isinstance(x, (int, float)) or
                    not math.isfinite(x) or abs(x) > 2 * math.pi for x in q)):
            raise ValueError("Each pose must contain six finite joint angles in radians, between -2π and 2π.")


def espaco_livre_gb():
    """Espaco livre no disco das sessoes. Zero se nem isso der para medir."""
    caminho = BASE
    while not caminho.exists() and caminho != caminho.parent:
        caminho = caminho.parent
    try:
        return shutil.disk_usage(caminho).free / 1e9
    except OSError:
        return 0.0


def marcador():
    """Um instante nos dois relogios: monotonic para medir intervalos, relogio de
    parede para casar com uma gravacao feita por outro programa."""
    return {"t_mono": time.monotonic(), "hora": dt.datetime.now().astimezone().isoformat()}


def quadro_preview(conjunto, perfil, colorizador):
    """Imagem BGR para a tela: cor se houver, senao profundidade colorida, senao IR."""
    if perfil["cor"]["ativo"]:
        quadro = conjunto.get_color_frame()
        if not quadro:
            return None
        dados = np.asanyarray(quadro.get_data())
        if perfil["cor"]["formato"] == "yuyv":
            dados = dados.reshape(perfil["cor"]["altura"], perfil["cor"]["largura"], 2)
            return cv2.cvtColor(dados, cv2.COLOR_YUV2BGR_YUY2)
        return dados.copy()
    if perfil["depth"]["ativo"]:
        quadro = conjunto.get_depth_frame()
        if not quadro:
            return None
        return np.asanyarray(colorizador.colorize(quadro).get_data()).copy()
    quadro = conjunto.get_infrared_frame(perfil["infravermelho"]["indice"])
    if not quadro:
        return None
    return cv2.cvtColor(np.asanyarray(quadro.get_data()), cv2.COLOR_GRAY2BGR)


class EditorPerfil(tk.Toplevel):
    """Janela com todos os campos do perfil de camera."""

    def __init__(self, pai, perfil, aplicar):
        super().__init__(pai)
        self.title("Camera profile")
        self.perfil = copy.deepcopy(perfil)
        self.aplicar = aplicar
        self.vars = {}
        quadro = ttk.Frame(self, padding=10)
        quadro.pack(fill="both", expand=True)
        ttk.Label(quadro, text="Profile name").grid(row=0, column=0, sticky="w")
        self.nome = tk.StringVar(value=self.perfil["nome"])
        ttk.Entry(quadro, textvariable=self.nome, width=50).grid(row=0, column=1, columnspan=3, sticky="we")
        linha, coluna = 1, 0
        for titulo, campos in CAMPOS_PERFIL:
            bloco = ttk.LabelFrame(quadro, text=titulo, padding=6)
            bloco.grid(row=linha, column=coluna, sticky="nwe", padx=4, pady=4)
            for i, (grupo, campo, rotulo, tipo, escolhas) in enumerate(campos):
                valor = self.perfil[grupo][campo]
                if tipo == "bool":
                    var = tk.BooleanVar(value=bool(valor))
                    ttk.Checkbutton(bloco, text=rotulo, variable=var).grid(row=i, column=0, columnspan=2, sticky="w")
                elif tipo == "escolha":
                    if campo == "power_line_frequency":
                        texto = next((k for k, v in pc.REDE_ELETRICA.items() if v == valor), "auto")
                    else:
                        texto = str(valor)
                    var = tk.StringVar(value=texto)
                    ttk.Label(bloco, text=rotulo).grid(row=i, column=0, sticky="w")
                    ttk.Combobox(bloco, textvariable=var, values=escolhas, state="readonly",
                                 width=16).grid(row=i, column=1, sticky="we", padx=(6, 0))
                else:
                    var = tk.StringVar(value="" if valor is None else str(valor))
                    ttk.Label(bloco, text=rotulo).grid(row=i, column=0, sticky="w")
                    ttk.Entry(bloco, textvariable=var, width=18).grid(row=i, column=1, sticky="we", padx=(6, 0))
                self.vars[(grupo, campo)] = (var, tipo, rotulo)
            coluna += 1
            if coluna == 4:
                coluna, linha = 0, linha + 1
        botoes = ttk.Frame(quadro, padding=(0, 8, 0, 0))
        botoes.grid(row=linha + 1, column=0, columnspan=4, sticky="we")
        ttk.Button(botoes, text="Use this profile", command=self.usar).pack(side="left")
        ttk.Button(botoes, text="Save to file...", command=self.salvar).pack(side="left", padx=6)
        ttk.Button(botoes, text="Cancel", command=self.destroy).pack(side="right")
        ttk.Label(quadro, text="Changing a stream or an option reopens the camera. "
                               "The depth ROI is in pixels of the depth resolution and only "
                               "makes sense while the framing does not change.",
                  wraplength=700).grid(row=linha + 2, column=0, columnspan=4, sticky="w", pady=(8, 0))
        self.transient(pai)
        self.grab_set()

    def coletar(self):
        perfil = copy.deepcopy(self.perfil)
        perfil["nome"] = self.nome.get().strip() or "sem nome"
        for (grupo, campo), (var, tipo, rotulo) in self.vars.items():
            bruto = var.get()
            try:
                if tipo == "bool":
                    perfil[grupo][campo] = bool(bruto)
                elif tipo == "escolha":
                    perfil[grupo][campo] = (pc.REDE_ELETRICA[bruto]
                                            if campo == "power_line_frequency" else bruto)
                elif tipo == "float_opt":
                    texto = str(bruto).strip()
                    perfil[grupo][campo] = None if texto in ("", "none", "null") else float(texto)
                elif tipo == "int":
                    perfil[grupo][campo] = int(str(bruto).strip())
                else:
                    perfil[grupo][campo] = float(str(bruto).strip())
            except (ValueError, KeyError):
                esperado = "a whole number" if tipo == "int" else "a number"
                raise ValueError(f"{rotulo} ({grupo}): {esperado} was expected, "
                                 f"and '{bruto}' was given.")
        return pc.validar_perfil(perfil)

    def usar(self):
        try:
            self.aplicar(self.coletar(), None)
        except ValueError as exc:
            messagebox.showerror("Invalid profile", str(exc), parent=self)
            return
        self.destroy()

    def salvar(self):
        try:
            perfil = self.coletar()
        except ValueError as exc:
            messagebox.showerror("Invalid profile", str(exc), parent=self)
            return
        pc.PASTA_PERFIS.mkdir(parents=True, exist_ok=True)
        nome = filedialog.asksaveasfilename(parent=self, defaultextension=".json",
                                            initialdir=str(pc.PASTA_PERFIS),
                                            filetypes=[("JSON", "*.json")])
        if not nome:
            return
        try:
            pc.salvar_perfil(nome, perfil)
        except (OSError, ValueError) as exc:
            messagebox.showerror("Cannot save profile", str(exc), parent=self)
            return
        self.aplicar(perfil, Path(nome))
        self.destroy()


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
        self.freio_lock = threading.Lock()
        self.frame = None
        self.frame_time = 0
        self.quadros_total = 0
        self.camera_erro = None
        self.encerrar = threading.Event()
        self.parar = threading.Event()
        self.executando = False
        self.ip_ativo = None
        self.thread_freio = None
        self.thread_camera = None
        self.video = None
        # Estado lido pela thread da camera. Variaveis do Tkinter nao podem ser
        # lidas fora da thread da interface, por isso o espelho aqui.
        self.perfil = copy.deepcopy(pc.PERFIL_PADRAO)
        self.perfil_arquivo = None
        self.perfil_aplicado = None
        self.perfil_editado = False
        self.externo_ativo = False
        self.geracao = 0
        self.pedido = None
        self.ip = tk.StringVar(value=ur.UR_IP)
        self.modo = tk.StringVar(value=MODO_FOTOS)
        self.status = tk.StringVar(value="Opening camera...")
        self.vel = tk.StringVar(value="0.15")
        self.pausa = tk.StringVar(value="1.5")
        self.contagem = tk.StringVar(value="15")
        self.punho_min = tk.StringVar(value="-120")
        self.punho_max = tk.StringVar(value="-30")
        self.punho_passo = tk.StringVar(value="30")
        self.base_passo = tk.StringVar(value="30")
        self.perfil_nome = tk.StringVar()
        self.externo = tk.BooleanVar(value=False)
        self.resumo_perfil = tk.StringVar()
        self.montar()
        self.carregar_perfil_inicial()
        self.garantir_thread_camera()
        root.protocol("WM_DELETE_WINDOW", self.fechar)
        root.after(100, self.atualizar)

    # ------------------------------------------------------------
    # INTERFACE
    # ------------------------------------------------------------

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
        self.combo_modo = ttk.Combobox(lado, textvariable=self.modo, values=MODOS, state="readonly")
        self.combo_modo.pack(fill="x")
        camera = ttk.LabelFrame(lado, text="Camera profile", padding=4)
        camera.pack(fill="x", pady=4)
        self.combo_perfil = ttk.Combobox(camera, textvariable=self.perfil_nome, state="readonly")
        self.combo_perfil.pack(fill="x")
        self.combo_perfil.bind("<<ComboboxSelected>>", lambda _e: self.trocar_perfil())
        ttk.Label(camera, textvariable=self.resumo_perfil, wraplength=290,
                  foreground="#444").pack(anchor="w", pady=(4, 0))
        linha = ttk.Frame(camera)
        linha.pack(fill="x", pady=(4, 0))
        ttk.Button(linha, text="Edit profile...", command=self.editar_perfil).pack(side="left")
        ttk.Button(linha, text="Reopen camera", command=self.reabrir_camera).pack(side="left", padx=4)
        ttk.Checkbutton(camera, text="Recording by RealSense Viewer (this app does not open the camera)",
                        variable=self.externo, command=self.trocar_externo).pack(anchor="w", pady=(4, 0))
        opcoes = ttk.LabelFrame(lado, text="Dome angles (degrees)", padding=4)
        opcoes.pack(fill="x", pady=4)
        for col, (titulo, var) in enumerate((("Wrist 1 min", self.punho_min), ("Wrist 1 max", self.punho_max),
                                             ("Wrist 1 step", self.punho_passo), ("Base step", self.base_passo))):
            ttk.Label(opcoes, text=titulo).grid(row=0, column=col, padx=2)
            ttk.Entry(opcoes, textvariable=var, width=9).grid(row=1, column=col, padx=2)
        ttk.Label(lado, text="Taught poses (execution order)").pack(anchor="w", pady=(10, 0))
        self.lista = tk.Listbox(lado, width=45, height=7)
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

    def atualizar(self):
        try:
            while True:
                self.status.set(self.fila.get_nowait())
        except queue.Empty:
            pass
        with self.lock:
            frame = None if self.frame is None else self.frame.copy()
            externo = self.externo_ativo
        if externo:
            self.preview.configure(image="", text="Camera is left to the RealSense Viewer.\n"
                                                  "No preview and no recording in this app.")
        elif frame is not None:
            image = Image.fromarray(cv2.cvtColor(frame, cv2.COLOR_BGR2RGB))
            image.thumbnail((640, 480))
            self.photo = ImageTk.PhotoImage(image)
            self.preview.configure(image=self.photo, text="")
        self.root.after(100, self.atualizar)

    def atualizar_lista(self):
        self.lista.delete(0, tk.END)
        for i, q in enumerate(self.poses, 1):
            tipo = "CAPTURE" if self.capturas[i - 1] else "MOVE"
            self.lista.insert(tk.END, f"{i:03d} {tipo}: " + ", ".join(f"{math.degrees(x):.1f}°" for x in q))

    # ------------------------------------------------------------
    # PERFIL DE CAMERA
    # ------------------------------------------------------------

    def carregar_perfil_inicial(self):
        arquivos = pc.listar_perfis()
        self.combo_perfil.configure(values=[a.stem for a in arquivos])
        for arquivo in arquivos:
            try:
                perfil = pc.carregar_perfil(arquivo)
            except (OSError, ValueError, json.JSONDecodeError) as exc:
                self.fila.put(f"Profile {arquivo.name} ignored: {exc}")
                continue
            self.aplicar_perfil(perfil, arquivo, reabrir=False)
            return
        self.fila.put(f"No usable profile in {pc.PASTA_PERFIS}; using the built-in defaults.")
        self.aplicar_perfil(copy.deepcopy(pc.PERFIL_PADRAO), None, reabrir=False)

    def aplicar_perfil(self, perfil, arquivo, reabrir=True):
        perfil = pc.validar_perfil(perfil)
        with self.lock:
            self.perfil = perfil
            self.perfil_aplicado = None
            if reabrir:
                self.camera_erro = None
                self.frame = None
                self.geracao += 1
        self.perfil_arquivo = arquivo
        self.perfil_editado = arquivo is None
        if arquivo is not None:
            self.combo_perfil.configure(values=[a.stem for a in pc.listar_perfis()])
            self.perfil_nome.set(arquivo.stem)
        self.resumo_perfil.set(("modified, not saved · " if self.perfil_editado else "") +
                               pc.resumo(perfil))
        if reabrir:
            self.garantir_thread_camera()
            self.fila.put(f"Profile applied: {perfil['nome']}. Reopening the camera.")

    def trocar_perfil(self):
        if self.executando:
            self.fila.put("Cannot change the profile during a capture.")
            return
        caminho = pc.PASTA_PERFIS / f"{self.perfil_nome.get()}.json"
        try:
            self.aplicar_perfil(pc.carregar_perfil(caminho), caminho)
        except (OSError, ValueError, json.JSONDecodeError) as exc:
            messagebox.showerror("Invalid profile", str(exc))

    def editar_perfil(self):
        if self.executando:
            return
        with self.lock:
            perfil = copy.deepcopy(self.perfil)
        EditorPerfil(self.root, perfil, self.aplicar_perfil)

    def reabrir_camera(self):
        if self.executando:
            return
        with self.lock:
            perfil = copy.deepcopy(self.perfil)
        self.aplicar_perfil(perfil, self.perfil_arquivo)

    def trocar_externo(self):
        if self.executando:
            self.externo.set(self.externo_ativo)
            self.fila.put("Cannot change the recording source during a capture.")
            return
        with self.lock:
            self.externo_ativo = self.externo.get()
            self.camera_erro = None
            self.frame = None
            self.geracao += 1
        estado = "disabled" if self.externo_ativo else "readonly"
        self.combo_modo.configure(state=estado)
        self.combo_perfil.configure(state=estado)
        self.garantir_thread_camera()
        if self.externo_ativo:
            self.fila.put("Camera left to the RealSense Viewer. This app only logs the stop "
                          "times in meta.json; start and stop the recording in the Viewer.")
        else:
            self.fila.put("Camera handled by this app again.")

    # ------------------------------------------------------------
    # CAMERA
    # ------------------------------------------------------------

    def garantir_thread_camera(self):
        if self.thread_camera is None or not self.thread_camera.is_alive():
            self.thread_camera = threading.Thread(target=self.camera, daemon=True)
            self.thread_camera.start()

    def camera(self):
        """Abre o pipeline conforme o perfil e o reabre quando o estado muda.

        Um pedido de gravacao exige reabrir: enable_record_to_file e definido no
        rs.config, antes do start, logo cada clipe e uma sessao de pipeline.
        """
        while not self.encerrar.is_set():
            with self.lock:
                geracao = self.geracao
                externo = self.externo_ativo
                perfil = copy.deepcopy(self.perfil)
                pedido = self.pedido
            if externo:
                self.encerrar.wait(0.2)
                continue
            erro = None
            try:
                self.sessao_camera(geracao, perfil, pedido)
            except Exception as exc:
                erro = str(exc)
            if pedido is not None:
                pedido["erro"] = erro
                with self.lock:
                    if self.pedido is pedido:
                        self.pedido = None
                pedido["pronto"].set()
            if erro is not None:
                with self.lock:
                    self.camera_erro = erro
                self.parar.set()
                self.fila.put(f"Camera error: {erro}. Fix it and select Reopen camera.")
                return

    def sessao_camera(self, geracao, perfil, pedido):
        config = rs.config()
        pc.habilitar_streams(config, perfil)
        if pedido is not None:
            config.enable_record_to_file(pedido["caminho"])
        pipe = rs.pipeline()
        perfil_ativo = pipe.start(config)
        try:
            dispositivo = perfil_ativo.get_device()
            info = pc.aplicar_opcoes(dispositivo, perfil)
            info["dispositivo"] = pc.informacao_dispositivo(dispositivo)
            aviso = pc.aplicar_roi(dispositivo, perfil)
            if aviso:
                info["avisos"].append(aviso)
            for texto in info["avisos"]:
                self.fila.put(f"Camera profile: {texto}")
            with self.lock:
                self.perfil_aplicado = info
            colorizador = rs.colorizer() if perfil["depth"]["ativo"] else None
            if pedido is not None:
                pedido["inicio"] = marcador()
                pedido["dispositivo"] = info["dispositivo"]
            quadros = 0
            while not self.encerrar.is_set():
                conjunto = pipe.wait_for_frames(5000)
                imagem = quadro_preview(conjunto, perfil, colorizador)
                if imagem is not None:
                    quadros += 1
                    with self.lock:
                        self.frame = imagem
                        self.frame_time = time.monotonic()
                        self.quadros_total += 1
                        if self.video is not None:
                            self.video.write(imagem)
                with self.lock:
                    if self.geracao != geracao:
                        return
                    if pedido is None and self.pedido is not None:
                        return
                    if pedido is not None and self.pedido is not pedido:
                        return
                if pedido is not None and time.monotonic() - pedido["inicio"]["t_mono"] >= pedido["duracao"]:
                    pedido["completo"] = True
                    return
        finally:
            pipe.stop()
            if pedido is not None:
                pedido["fim"] = marcador()
                pedido["quadros"] = quadros

    def gravar_clipe(self, pasta, indice, duracao, descartar):
        """Grava um .db3 da parada atual. Devolve o registro do clipe."""
        sub = pasta / f"pose_{indice:03d}"
        sub.mkdir(parents=True, exist_ok=True)
        caminho = sub / "video.db3"
        if caminho.exists():
            raise RuntimeError(f"{caminho} already exists.")
        pedido = {"caminho": str(caminho), "duracao": descartar + duracao,
                  "pronto": threading.Event(), "erro": None, "completo": False,
                  "quadros": 0, "inicio": None, "fim": None, "dispositivo": None}
        with self.lock:
            if self.camera_erro:
                raise RuntimeError(f"Camera unavailable: {self.camera_erro}")
            if self.pedido is not None:
                raise RuntimeError("Another clip is still being recorded.")
            self.pedido = pedido
        limite = time.monotonic() + pedido["duracao"] + 60
        while not pedido["pronto"].wait(0.1):
            if self.parar.is_set() or time.monotonic() > limite:
                with self.lock:
                    if self.pedido is pedido:
                        self.pedido = None
                pedido["pronto"].wait(10)
                break
        if pedido["erro"]:
            raise RuntimeError(pedido["erro"])
        if not pedido["completo"] and not self.parar.is_set():
            raise TimeoutError("Clip recording did not finish in time.")
        return {"arquivo": str(Path(pedido["caminho"]).relative_to(pasta)).replace("\\", "/"),
                "duracao_pedida_s": duracao, "descartar_s": descartar,
                "quadros_preview": pedido["quadros"], "completo": pedido["completo"],
                "inicio": pedido["inicio"], "fim": pedido["fim"]}

    def esperar_quadros(self, quantidade=5, limite=60):
        """
        Espera o pipeline de preview voltar a entregar quadros.

        Usado depois de cada clipe, antes de mandar o robo andar de novo:
        rs.pipeline.start() nao devolve o GIL enquanto abre, entao a janela
        inteira (o botao de parada incluido) fica travada durante a abertura.
        Melhor que isso aconteca com o robo parado. Devolve None ou o motivo.
        """
        with self.lock:
            alvo = self.quadros_total + quantidade
        fim = time.monotonic() + limite
        while time.monotonic() < fim:
            if self.parar.is_set():
                return None
            with self.lock:
                if self.camera_erro:
                    return f"Camera error: {self.camera_erro}"
                if self.quadros_total >= alvo:
                    return None
            time.sleep(0.05)
        return "The camera did not resume delivering frames after the clip."

    def estado_camera(self, idade_maxima):
        """Mensagem de erro se a camera deveria estar entregando quadros e nao esta."""
        with self.lock:
            if self.externo_ativo:
                return None
            if self.camera_erro:
                return f"Camera error: {self.camera_erro}"
            if self.frame is None or time.monotonic() - self.frame_time > idade_maxima:
                return "Camera unavailable or no recent frames."
        return None

    # ------------------------------------------------------------
    # POSES
    # ------------------------------------------------------------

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
            self.status.set(f"Dome draft: {len(plano)} moves, {sum(fotos)} captures. Review all paths and cable turns.")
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

    # ------------------------------------------------------------
    # EXECUCAO
    # ------------------------------------------------------------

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
            problema = self.estado_camera(2)
            if problema:
                raise ValueError(problema)
            with self.lock:
                externo = self.externo_ativo
                perfil = copy.deepcopy(self.perfil)
            modo = "External (RealSense Viewer)" if externo else self.modo.get()
            ip = self.ip.get().strip()
            if externo:
                aviso = ("Recording is left to the RealSense Viewer. This app will only move the "
                         "robot and log the stop times. Start the recording in the Viewer first.\n\n")
            elif modo == MODO_CLIPES:
                segundos = perfil["gravacao"]["descartar_s"] + perfil["gravacao"]["duracao_s"]
                clipes = sum(self.capturas)
                gb = pc.taxa_mb_s(perfil) * segundos / 1000
                aviso = (f"One .db3 clip per capture pose: {segundos:.1f} s each "
                         f"({perfil['gravacao']['descartar_s']:.1f} s settle + "
                         f"{perfil['gravacao']['duracao_s']:.1f} s recorded), "
                         f"{clipes} clips.\n\nThe streams are recorded raw, with no "
                         f"compression: about {gb:.2f} GB per clip and {gb * clipes:.1f} GB "
                         f"in total, against {espaco_livre_gb():.1f} GB free on this disk.\n\n")
            else:
                aviso = ""
            pronto, motivo = ur.verificar_pronto(ip)
            if pronto is not True:
                raise ValueError("Robot is not ready or its status is unavailable. Controller detail: " + motivo)
            if not messagebox.askokcancel("Confirm motion", aviso +
                    "The robot will move through the poses in order. Confirm that the entire path, mount and cable are clear and the physical emergency stop is accessible."):
                return
            self.parar.clear()
            self.executando = True
            self.ip_ativo = ip
            threading.Thread(target=self.executar,
                             args=(ip, modo, vel, pausa, [q[:] for q in self.poses],
                                   self.capturas[:], contagem, perfil, externo),
                             daemon=True).start()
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
        # A thread e publicada em self.thread_freio DEPOIS de start(): quem
        # espera por ela no fim da captura nao pode encontra-la ainda parada.
        with self.freio_lock:
            if self.thread_freio is None or not self.thread_freio.is_alive():
                thread = threading.Thread(target=freio, daemon=True)
                thread.start()
                self.thread_freio = thread
        self.status.set("Stop requested; use physical emergency stop in danger.")

    def executar(self, ip, modo, vel, pausa, poses, capturas, contagem, perfil, externo):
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
                        problema = self.estado_camera(3)
                        if problema:
                            raise RuntimeError(problema)
                        erro = max(abs(a - b) for a, b in zip(estado["q"], alvo))
                        if erro < 0.01:
                            estavel = estavel or agora
                            if agora - estavel >= 1.0:
                                break
                        else:
                            estavel = None
                        if agora - inicio > 180:
                            raise TimeoutError("Robot did not reach the pose within 180 s.")
                    if self.parar.is_set():
                        break
                    chegada = marcador()
                    if self.parar.wait(pausa):
                        break
                    pronto, motivo = ur.verificar_pronto(ip)
                    if pronto is not True:
                        raise RuntimeError("Robot is not ready or its status is unavailable. Controller detail: " + motivo)
                    estado = leitor.ler()
                    if max(abs(a - b) for a, b in zip(estado["q"], alvo)) >= 0.01:
                        raise RuntimeError("Robot moved away from the pose before capture.")
                    if modo == MODO_VIDEO and i == 1:
                        self.abrir_video(pasta)
                    if not capturas[i - 1]:
                        continue
                    registro = {"indice": i, "arquivo": None, "clipe": None,
                                "chegada": chegada, "captura": marcador(),
                                "juntas_rad": estado["q"], "tcp": estado["tcp"]}
                    if modo == MODO_FOTOS:
                        problema = self.estado_camera(2)
                        if problema:
                            raise RuntimeError(problema)
                        with self.lock:
                            quadro = self.frame.copy()
                        registro["arquivo"] = f"foto_{i:03d}.png"
                        if not cv2.imwrite(str(pasta / registro["arquivo"]), quadro):
                            raise RuntimeError("Failed to save photo.")
                    elif modo == MODO_CLIPES:
                        self.fila.put(f"Pose {i}/{len(poses)}: recording clip...")
                        registro["clipe"] = self.gravar_clipe(
                            pasta, i, perfil["gravacao"]["duracao_s"],
                            perfil["gravacao"]["descartar_s"])
                        registro["arquivo"] = registro["clipe"]["arquivo"]
                        problema = self.esperar_quadros()
                        if problema:
                            raise RuntimeError(problema)
                    registro["fim"] = marcador()
                    if modo == MODO_CLIPES:
                        self.escrever_meta_pose(pasta, i, registro, perfil, modo, ip)
                    registros.append(registro)
                    self.fila.put(f"Pose {i}/{len(poses)} captured.")
                    if self.parar.is_set():
                        break
                else:
                    resultado = "completed"
        except Exception as exc:
            resultado = f"error: {exc}"
            self.parar.set()
            with self.envio_lock:
                self.frear(ip)
        finally:
            # A limpeza vai dentro de um try proprio: se qualquer passo dela
            # falhar, executando ainda precisa voltar para False, senao o app
            # para de aceitar capturas e o fechamento da janela nunca termina.
            try:
                resultado += self.encerrar_captura(
                    pasta, resultado, modo, ip, externo, perfil, poses, capturas, registros)
            except Exception as exc:
                resultado += f"; cleanup failed: {exc}"
            finally:
                self.executando = False
                self.fila.put(f"Capture {resultado}. Folder: {pasta}")

    def encerrar_captura(self, pasta, resultado, modo, ip, externo, perfil,
                         poses, capturas, registros):
        """Freio, fechamento dos arquivos e meta.json da sessao.

        Devolve o que ainda precisa ser acrescentado ao resultado da captura.
        """
        if self.parar.is_set():
            with self.envio_lock:
                self.frear(ip)
        with self.freio_lock:
            thread_freio, self.thread_freio = self.thread_freio, None
        if thread_freio is not None:
            thread_freio.join(30)
        with self.lock:
            if self.video is not None:
                self.video.release()
                self.video = None
            pedido = self.pedido
            self.pedido = None
            aplicado = copy.deepcopy(self.perfil_aplicado)
        if pedido is not None:
            pedido["pronto"].wait(10)
        if not pasta:
            return ""
        try:
            (pasta / "meta.json").write_text(json.dumps(
                {"resultado": resultado, "modo": modo, "ip": ip,
                 "gravacao_externa": externo,
                 "perfil_camera": None if externo else perfil,
                 "perfil_arquivo": None if self.perfil_arquivo is None else self.perfil_arquivo.name,
                 "perfil_aplicado": None if externo else aplicado,
                 "poses_planejadas_rad": poses, "capturas": capturas,
                 "registros": registros},
                indent=2, ensure_ascii=False), encoding="utf-8")
        except Exception as exc:
            return f"; failed to save metadata: {exc}"
        return ""

    def abrir_video(self, pasta):
        """Abre o MP4 continuo no tamanho real do quadro do perfil em uso."""
        with self.lock:
            quadro = None if self.frame is None else self.frame
            if quadro is None:
                raise RuntimeError("No camera frame available to size the video file.")
            altura, largura = quadro.shape[:2]
            fps = self.perfil["cor"]["fps"] if self.perfil["cor"]["ativo"] else self.perfil["depth"]["fps"]
        writer = cv2.VideoWriter(str(pasta / "video.mp4"), cv2.VideoWriter_fourcc(*"mp4v"),
                                 fps, (largura, altura))
        if not writer.isOpened():
            writer.release()
            raise RuntimeError("Unable to open MP4 file.")
        with self.lock:
            self.video = writer

    def escrever_meta_pose(self, pasta, indice, registro, perfil, modo, ip):
        """meta.json da parada, ao lado do .db3, para as ferramentas offline."""
        with self.lock:
            aplicado = copy.deepcopy(self.perfil_aplicado)
        destino = pasta / f"pose_{indice:03d}" / "meta.json"
        try:
            destino.write_text(json.dumps(
                {"indice": indice, "modo": modo, "ip": ip, "sessao": pasta.name,
                 "perfil_camera": perfil, "perfil_aplicado": aplicado,
                 "registro": registro}, indent=2, ensure_ascii=False), encoding="utf-8")
        except OSError as exc:
            self.fila.put(f"Pose {indice}: failed to write the clip metadata: {exc}")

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
