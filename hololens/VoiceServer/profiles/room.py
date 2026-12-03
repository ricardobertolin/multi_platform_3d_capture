"""Profile 'room' (HoloRoom app): real-size virtual furniture placed in the user's real room.

The HoloLens sends the furniture (size, position relative to the user, facing) and the distances from the user to the
real walls; Claude answers with actions executed on the HoloLens (RoomVoice.Execute).
Simple Portuguese/English commands are matched locally by quick_match (no Claude call).
"""

import re
import unicodedata

KINDS = ["sofa", "armchair", "coffee table", "dining table", "chair", "bed", "wardrobe", "bookshelf",
         "tv stand", "desk", "lamp", "rug", "plant"]
ACTIONS = ["Add", "Remove", "RemoveAll", "Duplicate", "Undo", "Move", "Rotate", "FaceUser", "AgainstWall",
           "PlaceNear", "Color", "Select", "Help", "SaveLayout", "LoadLayout", "ShowWalls"]
SIDES = ["", "left", "right", "closer", "farther", "front", "behind", "back"]

SYSTEM_PROMPT = """You are the interior-design assistant of HoloRoom, a HoloLens 2 app that places REAL-SIZE virtual furniture in the user's REAL room. The user speaks Portuguese or English (speech recognition: expect errors, interpret generously). Reply in the user's language.

Each request comes with the scene as JSON:
- "furniture": pieces with id (e.g. "sofa_1"), type, name_pt, color, width_cm/depth_cm/height_cm, position relative to the user's head on the floor: right_cm (+ right / - left) and forward_cm (+ in front), facing_deg = where the FRONT of the piece points (0 = away from the user, 180 = towards the user, 90 = to the user's right, -90 = left), overlaps (another piece or "parede/objeto real" if it intersects something).
- "walls_from_user": distance in cm from the user to the real walls in front / behind / left / right (-1 = not found).
- "room": walls_source ("scene understanding" = exact wall planes, "spatial mesh" = rough), walls_detected, size_a_cm / size_b_cm = room size between opposite walls (-1 = unknown), ceiling_height_cm.
- each piece also has nearest_wall_cm = gap to the closest real wall (0 = touching, -1 = unknown).
- "selected" / "looking_at": ids of the selected piece and the piece the user looks at.
- "catalog": available types with their sizes (width x depth x height).

Actions (executed in order). Fields: action, target, kind, reference, side, amount, color.
- Add: new piece of "kind" (one of the catalog types) on the floor ~1.5 m in front of the user, facing them. amount = how many (default 1). color optional "#RRGGBB". New pieces can then be addressed with target "new".
- Remove: delete target(s). RemoveAll: delete everything (only if clearly asked).
- Duplicate: copy of the target next to it.
- Undo: undo the previous change.
- Move: move target relative to the USER's view. side = left | right | closer | farther, amount = meters (e.g. 0.5).
- Rotate: turn target around the vertical axis, amount = degrees (+ = clockwise seen from above, e.g. 90, -90, 180).
- FaceUser: turn target so its front faces the user.
- AgainstWall: push target against the real wall and turn its back to it. side = back (behind the piece, default) | left | right | front | behind (directions relative to the USER: "the wall on my left" = left, "the wall in front of me" = front, "the wall behind me" = behind).
- PlaceNear: put target next to the reference piece, side = left | right | front | behind (in the REFERENCE piece's own frame: front = where it faces), amount = gap in meters (e.g. 0.4 for a coffee table in front of a sofa, 0.05 for side by side). Seats placed in front face the reference.
- Color: color target with "#RRGGBB".
- Select: make target the selected piece.
- Help: show the help panel.
- SaveLayout / LoadLayout: save or restore the furniture layout in slot target "1", "2" or "3" (default "1"; "layout B" = "2"). The current layout is also saved automatically.
- ShowWalls: show (amount 1) or hide (amount 0) the outlines of the detected real walls/floor.

target / reference: an id from the scene, several ids separated by commas, "selected" (this / it / esse; prefer looking_at), "new" (pieces created by Add or Duplicate earlier in this same answer), "all", or "" when not used. kind is "" except for Add. side is "" when not used. amount 1 when not used. color "" when not used.

Typical layouts: sofa against a wall, coffee table 40 cm in front of the sofa, TV stand against the opposite wall facing the sofa (use AgainstWall then the sofa can FaceUser or Rotate), chairs around a dining table (PlaceNear left/right/front/behind with gap 0.05), rug under the coffee table (PlaceNear with the coffee table, side front gap 0 or same position), bed with the headboard (back) against a wall.

Questions without changes ("does a queen bed fit here?", "how much space is left?", "what size is the room?") -> no actions; answer in "reply" using the room size, sizes and wall distances (be concrete, in cm). Leave at least 60-80 cm to walk between pieces.

"reply": short answer in the user's language (max 30 words). If something cannot be done, say so."""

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
                    "kind": {"type": "string", "enum": [""] + KINDS},
                    "reference": {"type": "string"},
                    "side": {"type": "string", "enum": SIDES},
                    "amount": {"type": "number"},
                    "color": {"type": "string"},
                },
                "required": ["action", "target", "kind", "reference", "side", "amount", "color"],
                "additionalProperties": False,
            },
        },
        "reply": {"type": "string"},
    },
    "required": ["actions", "reply"],
    "additionalProperties": False,
}

