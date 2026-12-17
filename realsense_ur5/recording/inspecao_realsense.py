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
            # O pyrealsense2 entrega yuyv como uint16 (altura, largura): os mesmos
            # bytes vistos como uint8 viram os 2 canais que o OpenCV espera.
            dados = dados.view(np.uint8).reshape(quadro.get_height(), quadro.get_width(), 2)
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


def intrinsecas_dict(perfil_stream):
    i = perfil_stream.as_video_stream_profile().get_intrinsics()
    return {"largura": i.width, "altura": i.height, "fx": i.fx, "fy": i.fy,
            "ppx": i.ppx, "ppy": i.ppy, "modelo": str(i.model), "coeffs": list(i.coeffs)}


def depth_visivel(depth, escala):
    """
    Depth colorido so para olhar: o PNG de 16 bits parece preto num
    visualizador comum, que escala 0..65535 mm para preto..branco. Aqui a faixa
    vai dos 2% aos 98% mais proximos da propria imagem, perto em vermelho e longe
    em azul; sem medida (zero) fica preto. Nao serve para medir: use o depth_NNN.png.
    """
    validos = depth[depth > 0]
    if validos.size == 0:
        return np.zeros(depth.shape + (3,), np.uint8)
    perto, longe = np.percentile(validos, (2, 98))
    longe = max(longe, perto + 1)
    norma = np.clip((depth.astype(np.float32) - perto) / (longe - perto), 0, 1)
    colorido = cv2.applyColorMap((255 * (1 - norma)).astype(np.uint8), cv2.COLORMAP_JET)
    colorido[depth == 0] = 0
    return colorido


def extrair_foto(conjunto, imagem, perfil, alinhador, escala):
    """Cor e depth do mesmo conjunto de quadros. Roda na thread da camera."""
    dados = {"cor": imagem.copy(), "depth": None}
    if not perfil["depth"]["ativo"]:
        return dados
    if alinhador is not None:
        alinhado = alinhador.process(conjunto)
        quadro = alinhado.get_depth_frame()
        referencia = alinhado.get_color_frame()
    else:
        quadro = referencia = conjunto.get_depth_frame()
    if not quadro:
        raise RuntimeError("no depth frame in the frameset")
    dados["depth"] = np.asanyarray(quadro.get_data()).copy()
    dados["depth_scale"] = escala
    dados["alinhado"] = alinhador is not None
    dados["intrinsecas"] = intrinsecas_dict(referencia.get_profile())
    return dados


class LeitorContinuo:
    """
    Le a interface real-time (30003) sem parar, numa thread propria.

    O controlador CB2 trava o stream quando o cliente fica alguns segundos sem
    ler, e a leitura seguinte estoura o timeout. Isso acontecia em toda parada
    longa (espera + foto 1080p com depth), e a captura morria com "timed out"
    no movimento seguinte. Aqui o socket e esvaziado continuamente e ler()
    devolve sempre o pacote mais novo, nunca um velho acumulado no buffer.
    """

    def __init__(self, ip, timeout=3.0):
        self.leitor = ur.LeitorRT(ip, timeout=timeout)
        self.cond = threading.Condition()
        self.estado = None
        self.contador = 0
        self.erro = None
        self.fim = threading.Event()
        self.thread = threading.Thread(target=self.laco, daemon=True)
        self.thread.start()

    def laco(self):
        try:
            while not self.fim.is_set():
                estado = self.leitor.ler()
                with self.cond:
                    self.estado = estado
                    self.contador += 1
                    self.cond.notify_all()
        except Exception as exc:
            with self.cond:
                self.erro = exc if not self.fim.is_set() else None
                self.cond.notify_all()

    def ler(self, limite=3.0):
        """Espera o proximo pacote (8 ms) e devolve o estado mais recente."""
        with self.cond:
            visto = self.contador
            if not self.cond.wait_for(lambda: self.contador > visto or self.erro, limite):
                raise TimeoutError("No data from the robot real-time interface for "
                                   f"{limite:.0f} s.")
            if self.erro:
                raise RuntimeError(f"Robot real-time connection lost: {self.erro}")
            return self.estado

    def __enter__(self):
        return self

    def __exit__(self, *_):
        self.fim.set()
        self.leitor.fechar()
        self.thread.join(2)


