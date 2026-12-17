"""
Perfil de camera da RealSense para o app de inspecao com a camera na ferramenta.

Um perfil e um JSON em perfis_camera/ que descreve quais streams abrir e quais
opcoes escrever nos sensores, equivalente ao que se configura na mao no
RealSense Viewer. O app de inspecao (inspecao_realsense.py) carrega um perfil,
deixa os campos editaveis na tela e guarda no meta.json da sessao o que foi
pedido E o que o sensor devolveu depois de aplicado.

Ordem que importa:

  1. visual_preset PRIMEIRO. Ele reescreve as outras opcoes do modulo de
     profundidade, inclusive laser_power. Depois dele vem o resto.
  2. O ROI de auto exposicao do depth so pode ser escrito com o stream ja
     rodando, por isso aplicar_roi() e separado de aplicar_opcoes().
  3. Os filtros de pos-processamento (spatial, temporal, hole filling) NAO
     entram no arquivo gravado: o gravador registra o stream cru do
     dispositivo. Filtro e align sao decisao de leitura, feita offline.

Este modulo e separado do gravar_video_v2.py de proposito. Aquele script fixa
exposicao manual e desliga o emissor para o experimento da senoide, que e o
oposto do perfil de inspecao, e usa uma resolucao unica para todos os streams.

Requer: pyrealsense2.
"""

import copy
import json
from pathlib import Path

import pyrealsense2 as rs

PASTA_PERFIS = Path(__file__).resolve().parent / "perfis_camera"

PRESETS = {
    "custom": rs.rs400_visual_preset.custom,
    "default": rs.rs400_visual_preset.default,
    "hand": rs.rs400_visual_preset.hand,
    "high_accuracy": rs.rs400_visual_preset.high_accuracy,
    "high_density": rs.rs400_visual_preset.high_density,
    "medium_density": rs.rs400_visual_preset.medium_density,
    "remove_ir_pattern": rs.rs400_visual_preset.remove_ir_pattern,
}

# rs.option.power_line_frequency: 0 desligado, 1 = 50 Hz, 2 = 60 Hz, 3 = auto.
# As chaves aparecem na interface do app, que e em ingles.
REDE_ELETRICA = {"off": 0, "50 Hz": 1, "60 Hz": 2, "auto": 3}

# Formato do stream de cor. bgr8 ja chega pronto para o OpenCV, mas a camera
# entrega yuyv e a conversao sai da CPU do PC; gravando, bgr8 ocupa 3 bytes por
# pixel contra 2 do yuyv. Em 1080p a 30 fps isso e 187 contra 124 MB/s.
FORMATOS_COR = {"bgr8": rs.format.bgr8, "yuyv": rs.format.yuyv}

BYTES_POR_PIXEL = {"z16": 2, "bgr8": 3, "yuyv": 2, "y8": 1}

LIMITES = {
    "largura": (64, 4096),
    "altura": (64, 4096),
    "fps": (1, 300),
    "laser_power": (0.0, 360.0),
    "exposicao_us": (1.0, 200000.0),
    "accel_hz": (1, 1000),
    "gyro_hz": (1, 1000),
    "descartar_s": (0.0, 30.0),
    "duracao_s": (0.1, 600.0),
}

PERFIL_PADRAO = {
    "nome": "sem nome",
    "descricao": "",
    "depth": {"ativo": False, "largura": 848, "altura": 480, "fps": 30},
    "cor": {"ativo": True, "largura": 640, "altura": 480, "fps": 30, "formato": "bgr8"},
    "infravermelho": {"ativo": False, "indice": 1, "largura": 848, "altura": 480, "fps": 30},
    "imu": {"ativo": False, "accel_hz": 250, "gyro_hz": 200},
    "opcoes_depth": {
        "visual_preset": "default",
        "emissor": True,
        "laser_power": 150.0,
        "auto_exposure": True,
        "exposicao_us": None,
    },
    "opcoes_cor": {
        "auto_exposure": True,
        "exposicao_us": None,
        "auto_white_balance": True,
        "power_line_frequency": 3,
    },
    "roi_depth": {"ativo": False, "min_x": 0, "max_x": 0, "min_y": 0, "max_y": 0},
    "gravacao": {"descartar_s": 0.5, "duracao_s": 10.0},
}