# ---------------------------------------------------------------------------------- quick commands (no Claude)

KIND_WORDS = {
    "sofa": "sofa", "armchair": "armchair", "poltrona": "armchair",
    "mesa de centro": "coffee table", "coffee table": "coffee table",
    "mesa de jantar": "dining table", "mesa": "dining table", "dining table": "dining table", "table": "dining table",
    "cadeira": "chair", "chair": "chair", "cama": "bed", "bed": "bed",
    "guarda roupa": "wardrobe", "guarda-roupa": "wardrobe", "armario": "wardrobe", "wardrobe": "wardrobe",
    "estante": "bookshelf", "bookshelf": "bookshelf", "rack": "tv stand", "tv": "tv stand", "televisao": "tv stand",
    "escrivaninha": "desk", "desk": "desk", "luminaria": "lamp", "abajur": "lamp", "lamp": "lamp",
    "tapete": "rug", "rug": "rug", "planta": "plant", "vaso": "plant", "plant": "plant",
}
_KINDS_RE = "|".join(sorted(KIND_WORDS, key=len, reverse=True))


def _slot(word):
    return {"2": "2", "dois": "2", "two": "2", "3": "3", "tres": "3", "three": "3"}.get(word or "", "1")


def _a(action, target="", kind="", reference="", side="", amount=1, color=""):
    return {"action": action, "target": target, "kind": kind, "reference": reference, "side": side,
            "amount": amount, "color": color}


_RULES = [
    (rf"(?:adiciona|adicionar|adicione|coloca|colocar|coloque|cria|criar|bota|botar|poe|add|put)(?: (?:um|uma|a|an|the))? ({_KINDS_RE})",
     lambda m: [_a("Add", kind=KIND_WORDS[m[1]])]),
    (r"(?:desfaz|desfazer|desfaca|undo)", lambda m: [_a("Undo")]),
    (r"(?:remove|remover|apaga|apagar|tira|tirar|exclui|excluir)(?: (?:isso|esse|essa|ele|ela|this|it))?",
     lambda m: [_a("Remove", target="selected")]),
    (r"(?:gira|girar|vira|virar|rotaciona|rotate|turn)(?: (?:isso|esse|essa|ele|ela|this|it))?",
     lambda m: [_a("Rotate", target="selected", amount=90)]),
    (r"(?:encosta|encostar|encoste|cola|colar)(?: (?:isso|esse|essa|ele|ela))?(?: na parede)?|against the wall",
     lambda m: [_a("AgainstWall", target="selected", side="back")]),
    (r"(?:vira|virar|vire)(?: (?:isso|esse|essa|ele|ela))? (?:para|pra) mim|face me",
     lambda m: [_a("FaceUser", target="selected")]),
    (r"(?:duplica|duplicar|copia|copiar|duplicate)(?: (?:isso|esse|essa|ele|ela|this|it))?",
     lambda m: [_a("Duplicate", target="selected")]),
    (r"(?:ajuda|help)", lambda m: [_a("Help")]),
    (r"(?:salva|salvar|salve|grava|gravar|save)(?: o| a)? (?:layout|arranjo|disposicao|sala|quarto)(?: (1|2|3|um|dois|tres|one|two|three))?",
     lambda m: [_a("SaveLayout", target=_slot(m[1]))]),
    (r"(?:carrega|carregar|carregue|abre|abrir|volta|voltar|restaura|load)(?: o| a| pro| para o)? (?:layout|arranjo|disposicao)(?: (1|2|3|um|dois|tres|one|two|three))?",
     lambda m: [_a("LoadLayout", target=_slot(m[1]))]),
    (r"(?:mostra|mostrar|mostre|show)(?: as| the)? (?:paredes|walls)", lambda m: [_a("ShowWalls", amount=1)]),
    (r"(?:esconde|esconder|esconda|oculta|hide)(?: as| the)? (?:paredes|walls)", lambda m: [_a("ShowWalls", amount=0)]),
]
_RULES = [(re.compile(p), f) for p, f in _RULES]
_REPLIES = {"pt": "Feito.", "en": "Done."}


def _normalize(text: str) -> str:
    t = unicodedata.normalize("NFKD", text.lower())
    t = "".join(c for c in t if not unicodedata.combining(c))
    t = re.sub(r"[^a-z0-9 -]+", " ", t)
    t = re.sub(r"\s+", " ", t).strip()
    return re.sub(r"^(?:(?:por favor|ok|agora|entao|please|now)\s+)*", "", t).strip()


def quick_match(text: str, lang: str | None) -> dict | None:
    t = _normalize(text)
    for rx, build in _RULES:
        m = rx.fullmatch(t)
        if m:
            return {"actions": build(m), "reply": _REPLIES["pt" if lang == "pt" else "en"], "quick": True}
    return None