class GravadorVideo:
    """
    Escreve o MP4 numa thread propria, fora da thread da camera.

    Cada quadro entra com o instante em que chegou e vai para o slot de tempo
    correspondente a fps fixa: se a preview entregar menos quadros que a fps,
    o ultimo e repetido; se entregar mais, o excedente e descartado. A duracao
    do arquivo fica igual ao tempo real, seja qual for a carga do PC.
    """

    def __init__(self, caminho, fps, largura, altura):
        self.fps = fps
        self.tamanho = (largura, altura)
        self.writer = cv2.VideoWriter(str(caminho), cv2.VideoWriter_fourcc(*"mp4v"),
                                      fps, self.tamanho)
        if not self.writer.isOpened():
            self.writer.release()
            raise RuntimeError("Unable to open MP4 file.")
        self.fila = queue.Queue(maxsize=8)
        self.t0 = None
        self.escritos = 0
        self.recebidos = 0
        self.descartados = 0
        self.thread = threading.Thread(target=self.laco, daemon=True)
        self.thread.start()

    def write(self, imagem, instante=None):
        """Chamado pela thread da camera. Nunca bloqueia: com a fila cheia, descarta."""
        try:
            self.fila.put_nowait((time.monotonic() if instante is None else instante, imagem))
        except queue.Full:
            self.descartados += 1

    def laco(self):
        anterior = None
        while True:
            item = self.fila.get()
            if item is None:
                return
            instante, imagem = item
            self.recebidos += 1
            if imagem.shape[1::-1] != self.tamanho:
                imagem = cv2.resize(imagem, self.tamanho)
            if self.t0 is None:
                self.t0 = instante
            slot = int((instante - self.t0) * self.fps)
            # Buraco no tempo: repete o quadro anterior ate alcancar o slot atual.
            while anterior is not None and self.escritos < slot:
                self.writer.write(anterior)
                self.escritos += 1
            if self.escritos <= slot:
                self.writer.write(imagem)
                self.escritos += 1
            anterior = imagem

    def release(self):
        self.fila.put(None)
        self.thread.join(30)
        self.writer.release()

    def resumo(self):
        return {"fps": self.fps, "quadros_escritos": self.escritos,
                "quadros_recebidos": self.recebidos,
                "descartados_fila_cheia": self.descartados,
                "duracao_s": round(self.escritos / self.fps, 2)}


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
    def __init__(self, root, sem_robo=True):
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
        self.fps_medido = None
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
        self.pedido_foto = None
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
        # Sem robo: o operador posiciona a camera e captura na mao. Ligado por
        # padrao enquanto as capturas forem feitas sem o UR5.
        self.sem_robo = tk.BooleanVar(value=sem_robo)
        self.widgets_robo = []
        self.sessao_manual = None
        self.registros_manuais = []
        self.video_manual = False
        self.resumo_perfil = tk.StringVar()
        self.montar()
        self.trocar_sem_robo()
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
        manual = ttk.LabelFrame(lado, text="Without robot", padding=4)
        manual.pack(fill="x", pady=(0, 4))
        ttk.Checkbutton(manual, text="Run without robot (manual capture)",
                        variable=self.sem_robo, command=self.trocar_sem_robo).pack(anchor="w")
        linha_manual = ttk.Frame(manual)
        linha_manual.pack(fill="x", pady=(4, 0))
        self.botao_manual = ttk.Button(linha_manual, text="Capture now", command=self.capturar_manual)
        self.botao_manual.pack(side="left", fill="x", expand=True)
        self.botao_nova_sessao = ttk.Button(linha_manual, text="New session", command=self.nova_sessao_manual)
        self.botao_nova_sessao.pack(side="left", padx=(4, 0))
        for rotulo, var in (("Robot IP", self.ip), ("Speed (rad/s, max. 0.2)", self.vel),
                            ("Wait after stopping (s)", self.pausa), ("Countdown before motion (s)", self.contagem)):
            ttk.Label(lado, text=rotulo).pack(anchor="w")
            entrada = ttk.Entry(lado, textvariable=var)
            entrada.pack(fill="x", pady=(0, 5))
            self.widgets_robo.append(entrada)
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
            entrada = ttk.Entry(opcoes, textvariable=var, width=9)
            entrada.grid(row=1, column=col, padx=2)
            self.widgets_robo.append(entrada)
        # Segunda coluna: com tudo numa coluna so a janela passava de 1000 px e
        # o Start capture e o STOP ROBOT ficavam fora de telas de 864 px.
        acoes = ttk.Frame(painel)
        acoes.grid(row=0, column=2, rowspan=12, sticky="nsew", padx=(12, 0))
        ttk.Label(acoes, text="Taught poses (execution order)").pack(anchor="w", pady=(10, 0))
        self.lista = tk.Listbox(acoes, width=45, height=7)
        self.lista.pack(fill="both", expand=True)
        for titulo, comando in (("Set current pose as home", self.definir_home), ("Generate dome plan", self.gerar_domo),
                               ("Add current pose", self.adicionar), ("Remove selected pose", self.remover),
                               ("Save poses", self.salvar), ("Load poses", self.carregar),
                               ("Start capture", self.iniciar_ou_parar)):
            botao = ttk.Button(acoes, text=titulo, command=comando)
            botao.pack(fill="x", pady=2)
            self.widgets_robo.append(botao)
        # O ultimo botao vira "Stop capture" durante a execucao (ver atualizar).
        self.botao_iniciar = botao
        tk.Button(acoes, text="STOP ROBOT", command=self.stop, bg="#c62828", fg="white",
                  activebackground="#8e1b1b", activeforeground="white",
                  font=("TkDefaultFont", 14, "bold"), height=2).pack(fill="x", pady=8)
        ttk.Label(acoes, text="Network stop: use the physical emergency stop in danger.",
                  wraplength=300).pack(anchor="w")
        ttk.Label(painel, textvariable=self.status, wraplength=800).grid(row=12, column=0, columnspan=3, sticky="w", pady=(8, 0))

    def atualizar(self):
        try:
            while True:
                self.status.set(self.fila.get_nowait())
        except queue.Empty:
            pass
        with self.lock:
            frame = self.frame  # a thread da camera troca o objeto, nunca o altera
            externo = self.externo_ativo
        if externo:
            self.preview.configure(image="", text="Camera is left to the RealSense Viewer.\n"
                                                  "No preview and no recording in this app.")
        elif frame is not None:
            # Reduz com o OpenCV, que solta o GIL: o thumbnail do PIL em 1080p
            # segurava o GIL e roubava tempo da thread da camera.
            escala = min(640 / frame.shape[1], 480 / frame.shape[0], 1.0)
            if escala < 1.0:
                frame = cv2.resize(frame, (int(frame.shape[1] * escala), int(frame.shape[0] * escala)),
                                   interpolation=cv2.INTER_AREA)
            image = Image.fromarray(cv2.cvtColor(frame, cv2.COLOR_BGR2RGB))
            self.photo = ImageTk.PhotoImage(image)
            self.preview.configure(image=self.photo, text="")
        rodando_robo = self.executando and not self.video_manual and not self.sem_robo.get()
        texto = "Stop capture" if rodando_robo else "Start capture"
        if self.botao_iniciar.cget("text") != texto:
            self.botao_iniciar.configure(text=texto)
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
            alinhador = (rs.align(rs.stream.color)
                         if perfil["depth"]["ativo"] and perfil["cor"]["ativo"] else None)
            escala = (dispositivo.first_depth_sensor().get_depth_scale()
                      if perfil["depth"]["ativo"] else None)
            if pedido is not None:
                pedido["inicio"] = marcador()
                pedido["dispositivo"] = info["dispositivo"]
            quadros = 0
            while not self.encerrar.is_set():
                conjunto = pipe.wait_for_frames(5000)
                imagem = quadro_preview(conjunto, perfil, colorizador)
                with self.lock:
                    pedido_foto = self.pedido_foto
                if pedido_foto is not None and imagem is not None and not pedido_foto["pronto"].is_set():
                    try:
                        pedido_foto.update(extrair_foto(conjunto, imagem, perfil, alinhador, escala))
                    except Exception as exc:
                        pedido_foto["erro"] = str(exc)
                    pedido_foto["pronto"].set()
                if imagem is not None:
                    quadros += 1
                    with self.lock:
                        # Perfil trocado: este quadro e da sessao antiga e nao
                        # pode ser tomado como o primeiro da nova.
                        if self.geracao != geracao:
                            return
                        agora = time.monotonic()
                        # Taxa real de quadros da preview (media movel). Em 1080p
                        # yuyv a conversao limita a ~13 fps, nao os 30 do perfil.
                        if quadros > 1:
                            inst = 1.0 / max(agora - self.frame_time, 1e-3)
                            self.fps_medido = (inst if self.fps_medido is None
                                               else 0.9 * self.fps_medido + 0.1 * inst)
                        else:
                            self.fps_medido = None
                        self.frame = imagem
                        self.frame_time = agora
                        self.quadros_total += 1
                        if self.video is not None:
                            self.video.write(imagem, agora)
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
            # Se a camera caiu do USB o SDK ja parou o pipeline, e stop() levanta
            # "cannot be called before start()", escondendo o erro verdadeiro.
            try:
                pipe.stop()
            except RuntimeError:
                pass
            if pedido is not None:
                pedido["fim"] = marcador()
                pedido["quadros"] = quadros

    def salvar_foto(self, pasta, indice, limite=5.0):
        """
        Pede um quadro novo a thread da camera e salva foto_NNN.png e, com depth
        no perfil, depth_NNN.png: 16 bits, valores crus do sensor (multiplique
        por depth_scale para metros; com 0.001 o valor ja e milimetro), alinhado
        pixel a pixel com a foto de cor. Devolve os campos para o registro.
        """
        pedido = {"pronto": threading.Event(), "erro": None}
        with self.lock:
            self.pedido_foto = pedido
        try:
            if not pedido["pronto"].wait(limite):
                raise RuntimeError("Camera did not deliver a frame for the photo.")
        finally:
            with self.lock:
                if self.pedido_foto is pedido:
                    self.pedido_foto = None
        if pedido["erro"]:
            raise RuntimeError(f"Photo failed: {pedido['erro']}")
        campos = {"arquivo": f"foto_{indice:03d}.png"}
        if not cv2.imwrite(str(pasta / campos["arquivo"]), pedido["cor"]):
            raise RuntimeError("Failed to save photo.")
        if pedido.get("depth") is not None:
            campos["depth"] = f"depth_{indice:03d}.png"
            if not cv2.imwrite(str(pasta / campos["depth"]), pedido["depth"]):
                raise RuntimeError("Failed to save depth image.")
            campos["depth_vis"] = f"depth_vis_{indice:03d}.png"
            cv2.imwrite(str(pasta / campos["depth_vis"]),
                        depth_visivel(pedido["depth"], pedido["depth_scale"]))
            campos["depth_scale"] = pedido["depth_scale"]
            campos["depth_alinhado_a_cor"] = pedido["alinhado"]
            campos["intrinsecas"] = pedido["intrinsecas"]
        return campos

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
            if self.frame is None:
                return "Camera unavailable: no frame since it was (re)opened."
            idade = time.monotonic() - self.frame_time
            if idade > idade_maxima:
                return f"No recent frames: the last one is {idade:.1f} s old."
        return None

    # ------------------------------------------------------------
    # SEM ROBO (CAPTURA MANUAL)
    # ------------------------------------------------------------

    def trocar_sem_robo(self):
        if self.executando:
            self.sem_robo.set(not self.sem_robo.get())
            self.fila.put("Cannot switch robot mode during a capture.")
            return
        sem_robo = self.sem_robo.get()
        for widget in self.widgets_robo:
            widget.configure(state="disabled" if sem_robo else "normal")
        self.botao_manual.configure(state="normal" if sem_robo else "disabled")
        self.botao_nova_sessao.configure(state="normal" if sem_robo else "disabled")
        if sem_robo:
            self.fila.put("Running without robot. Position the camera by hand and select "
                          "Capture now. Photos: one PNG per press. Clips: one .db3 per press. "
                          "Video: first press starts, second press stops.")
        else:
            self.fila.put("Robot mode: poses and capture run through the UR5.")

    def nova_sessao_manual(self):
        if self.executando:
            return
        self.sessao_manual = None
        self.registros_manuais = []
        self.fila.put("Next capture starts a new session folder.")

    def pasta_manual(self):
        if self.sessao_manual is None:
            BASE.mkdir(parents=True, exist_ok=True)
            self.sessao_manual = BASE / (dt.datetime.now().strftime("%Y%m%d_%H%M%S_%f") + "_manual")
            self.sessao_manual.mkdir()
            self.registros_manuais = []
        return self.sessao_manual

    def salvar_meta_manual(self, modo, externo, perfil):
        with self.lock:
            aplicado = copy.deepcopy(self.perfil_aplicado)
        try:
            (self.sessao_manual / "meta.json").write_text(json.dumps(
                {"sem_robo": True, "modo": modo, "gravacao_externa": externo,
                 "perfil_camera": None if externo else perfil,
                 "perfil_arquivo": None if self.perfil_arquivo is None else self.perfil_arquivo.name,
                 "perfil_aplicado": None if externo else aplicado,
                 "registros": self.registros_manuais},
                indent=2, ensure_ascii=False), encoding="utf-8")
        except OSError as exc:
            self.fila.put(f"Failed to save metadata: {exc}")

    def capturar_manual(self, limite=None):
        """Captura sem robo. Se a camera ainda esta (re)abrindo, espera ate 10 s
        sem travar a janela, em vez de recusar o clique."""
        if not self.sem_robo.get():
            return
        if self.video_manual:
            self.parar_video_manual()
            return
        if self.executando:
            self.fila.put("A capture is still running.")
            return
        problema = self.estado_camera(2)
        with self.lock:
            erro_fatal = self.camera_erro
        if problema and not erro_fatal:
            if limite is None:
                limite = time.monotonic() + 10
                self.botao_manual.configure(state="disabled")
                self.fila.put("Waiting for the camera to deliver frames...")
            if time.monotonic() < limite:
                self.root.after(100, lambda: self.capturar_manual(limite))
                return
        if limite is not None:
            self.botao_manual.configure(state="normal")
        with self.lock:
            externo = self.externo_ativo
            perfil = copy.deepcopy(self.perfil)
        modo = "External (RealSense Viewer)" if externo else self.modo.get()
        try:
            problema = self.estado_camera(2)
            if problema:
                raise RuntimeError(problema)
            pasta = self.pasta_manual()
            indice = len(self.registros_manuais) + 1
            registro = {"indice": indice, "modo": modo, "arquivo": None, "clipe": None,
                        "captura": marcador(), "perfil_arquivo":
                        None if self.perfil_arquivo is None else self.perfil_arquivo.name}
            if externo or modo == MODO_FOTOS:
                if not externo:
                    registro.update(self.salvar_foto(pasta, indice))
                registro["fim"] = marcador()
                self.registros_manuais.append(registro)
                self.salvar_meta_manual(modo, externo, perfil)
                self.fila.put(f"Capture {indice} saved in {pasta}"
                              if not externo else f"Mark {indice} logged in {pasta}")
            elif modo == MODO_CLIPES:
                self.parar.clear()
                self.executando = True
                self.botao_manual.configure(state="disabled")
                threading.Thread(target=self.clipe_manual,
                                 args=(pasta, indice, registro, perfil, modo),
                                 daemon=True).start()
            elif modo == MODO_VIDEO:
                self.abrir_video(pasta)
                self.executando = True
                self.video_manual = True
                registro["arquivo"] = "video.mp4"
                self.registros_manuais.append(registro)
                self.botao_manual.configure(text="Stop video")
                self.botao_nova_sessao.configure(state="disabled")
                self.fila.put(f"Recording video to {pasta / 'video.mp4'}. Press Stop video to end.")
        except Exception as exc:
            messagebox.showerror("Capture failed", str(exc))

    def clipe_manual(self, pasta, indice, registro, perfil, modo):
        try:
            self.fila.put(f"Recording clip {indice} "
                          f"({perfil['gravacao']['descartar_s'] + perfil['gravacao']['duracao_s']:.1f} s)...")
            registro["clipe"] = self.gravar_clipe(pasta, indice, perfil["gravacao"]["duracao_s"],
                                                  perfil["gravacao"]["descartar_s"])
            registro["arquivo"] = registro["clipe"]["arquivo"]
            registro["fim"] = marcador()
            self.registros_manuais.append(registro)
            self.escrever_meta_pose(pasta, indice, registro, perfil, modo, None)
            self.salvar_meta_manual(modo, False, perfil)
            problema = self.esperar_quadros()
            self.fila.put(problema or f"Clip {indice} saved in {pasta / f'pose_{indice:03d}'}")
        except Exception as exc:
            self.fila.put(f"Clip failed: {exc}")
        finally:
            self.executando = False
            self.root.after(0, lambda: self.botao_manual.configure(state="normal"))

    def parar_video_manual(self):
        with self.lock:
            video, self.video = self.video, None
        resumo = None
        if video is not None:
            video.release()
            resumo = video.resumo()
        if self.registros_manuais:
            self.registros_manuais[-1]["fim"] = marcador()
            self.registros_manuais[-1]["video"] = resumo
        with self.lock:
            perfil = copy.deepcopy(self.perfil)
        self.salvar_meta_manual(MODO_VIDEO, False, perfil)
        self.video_manual = False
        self.executando = False
        self.botao_manual.configure(text="Capture now")
        self.botao_nova_sessao.configure(state="normal")
        # Um novo video sobrescreveria video.mp4: a proxima captura abre outra pasta.
        pasta, self.sessao_manual = self.sessao_manual, None
        if resumo:
            self.fila.put(f"Video saved in {pasta}: {resumo['duracao_s']:.1f} s, "
                          f"{resumo['quadros_recebidos']} camera frames for "
                          f"{resumo['quadros_escritos']} written at {resumo['fps']} fps.")
        else:
            self.fila.put(f"Video saved in {pasta}")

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

    def iniciar_ou_parar(self):
        """O mesmo botao inicia a captura e, durante ela, a interrompe.

        Parar aqui e o mesmo que o STOP ROBOT: stopj no controlador e fim da
        sequencia. O que ja foi capturado fica salvo, com meta.json.
        """
        if self.executando:
            self.stop()
        else:
            self.iniciar()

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
            with LeitorContinuo(ip) as leitor:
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
                        registro.update(self.salvar_foto(pasta, i))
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
            video, self.video = self.video, None
            pedido = self.pedido
            self.pedido = None
            aplicado = copy.deepcopy(self.perfil_aplicado)
        if video is not None:
            video.release()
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
            medido = self.fps_medido
        writer = GravadorVideo(pasta / "video.mp4", fps, largura, altura)
        self.fila.put(f"Video at {fps} fps, {largura}x{altura}"
                      + (f" (camera delivering {medido:.0f} fps)." if medido else "."))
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
        if self.video_manual:
            self.parar_video_manual()
        if self.executando and self.sem_robo.get():
            # Clipe manual em andamento: interrompe sem mandar nada ao robo.
            self.parar.set()
            self.status.set("Waiting for clip to finish...")
            self.root.after(200, self.fechar_quando_pronto)
        elif self.executando:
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


def registrar_no_terminal(app):
    """Repete no terminal cada mensagem de status e cada janela de erro, com hora."""
    def escrever(texto):
        print(f"[{dt.datetime.now():%H:%M:%S}] {texto}", flush=True)
    app.status.trace_add("write", lambda *_: escrever(app.status.get()))
    original = messagebox.showerror
    def showerror(titulo, mensagem, **kw):
        escrever(f"ERROR {titulo}: {mensagem}")
        return original(titulo, mensagem, **kw)
    messagebox.showerror = showerror


if __name__ == "__main__":
    janela = tk.Tk()
    # --robot abre com o UR5 habilitado; sem ele, o app abre no modo sem robo.
    registrar_no_terminal(App(janela, sem_robo="--robot" not in sys.argv[1:]))
    janela.mainloop()