# ============================================================
# LEITURA, VALIDACAO E GRAVACAO DO JSON
# ============================================================

def _inteiro(dados, chave, onde):
    valor = dados.get(chave)
    if isinstance(valor, bool) or not isinstance(valor, int):
        raise ValueError(f"{onde}.{chave} precisa ser um numero inteiro.")
    minimo, maximo = LIMITES.get(chave, (-10**9, 10**9))
    if not minimo <= valor <= maximo:
        raise ValueError(f"{onde}.{chave} precisa estar entre {minimo} e {maximo}.")
    return valor


def _real(dados, chave, onde, permite_nulo=False):
    valor = dados.get(chave)
    if valor is None and permite_nulo:
        return None
    if isinstance(valor, bool) or not isinstance(valor, (int, float)):
        raise ValueError(f"{onde}.{chave} precisa ser um numero" +
                         (" ou nulo." if permite_nulo else "."))
    valor = float(valor)
    minimo, maximo = LIMITES.get(chave, (-1e9, 1e9))
    if not minimo <= valor <= maximo:
        raise ValueError(f"{onde}.{chave} precisa estar entre {minimo} e {maximo}.")
    return valor


def _booleano(dados, chave, onde):
    valor = dados.get(chave)
    if not isinstance(valor, bool):
        raise ValueError(f"{onde}.{chave} precisa ser true ou false.")
    return valor


