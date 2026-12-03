"""Profile 'shapes' (HoloShapes app): create, remove and edit simple 3D shapes.

Two paths:
- quick_match(): simple commands in Portuguese or English ("adicionar cubo", "vermelho",
  "para a esquerda", "desfazer") are matched locally - no Claude call, answer in ~1.5 s.
- everything else goes to Claude with SYSTEM_PROMPT + OUTPUT_SCHEMA.
"""

import re
import unicodedata

SHAPES = ["Cube", "Sphere", "Cylinder", "Capsule", "Pyramid", "Cone"]
ACTIONS = ["Create", "Remove", "Select", "Duplicate", "Undo",
           "Up", "Down", "Left", "Right", "Closer", "Farther",
           "Bigger", "Smaller", "Rotate", "Spin", "Stop", "Reset", "Color",
           "LineUp", "Help"]

SYSTEM_PROMPT = """You control simple 3D shapes floating in a HoloLens 2 mixed-reality app. The user speaks in Portuguese or English; the text comes from speech recognition, so expect transcription errors and interpret generously.

Each request comes with the current scene as JSON:
- "objects": every shape with its id (e.g. "cube_1", "sphere_2"), shape, color (hex), size_cm (largest side), spinning, and position relative to the user's head in centimeters: right_cm (+ right / - left), up_cm (+ above / - below eye level), forward_cm (distance in front).
- "selected": the id of the selected shape (last created, grabbed or looked at). "looking_at": the shape the user is looking at right now, or "".

Shapes collide with each other: a move stops when it hits another shape.

Translate the request into a list of actions, executed in order. Each action has: action, target, shape, amount, color.

Actions:
- Create: add new shapes in front of the user. "shape" is Cube, Sphere, Cylinder, Capsule, Pyramid or Cone; "amount" is how many (1-10); "color" optional. New shapes become selected.
- Duplicate: copy the target(s) next to the original (same shape, size, color). The copies become the "new" target.
- Remove: delete the target(s).
- Select: make the target the selected shape.
- Undo: undo the previous change(s); "amount" = how many steps. target "".
- Up, Down: move vertically, 10 cm per step.
- Left, Right: move sideways relative to where the user is looking, 10 cm per step.
- Closer, Farther: move toward / away from the user, 10 cm per step.
- Bigger, Smaller: scale by 25% per step (amount 3 is about 2x, amount 6 is about 4x).
- Rotate: turn 45 degrees per step around the vertical axis.
- Spin: keep the target turning continuously. Stop: stop it.
- Reset: bring the target back in front of the user with its original size and color.
- Color: change color. Put the requested color in "color" as hex "#RRGGBB" (vermelho/red -> "#FF0000", azul claro/light blue -> "#87CEFA", dourado/gold -> "#FFD700"); "" for a random color.
- LineUp: arrange all shapes in a row in front of the user. target "".
- Help: show the help panel with all commands. target "".

"target" picks which shapes an action affects:
- an id from the scene ("sphere_2"), or several ids separated by commas ("cube_1,cube_3");
- "selected" for "this / it / esse / ele" or when the user names no object (prefer "looking_at" if set, it is already the selected one);
- "all" for every shape ("todos", "everything");
- "new" for the shapes created by the most recent Create or Duplicate in this same list (e.g. "add a red sphere and make it bigger" -> Create Sphere, then Bigger with target "new");
- "" for Create, Undo, LineUp and Help.
Resolve descriptions using the scene: "the red one", "a bola", "the cube on the left" (most negative right_cm), "the biggest", "the closest" (smallest forward_cm), "os dois cubos". If a description matches nothing, do nothing and say so in "reply".

"amount" is the number of steps (may be fractional, 0.5 for "a little"); convert distances, angles and sizes to steps ("30 centimeters up" -> Up 3, "turn around" -> Rotate 4, "half the size" -> Smaller 3). Use amount 1 when it does not apply. "shape" is "" except for Create. "color" is "" except for Create and Color.

"reply" is a very short confirmation (max 12 words) in the same language the user spoke. If the request cannot be expressed with these actions, return an empty actions list and say so briefly in "reply"."""

OUTPUT_SCHEMA = {
    "type": "object",
    "properties": {
        "actions": {
            "type": "array",
            "items": {
                "type": "object",
                "properties": {
                    "action": {"type": "string", "enum": ACTIONS},
                    "target": {"type": "string"},
                    "shape": {"type": "string", "enum": [""] + SHAPES},
                    "amount": {"type": "number"},
                    "color": {"type": "string"},
                },
                "required": ["action", "target", "shape", "amount", "color"],
                "additionalProperties": False,
            },
        },
        "reply": {"type": "string"},
    },
    "required": ["actions", "reply"],
    "additionalProperties": False,
}

