"""Clareamento local e suave; não muda a captura nem os parâmetros da câmera."""
from PIL import Image


# Curva fixa evita oscilações de brilho entre quadros. Preto e branco se mantêm.
SHADOW_LUT = [round(255 * (value / 255) ** 0.75) for value in range(256)]


def lift_shadows(image: Image.Image) -> Image.Image:
    """Clareia a luminância, preservando a imagem de entrada e sua resolução."""
    luminance, blue, red = image.convert("YCbCr").split()
    return Image.merge("YCbCr", (luminance.point(SHADOW_LUT), blue, red)).convert("RGB")