def validar_perfil(perfil):
    """Confere e normaliza um perfil. Devolve uma copia limpa ou levanta ValueError."""
    if not isinstance(perfil, dict):
        raise ValueError("O perfil precisa ser um objeto JSON.")
    limpo = copy.deepcopy(PERFIL_PADRAO)
    for grupo in ("depth", "cor", "infravermelho", "imu", "opcoes_depth",
                  "opcoes_cor", "roi_depth", "gravacao"):
        recebido = perfil.get(grupo, {})
        if not isinstance(recebido, dict):
            raise ValueError(f"{grupo} precisa ser um objeto JSON.")
        limpo[grupo].update(recebido)
    for chave, maximo in (("nome", 120), ("descricao", 2000)):
        valor = perfil.get(chave, limpo[chave])
        if not isinstance(valor, str) or len(valor) > maximo:
            raise ValueError(f"{chave} precisa ser um texto de ate {maximo} caracteres.")
        limpo[chave] = valor

    for grupo in ("depth", "cor"):
        limpo[grupo]["ativo"] = _booleano(limpo[grupo], "ativo", grupo)
        for chave in ("largura", "altura", "fps"):
            limpo[grupo][chave] = _inteiro(limpo[grupo], chave, grupo)
    if limpo["cor"]["formato"] not in FORMATOS_COR:
        raise ValueError("cor.formato precisa ser " + " ou ".join(sorted(FORMATOS_COR)))
    infra = limpo["infravermelho"]
    infra["ativo"] = _booleano(infra, "ativo", "infravermelho")
    infra["indice"] = _inteiro(infra, "indice", "infravermelho")
    if infra["indice"] not in (1, 2):
        raise ValueError("infravermelho.indice precisa ser 1 (esquerdo) ou 2 (direito).")
    for chave in ("largura", "altura", "fps"):
        infra[chave] = _inteiro(infra, chave, "infravermelho")
    imu = limpo["imu"]
    imu["ativo"] = _booleano(imu, "ativo", "imu")
    for chave in ("accel_hz", "gyro_hz"):
        imu[chave] = _inteiro(imu, chave, "imu")

    if not (limpo["depth"]["ativo"] or limpo["cor"]["ativo"] or infra["ativo"]):
        raise ValueError("Ative pelo menos um stream de imagem (depth, cor ou infravermelho).")

    od = limpo["opcoes_depth"]
    if od["visual_preset"] not in PRESETS:
        raise ValueError("opcoes_depth.visual_preset precisa ser um de: " +
                         ", ".join(sorted(PRESETS)))
    od["emissor"] = _booleano(od, "emissor", "opcoes_depth")
    od["auto_exposure"] = _booleano(od, "auto_exposure", "opcoes_depth")
    od["laser_power"] = _real(od, "laser_power", "opcoes_depth")
    od["exposicao_us"] = _real(od, "exposicao_us", "opcoes_depth", permite_nulo=True)
    if not od["auto_exposure"] and od["exposicao_us"] is None:
        raise ValueError("Com opcoes_depth.auto_exposure false, informe exposicao_us.")

    oc = limpo["opcoes_cor"]
    oc["auto_exposure"] = _booleano(oc, "auto_exposure", "opcoes_cor")
    oc["auto_white_balance"] = _booleano(oc, "auto_white_balance", "opcoes_cor")
    oc["exposicao_us"] = _real(oc, "exposicao_us", "opcoes_cor", permite_nulo=True)
    oc["power_line_frequency"] = _inteiro(oc, "power_line_frequency", "opcoes_cor")
    if oc["power_line_frequency"] not in REDE_ELETRICA.values():
        raise ValueError("opcoes_cor.power_line_frequency precisa ser 0, 1, 2 ou 3.")
    if not oc["auto_exposure"] and oc["exposicao_us"] is None:
        raise ValueError("Com opcoes_cor.auto_exposure false, informe exposicao_us.")

    roi = limpo["roi_depth"]
    roi["ativo"] = _booleano(roi, "ativo", "roi_depth")
    for chave in ("min_x", "max_x", "min_y", "max_y"):
        roi[chave] = _inteiro(roi, chave, "roi_depth")
    if roi["ativo"]:
        if not limpo["depth"]["ativo"]:
            raise ValueError("O ROI de profundidade exige o stream de depth ativo.")
        if not 0 <= roi["min_x"] < roi["max_x"] <= limpo["depth"]["largura"]:
            raise ValueError("O ROI precisa ter 0 <= min_x < max_x <= largura do depth.")
        if not 0 <= roi["min_y"] < roi["max_y"] <= limpo["depth"]["altura"]:
            raise ValueError("O ROI precisa ter 0 <= min_y < max_y <= altura do depth.")

    gravacao = limpo["gravacao"]
    gravacao["descartar_s"] = _real(gravacao, "descartar_s", "gravacao")
    gravacao["duracao_s"] = _real(gravacao, "duracao_s", "gravacao")
    return limpo


def listar_perfis():
    """Os perfis disponiveis, em ordem de nome de arquivo."""
    if not PASTA_PERFIS.is_dir():
        return []
    return sorted(PASTA_PERFIS.glob("*.json"))


def carregar_perfil(caminho):
    dados = json.loads(Path(caminho).read_text(encoding="utf-8"))
    return validar_perfil(dados)


def salvar_perfil(caminho, perfil):
    validar_perfil(perfil)
    Path(caminho).write_text(json.dumps(perfil, indent=2, ensure_ascii=False) + "\n",
                             encoding="utf-8")


def taxa_mb_s(perfil):
    """
    Estimativa da taxa de dados dos streams ligados, em MB/s.

    O gravador do librealsense escreve os quadros como vem do dispositivo, sem
    compressao, entao isto serve tanto para o USB quanto para o disco. Em
    1080p bgr8 a 30 fps com profundidade da uns 211 MB/s: um clipe de 10 s
    passa de 2 GB. Nao inclui o IMU, que e desprezivel.
    """
    total = 0.0
    for chave, formato in (("depth", "z16"), ("cor", None), ("infravermelho", "y8")):
        grupo = perfil[chave]
        if not grupo["ativo"]:
            continue
        bytes_px = BYTES_POR_PIXEL[formato or grupo["formato"]]
        total += grupo["largura"] * grupo["altura"] * bytes_px * grupo["fps"] / 1e6
    return total