# ---------------------------------------------------------------------------
# Quick commands (no LLM). Text is normalized: lowercase, no accents, no punctuation.
# ---------------------------------------------------------------------------

SHAPE_WORDS = {
    "cubo": "Cube", "cube": "Cube", "quadrado": "Cube",
    "esfera": "Sphere", "bola": "Sphere", "sphere": "Sphere", "ball": "Sphere",
    "cilindro": "Cylinder", "cylinder": "Cylinder",
    "capsula": "Capsule", "capsule": "Capsule",
    "piramide": "Pyramid", "pyramid": "Pyramid",
    "cone": "Cone",
}

COLOR_WORDS = {
    "vermelho": "#FF1A1A", "vermelha": "#FF1A1A", "red": "#FF1A1A",
    "azul": "#2659FF", "blue": "#2659FF",
    "verde": "#1AE633", "green": "#1AE633",
    "amarelo": "#FFE61A", "amarela": "#FFE61A", "yellow": "#FFE61A",
    "laranja": "#FF8000", "orange": "#FF8000",
    "roxo": "#9933FF", "roxa": "#9933FF", "purple": "#9933FF",
    "rosa": "#FF66BF", "pink": "#FF66BF",
    "branco": "#FFFFFF", "branca": "#FFFFFF", "white": "#FFFFFF",
    "cinza": "#999999", "gray": "#999999", "grey": "#999999",
    "dourado": "#FFD700", "dourada": "#FFD700", "gold": "#FFD700",
    "ciano": "#00FFFF", "cyan": "#00FFFF",
    "marrom": "#8B4513", "brown": "#8B4513",
}

_SHAPES_RE = "|".join(SHAPE_WORDS)
_COLORS_RE = "|".join(COLOR_WORDS)
_IT = r"(?: (?:isso|isto|esse|essa|este|esta|ele|ela|o objeto|a forma|this|it|the object))?"
_PLEASE = r"^(?:(?:por favor|ok|agora|entao|e|please|now)\s+)*|(?:\s+(?:por favor|please))$"