def resumo(perfil):
    """Uma linha com o essencial do perfil, para a barra de status."""
    partes = []
    for chave, rotulo in (("depth", "depth"), ("cor", "color"), ("infravermelho", "IR")):
        grupo = perfil[chave]
        if grupo["ativo"]:
            formato = f" {grupo['formato']}" if chave == "cor" else ""
            partes.append(f"{rotulo} {grupo['largura']}x{grupo['altura']}@{grupo['fps']}{formato}")
    if perfil["imu"]["ativo"]:
        partes.append("IMU")
    if perfil["depth"]["ativo"]:
        partes.append(f"{perfil['opcoes_depth']['visual_preset']}, "
                      f"laser {perfil['opcoes_depth']['laser_power']:.0f}")
    partes.append(f"{taxa_mb_s(perfil):.0f} MB/s")
    return " · ".join(partes)


# ============================================================
# APLICACAO NA CAMERA
# ============================================================

def habilitar_streams(config, perfil):
    """Liga no rs.config os streams do perfil, cada um com a sua resolucao."""
    if perfil["depth"]["ativo"]:
        d = perfil["depth"]
        config.enable_stream(rs.stream.depth, d["largura"], d["altura"],
                             rs.format.z16, d["fps"])
    if perfil["cor"]["ativo"]:
        c = perfil["cor"]
        config.enable_stream(rs.stream.color, c["largura"], c["altura"],
                             FORMATOS_COR[c["formato"]], c["fps"])
    if perfil["infravermelho"]["ativo"]:
        i = perfil["infravermelho"]
        config.enable_stream(rs.stream.infrared, i["indice"], i["largura"], i["altura"],
                             rs.format.y8, i["fps"])
    if perfil["imu"]["ativo"]:
        config.enable_stream(rs.stream.accel, rs.format.motion_xyz32f,
                             perfil["imu"]["accel_hz"])
        config.enable_stream(rs.stream.gyro, rs.format.motion_xyz32f,
                             perfil["imu"]["gyro_hz"])


def _escrever(sensor, opcao, valor, nome, aplicado, avisos):
    """Escreve uma opcao se o sensor tiver, e registra o que foi pedido."""
    if sensor is None:
        return
    if not sensor.supports(opcao):
        avisos.append(f"o sensor nao tem a opcao {nome}")
        return
    try:
        sensor.set_option(opcao, float(valor))
        aplicado[nome] = float(valor)
    except RuntimeError as erro:
        avisos.append(f"{nome}: {erro}")


def _ler(sensor, opcao, nome, lido):
    if sensor is not None and sensor.supports(opcao):
        try:
            lido[nome] = sensor.get_option(opcao)
        except RuntimeError:
            pass