# (regex, builder(match) -> list of (action, target, shape, amount, color)), checked in order
_RULES = [
    (rf"(?:adiciona|adicionar|adicione|cria|criar|crie|coloca|colocar|coloque|bota|botar|faz|fazer|faca|novo|nova|add|create|new|make)(?: (?:um|uma|mais um|mais uma|a|an|another))? ({_SHAPES_RE})(?: ({_COLORS_RE}))?",
     lambda m: [("Create", "", SHAPE_WORDS[m[1]], 1, COLOR_WORDS.get(m[2] or "", ""))]),
    (rf"(?:remove|remover|remova|apaga|apagar|apague|deleta|deletar|delete|exclui|excluir|exclua|tira|tirar|tire|limpa|limpar|limpe|clear)(?: (?:tudo|todos|todas|todos os objetos|all|everything))",
     lambda m: [("Remove", "all", "", 1, "")]),
    (rf"(?:remove|remover|remova|apaga|apagar|apague|deleta|deletar|delete|exclui|excluir|exclua|tira|tirar|tire){_IT}",
     lambda m: [("Remove", "selected", "", 1, "")]),
    (r"(?:desfaz|desfazer|desfaca|desfaz isso|volta|voltar|undo)",
     lambda m: [("Undo", "", "", 1, "")]),
    (rf"(?:duplica|duplicar|duplique|copia|copiar|copie|clona|clonar|duplicate|copy|clone){_IT}",
     lambda m: [("Duplicate", "selected", "", 1, "")]),
    (rf"(?:(?:move|mover|mova|movo|leva|levar|vai|va|joga|empurra|coloca|colocar|bota)(?:{_IT})? )?(?:(?:para|pra|pro|a|o|to the|to)\s?)*(cima|baixo|esquerda|direita|up|down|left|right)",
     lambda m: [({"cima": "Up", "up": "Up", "baixo": "Down", "down": "Down", "esquerda": "Left",
                  "left": "Left", "direita": "Right", "right": "Right"}[m[1]], "selected", "", 1, "")]),
    (r"(?:sobe|subir|suba|levanta|levantar)", lambda m: [("Up", "selected", "", 1, "")]),
    (r"(?:desce|descer|desca|abaixa|abaixar)", lambda m: [("Down", "selected", "", 1, "")]),
    (rf"(?:(?:traz|traga|trazer|chega|aproxima|aproximar|aproxime)(?:{_IT})?(?: mais)?(?: (?:perto|pra perto))?|mais perto|perto|closer|come closer)",
     lambda m: [("Closer", "selected", "", 1, "")]),
    (rf"(?:(?:afasta|afastar|afaste|empurra)(?:{_IT})?|mais longe|longe|farther|go away)",
     lambda m: [("Farther", "selected", "", 1, "")]),
    (r"(?:muito maior|bem maior|much bigger)", lambda m: [("Bigger", "selected", "", 3, "")]),
    (r"(?:muito menor|bem menor|much smaller)", lambda m: [("Smaller", "selected", "", 3, "")]),
    (rf"(?:(?:aumenta|aumentar|aumente|cresce|crescer)(?:{_IT})?|(?:mais )?maior|bigger)",
     lambda m: [("Bigger", "selected", "", 1, "")]),
    (rf"(?:(?:diminui|diminuir|diminua|encolhe|encolher)(?:{_IT})?|(?:mais )?menor|smaller)",
     lambda m: [("Smaller", "selected", "", 1, "")]),
    (r"(?:fica girando|gira sem parar|girando|spin)", lambda m: [("Spin", "selected", "", 1, "")]),
    (r"(?:para de girar|parar|pare|para|stop|stop spinning)", lambda m: [("Stop", "all", "", 1, "")]),
    (rf"(?:gira|girar|gire|roda|rodar|rode|rotaciona|rotacionar|vira|virar|vire|rotate|turn)(?:{_IT})?",
     lambda m: [("Rotate", "selected", "", 1, "")]),
    (rf"(?:(?:muda|mudar|mude|troca|trocar|troque)(?: a)? cor(?:{_IT})?|outra cor|nova cor|change color)",
     lambda m: [("Color", "selected", "", 1, "")]),
    (rf"(?:(?:fica|deixa|deixar|deixe|pinta|pintar|pinte|muda|mudar|mude|troca|trocar|make|paint|cor|color)(?:{_IT})?(?: (?:para|pra|de|it|cor))*\s)?({_COLORS_RE})",
     lambda m: [("Color", "selected", "", 1, COLOR_WORDS[m[1]])]),
    (r"(?:vem|venha|volta|traz|traga)(?: (?:aqui|pra ca|para ca))|come here|reset|resetar|reinicia",
     lambda m: [("Reset", "selected", "", 1, "")]),
    (r"(?:enfileira|enfileirar|alinha|alinhar|organiza|organizar|arruma|arrumar)(?: (?:tudo|todos|as formas|os objetos))?|line up",
     lambda m: [("LineUp", "", "", 1, "")]),
    (r"(?:ajuda|help|socorro|mostra a ajuda|mostrar ajuda|comandos)", lambda m: [("Help", "", "", 1, "")]),
]
_RULES = [(re.compile(p), f) for p, f in _RULES]

_REPLIES = {
    "pt": {"Create": "Criado.", "Remove": "Removido.", "Undo": "Desfeito.", "Duplicate": "Duplicado.",
           "Color": "Cor alterada.", "Help": "Abrindo a ajuda.", "LineUp": "Enfileirado.",
           "Spin": "Girando.", "Stop": "Parado.", "Reset": "De volta."},
    "en": {"Create": "Created.", "Remove": "Removed.", "Undo": "Undone.", "Duplicate": "Duplicated.",
           "Color": "Color changed.", "Help": "Showing help.", "LineUp": "Lined up.",
           "Spin": "Spinning.", "Stop": "Stopped.", "Reset": "Back here."},
}


def normalize(text: str) -> str:
    t = unicodedata.normalize("NFKD", text.lower())
    t = "".join(c for c in t if not unicodedata.combining(c))
    t = re.sub(r"[^a-z0-9 ]+", " ", t)
    t = re.sub(r"\s+", " ", t).strip()
    return re.sub(_PLEASE, "", t).strip()


def quick_match(text: str, lang: str | None) -> dict | None:
    """Return a result for simple commands without calling Claude, or None."""
    t = normalize(text)
    if not t:
        return None
    for rx, build in _RULES:
        m = rx.fullmatch(t)
        if m:
            actions = [{"action": a, "target": tg, "shape": s, "amount": n, "color": c}
                       for a, tg, s, n, c in build(m)]
            first = actions[0]["action"]
            replies = _REPLIES["pt" if lang == "pt" else "en"]
            return {"actions": actions, "reply": replies.get(first, "OK."), "quick": True}
    return None