def aplicar_opcoes(dispositivo, perfil):
    """
    Escreve as opcoes do perfil nos sensores e le de volta o que ficou.

    Devolve {"aplicado": ..., "lido": ..., "avisos": [...]}. O visual_preset vem
    primeiro porque reescreve as demais opcoes do modulo de profundidade.
    """
    aplicado, lido, avisos = {}, {}, []
    depth = color = None
    try:
        depth = dispositivo.first_depth_sensor()
    except RuntimeError:
        avisos.append("a camera nao tem modulo de profundidade")
    try:
        color = dispositivo.first_color_sensor()
    except RuntimeError:
        avisos.append("a camera nao tem sensor RGB")

    od = perfil["opcoes_depth"]
    if depth is not None:
        _escrever(depth, rs.option.visual_preset, int(PRESETS[od["visual_preset"]]),
                  "visual_preset", aplicado, avisos)
        _escrever(depth, rs.option.emitter_enabled, 1 if od["emissor"] else 0,
                  "emitter_enabled", aplicado, avisos)
        _escrever(depth, rs.option.laser_power, od["laser_power"],
                  "laser_power", aplicado, avisos)
        _escrever(depth, rs.option.enable_auto_exposure, 1 if od["auto_exposure"] else 0,
                  "depth_enable_auto_exposure", aplicado, avisos)
        if not od["auto_exposure"]:
            _escrever(depth, rs.option.exposure, od["exposicao_us"],
                      "depth_exposure_us", aplicado, avisos)

    oc = perfil["opcoes_cor"]
    if color is not None:
        _escrever(color, rs.option.power_line_frequency, oc["power_line_frequency"],
                  "power_line_frequency", aplicado, avisos)
        _escrever(color, rs.option.enable_auto_exposure, 1 if oc["auto_exposure"] else 0,
                  "color_enable_auto_exposure", aplicado, avisos)
        if not oc["auto_exposure"]:
            # No sensor RGB a unidade de rs.option.exposure e 100 us.
            _escrever(color, rs.option.exposure, oc["exposicao_us"] / 100.0,
                      "color_exposure_100us", aplicado, avisos)
        _escrever(color, rs.option.enable_auto_white_balance,
                  1 if oc["auto_white_balance"] else 0,
                  "enable_auto_white_balance", aplicado, avisos)

    for nome, opcao in (("visual_preset", rs.option.visual_preset),
                        ("emitter_enabled", rs.option.emitter_enabled),
                        ("laser_power", rs.option.laser_power),
                        ("depth_enable_auto_exposure", rs.option.enable_auto_exposure),
                        ("depth_exposure_us", rs.option.exposure)):
        _ler(depth, opcao, nome, lido)
    for nome, opcao in (("power_line_frequency", rs.option.power_line_frequency),
                        ("color_enable_auto_exposure", rs.option.enable_auto_exposure),
                        ("color_exposure_100us", rs.option.exposure),
                        ("enable_auto_white_balance", rs.option.enable_auto_white_balance)):
        _ler(color, opcao, nome, lido)
    return {"aplicado": aplicado, "lido": lido, "avisos": avisos}


def aplicar_roi(dispositivo, perfil):
    """
    Escreve o ROI de auto exposicao do depth. So funciona com o stream rodando.

    Devolve None se deu certo ou se o perfil nao pede ROI, ou uma mensagem de
    aviso. Nao levanta: um ROI recusado nao e motivo para abortar uma captura.
    """
    roi_perfil = perfil["roi_depth"]
    if not roi_perfil["ativo"]:
        return None
    try:
        # rs.roi_sensor(first_depth_sensor()) devolve um ponteiro nulo no
        # pyrealsense2 2.58; first_roi_sensor() e o caminho que funciona.
        sensor = dispositivo.first_roi_sensor()
        roi = rs.region_of_interest()
        roi.min_x, roi.max_x = roi_perfil["min_x"], roi_perfil["max_x"]
        roi.min_y, roi.max_y = roi_perfil["min_y"], roi_perfil["max_y"]
        sensor.set_region_of_interest(roi)
        return None
    except RuntimeError as erro:
        return f"ROI de profundidade recusado pela camera: {erro}"


def informacao_dispositivo(dispositivo):
    """Serie, firmware e tipo de USB, para o meta.json. Campos faltantes viram None."""
    dados = {}
    for chave, info in (("serie", rs.camera_info.serial_number),
                        ("nome", rs.camera_info.name),
                        ("firmware", rs.camera_info.firmware_version),
                        ("usb", rs.camera_info.usb_type_descriptor)):
        try:
            dados[chave] = dispositivo.get_info(info)
        except RuntimeError:
            dados[chave] = None
    return dados
