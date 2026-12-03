using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.MixedReality.Toolkit.Input;
using Microsoft.MixedReality.Toolkit.UI;
using Microsoft.MixedReality.Toolkit.Utilities;
using UnityEngine;

/// <summary>
/// Chess on a real table: 40 cm board (5 cm squares), pieces made in code (ChessPieceMesh), full rules (ChessRules),
/// computer opponent (ChessAI, background thread) or two players.
/// Moving: grab a piece (pinch near it or with the hand ray) and drop it on a square, OR tap the piece then tap
/// the square. Legal squares light up green (orange = capture); last move blue; king in check red.
/// </summary>
public class ChessGame : PlayGame
{
    public override string Title => "Chess";
    public override string Description => "vs computer (3 levels)\nor 2 players";

    const float S = 0.05f;          // square size (m)
    const float Top = 0.018f;       // board surface height
    const float Border = 0.025f;

    static readonly Color Light = new Color(0.90f, 0.80f, 0.60f), Dark = new Color(0.52f, 0.33f, 0.19f);
    static readonly Color WhitePiece = new Color(0.96f, 0.93f, 0.85f), BlackPiece = new Color(0.40f, 0.17f, 0.10f);
    static readonly Color SelColor = new Color(1f, 0.85f, 0.2f), MoveColor = new Color(0.35f, 0.85f, 0.35f),
                          CapColor = new Color(1f, 0.5f, 0.15f), LastColor = new Color(0.45f, 0.65f, 0.95f),
                          CheckColor = new Color(1f, 0.2f, 0.2f), HintColor = new Color(0.9f, 0.35f, 0.95f),
                          HoverColor = new Color(0.3f, 0.9f, 1f);
    static readonly string[] PieceNames = { "", "Pawn", "Knight", "Bishop", "Rook", "Queen", "King" };

    ChessPosition pos;
    readonly List<ChessPosition> history = new List<ChessPosition>();
    readonly List<ChessMove?> moveHistory = new List<ChessMove?>();
    ChessMove? lastMove, hint;
    float hintUntil;
    int selected = -1;
    List<ChessMove> legal = new List<ChessMove>();

    bool vsComputer = true;
    int humanSide = 1;
    int level = 2;
    bool thinking;
    int searchId;

    Transform content, piecesRoot, graveyard;
    readonly Renderer[] tiles = new Renderer[64];
    readonly PieceView[] at = new PieceView[64];
    TextMesh status;
    bool built;

    // what you point at / look at, and the piece in your hand
    Component pointerHover;       // PieceView or SquareView focused by a hand (near or ray)
    int hoverSq = -1, dropSq = -1;
    PieceView held;
    TextMesh hoverLabel;
    LineRenderer dropLine;

    // ---------------- PlayGame ----------------

    public override IEnumerable<(string phrase, Action action)> Commands() => new (string, Action)[]
    {
        ("new game", NewGame), ("restart game", NewGame),
        ("undo move", UndoMove), ("undo", UndoMove), ("take back", UndoMove),
        ("hint", ShowHint), ("help me", ShowHint),
        ("two players", () => SetMode(false)), ("play computer", () => SetMode(true)), ("against computer", () => SetMode(true)),
        ("play black", () => SetSide(-1)), ("play white", () => SetSide(1)),
        ("easy", () => SetLevel(1)), ("medium", () => SetLevel(2)), ("hard", () => SetLevel(3)),
        ("flip board", FlipBoard),
    };

    public override IEnumerable<(string label, Action action)> MenuItems() => new (string, Action)[]
    {
        ("New game", NewGame), ("Undo", UndoMove), ("Hint", ShowHint),
        ("Players", () => SetMode(!vsComputer)), ("Level", () => SetLevel(level % 3 + 1)), ("Side", () => SetSide(-humanSide)),
    };

    const string H = "<color=#FFD633>", E = "</color>";
    public override string HelpEn =>
        H + "CHESS" + E + "\n" +
        "Move: grab a piece and drop it on a square,\n" +
        "  or tap the piece, then tap the square.\n" +
        "  <color=#55DD55>green</color> = legal, <color=#FF8833>orange</color> = capture, <color=#7FA6F2>blue</color> = last move\n" +
        "  <color=#55E6FF>cyan</color> = the piece you point at / look at (its moves\n" +
        "  show faintly); while held, the target square lights up\n" +
        H + "GAME" + E + "  new game - undo move - hint\n" +
        H + "MODE" + E + "  play computer - two players\n" +
        "     easy / medium / hard\n" +
        "     play white / play black - flip board\n" +
        "Promotion is always to a queen.";
    public override string HelpPt =>
        H + "XADREZ" + E + "\n" +
        "Mover: pegue uma peça e solte numa casa,\n" +
        "  ou toque a peça e depois a casa.\n" +
        "  <color=#55DD55>verde</color> = válido, <color=#FF8833>laranja</color> = captura, <color=#7FA6F2>azul</color> = último lance\n" +
        "  <color=#55E6FF>ciano</color> = a peça que você aponta / olha (os lances\n" +
        "  dela aparecem fracos); segurando, a casa de destino acende\n" +
        H + "JOGO" + E + "  new game - undo move - hint (dica)\n" +
        H + "MODO" + E + "  play computer - two players\n" +
        "     easy / medium / hard (fácil, médio, difícil)\n" +
        "     play white / play black - flip board\n" +
        "Promoção é sempre para dama.";

    public override void OnOpen()
    {
        EnsureBuilt();
        UpdateStatus();
        MaybeComputerMove();
    }

    public override void OnClose()
    {
        held = null; pointerHover = null; hoverSq = dropSq = -1;
        searchId++; // forget a running search
        thinking = false;
    }

    // ---------------- building ----------------

    void EnsureBuilt()
    {
        if (built) return;
        built = true;
        content = new GameObject("Board").transform;
        content.SetParent(transform, false);

        float half = 4 * S + Border;
        Box(content, "frame", new Vector3(0, Top / 2 - 0.001f, 0), new Vector3(2 * half, Top - 0.002f, 2 * half), new Color(0.30f, 0.18f, 0.10f));
        for (int sq = 0; sq < 64; sq++)
        {
            var tile = Box(content, "square " + ChessRules.SquareName(sq), SquareLocal(sq) + Vector3.down * 0.002f,
                           new Vector3(S, 0.004f, S), BaseColor(sq), collider: true);
            tile.AddComponent<SquareView>().Init(this, sq);
            tiles[sq] = tile.GetComponent<Renderer>();
        }
        // coordinates a-h / 1-8 on the border
        for (int i = 0; i < 8; i++)
        {
            var f = Text(content, ((char)('a' + i)).ToString(), new Vector3((i - 3.5f) * S, Top + 0.001f, -4 * S - Border / 2), 0.0035f, new Color(0.95f, 0.85f, 0.6f));
            f.transform.localRotation = Quaternion.Euler(90, 0, 0);
            var r = Text(content, (i + 1).ToString(), new Vector3(-4 * S - Border / 2, Top + 0.001f, (i - 3.5f) * S), 0.0035f, new Color(0.95f, 0.85f, 0.6f));
            r.transform.localRotation = Quaternion.Euler(90, 0, 0);
        }
        piecesRoot = new GameObject("Pieces").transform;
        piecesRoot.SetParent(content, false);
        graveyard = new GameObject("Captured").transform;
        graveyard.SetParent(content, false);

        status = Text(transform, "", new Vector3(0, 0.16f, 4 * S + Border + 0.02f), 0.0045f, Color.white);
        hoverLabel = Text(transform, "", Vector3.zero, 0.0024f, new Color(0.75f, 0.95f, 1f));
        hoverLabel.gameObject.SetActive(false);
        var dl = new GameObject("drop line");
        dl.transform.SetParent(transform, false);
        dropLine = dl.AddComponent<LineRenderer>();
        dropLine.useWorldSpace = true;
        dropLine.widthMultiplier = 0.0025f;
        dropLine.positionCount = 2;
        dropLine.sharedMaterial = unlitMaterial;
        dropLine.enabled = false;
        CreateMoveHandle(new Vector3(0, 0.01f, -half - 0.03f), new Vector3(0.22f, 0.016f, 0.022f));
        NewGame();
    }

    static Vector3 SquareLocal(int sq) => new Vector3((sq % 8 - 3.5f) * S, Top, (sq / 8 - 3.5f) * S);
    static Color BaseColor(int sq) => (sq % 8 + sq / 8) % 2 == 0 ? Dark : Light; // a1 is dark

    PieceView CreatePiece(int code, int sq)
    {
        int type = Math.Abs(code), side = Math.Sign(code);
        var go = new GameObject((side > 0 ? "white " : "black ") + "PNBRQK"[type - 1]);
        go.transform.SetParent(piecesRoot, false);
        go.transform.localPosition = SquareLocal(sq);
        go.transform.localRotation = Quaternion.Euler(0, side > 0 ? 0 : 180, 0);
        go.AddComponent<MeshFilter>().sharedMesh = ChessPieceMesh.Get(type);
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = material;
        mr.material.color = side > 0 ? WhitePiece : BlackPiece;
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        var col = go.AddComponent<CapsuleCollider>();
        float h = ChessPieceMesh.Height(type);
        col.radius = 0.02f; col.height = h + 0.012f; col.center = new Vector3(0, (h + 0.012f) / 2, 0); // generous: easier to grab
        go.AddComponent<NearInteractionGrabbable>();
        var manip = go.AddComponent<ObjectManipulator>();
        manip.ManipulationType = ManipulationHandFlags.OneHanded;
        go.AddComponent<RotationAxisConstraint>().ConstraintOnRotation = AxisFlags.XAxis | AxisFlags.YAxis | AxisFlags.ZAxis;
        var view = go.AddComponent<PieceView>();
        view.Init(this, code, sq, manip, mr);
        return view;
    }

    void RebuildPieces()
    {
        // detach first: Destroy happens at the end of the frame and the graveyard counts its children
        foreach (var root in new[] { piecesRoot, graveyard })
            foreach (var c in root.Cast<Transform>().ToList()) { c.gameObject.SetActive(false); c.SetParent(null); Destroy(c.gameObject); }
        Array.Clear(at, 0, 64);
        held = null; pointerHover = null;
        for (int sq = 0; sq < 64; sq++)
            if (pos.b[sq] != 0) at[sq] = CreatePiece(pos.b[sq], sq);
        // captured pieces beside the board
        var start = ChessPosition.Start();
        foreach (int side in new[] { 1, -1 })
            for (int t = ChessPosition.P; t <= ChessPosition.Q; t++)
            {
                int missing = start.b.Count(c => c == t * side) - pos.b.Count(c => c == t * side);
                for (int i = 0; i < missing; i++) ToGraveyard(CreatePiece(t * side, 0), false);
            }
        RefreshInteractivity();
    }

    void ToGraveyard(PieceView v, bool animate)
    {
        v.Interactive(false);
        v.square = -1;
        v.transform.SetParent(graveyard, true);
        int side = Math.Sign(v.code);
        int n = graveyard.GetComponentsInChildren<PieceView>().Count(p => Math.Sign(p.code) == side) - 1;
        // white's lost pieces on white's right, black's on the other side
        float x = side > 0 ? 4 * S + Border + 0.03f + (n / 8) * 0.04f : -(4 * S + Border + 0.03f + (n / 8) * 0.04f);
        float z = side > 0 ? (-3.5f + n % 8) * S : (3.5f - n % 8) * S;
        var target = new Vector3(x, 0.002f, z);
        if (animate) StartCoroutine(Animate(v.transform, target, 0.35f, 0.08f));
        else v.transform.localPosition = target;
    }

    // ---------------- game flow ----------------

    public void NewGame()
    {
        EnsureBuilt();
        searchId++; thinking = false;
        pos = ChessPosition.Start();
        history.Clear(); moveHistory.Clear();
        lastMove = null; hint = null; selected = -1;
        RebuildPieces();
        RefreshTiles();
        UpdateStatus();
        MaybeComputerMove();
    }

    void UndoMove()
    {
        if (history.Count == 0) { Sfx.Play(Sfx.Kind.Error, transform.position); return; }
        searchId++; thinking = false;
        int plies = vsComputer && history.Count >= 2 && pos.side == humanSide ? 2 : 1;
        for (int i = 0; i < plies && history.Count > 0; i++)
        {
            pos = history[history.Count - 1];
            history.RemoveAt(history.Count - 1);
            moveHistory.RemoveAt(moveHistory.Count - 1);
        }
        lastMove = moveHistory.Count > 0 ? moveHistory[moveHistory.Count - 1] : null;
        selected = -1; hint = null;
        RebuildPieces();
        RefreshTiles();
        UpdateStatus();
        MaybeComputerMove();
    }

    void SetMode(bool computer)
    {
        vsComputer = computer;
        DebugPanel.SetAction(computer ? $"chess: vs computer ({LevelName})" : "chess: two players");
        RefreshInteractivity();
        UpdateStatus();
        MaybeComputerMove();
    }

    void SetLevel(int l)
    {
        level = Mathf.Clamp(l, 1, 3);
        DebugPanel.SetAction("chess level: " + LevelName);
        UpdateStatus();
    }

    string LevelName => level == 1 ? "easy" : level == 2 ? "medium" : "hard";

    void SetSide(int side)
    {
        humanSide = side;
        vsComputer = true;
        content.localRotation = Quaternion.Euler(0, side > 0 ? 0 : 180, 0);
        NewGame();
    }

    void FlipBoard() => content.localRotation = Quaternion.Euler(0, content.localEulerAngles.y + 180, 0);

    bool HumanTurn => !vsComputer || pos.side == humanSide;

    void MaybeComputerMove()
    {
        if (!isActiveAndEnabled || !vsComputer || pos.side == humanSide || thinking) return;
        var st = ChessRules.Status(pos);
        if (st == ChessStatus.Checkmate || st == ChessStatus.Stalemate || st == ChessStatus.Draw) return;
        StartCoroutine(ComputerMove());
    }

    IEnumerator ComputerMove()
    {
        thinking = true;
        int id = ++searchId;
        UpdateStatus();
        var snapshot = pos.Clone();
        int lv = level;
        var task = Task.Run(() => ChessAI.BestMove(snapshot, lv));
        float t0 = Time.time;
        while (!task.IsCompleted || Time.time - t0 < 0.6f) yield return null;
        if (id != searchId) yield break; // game changed meanwhile
        thinking = false;
        if (task.Exception != null) { Debug.LogWarning("[CubeVoice] chess AI: " + task.Exception.GetBaseException().Message); yield break; }
        if (task.Result.HasValue) Apply(task.Result.Value);
        else UpdateStatus();
    }

    void ShowHint()
    {
        if (!HumanTurn || thinking) return;
        var snapshot = pos.Clone();
        StartCoroutine(HintRoutine(Task.Run(() => ChessAI.BestMove(snapshot, 3))));
    }

    IEnumerator HintRoutine(Task<ChessMove?> task)
    {
        DebugPanel.SetAction("thinking of a hint...");
        while (!task.IsCompleted) yield return null;
        if (task.Exception != null || !task.Result.HasValue) yield break;
        hint = task.Result.Value;
        hintUntil = Time.time + 4f;
        DebugPanel.SetAction("hint: " + hint.Value);
        Sfx.Play(Sfx.Kind.Select, transform.position);
        RefreshTiles();
    }

    void Update()
    {
        if (hint.HasValue && Time.time > hintUntil) { hint = null; RefreshTiles(); }
        if (!built) return;
        var head = Camera.main.transform;

        // hover: a hand pointer (near grab or ray) wins, otherwise where your head points
        int pointerSq = pointerHover is PieceView pv ? pv.square : pointerHover is SquareView sv ? sv.Square : -1;
        int gazeSq = -1;
        if (pointerSq < 0 && Physics.Raycast(head.position, head.forward, out var hit, 2.5f, 1, QueryTriggerInteraction.Ignore))
        {
            var p = hit.collider.GetComponent<PieceView>();
            var s = hit.collider.GetComponent<SquareView>();
            if (p != null && p.Game == this) gazeSq = p.square;
            else if (s != null && s.Game == this) gazeSq = s.Square;
        }
        int newHover = held != null ? -1 : pointerSq >= 0 ? pointerSq : gazeSq;
        int newDrop = held != null ? SquareUnder(held) : -1;
        if (newHover != hoverSq || newDrop != dropSq)
        {
            hoverSq = newHover; dropSq = newDrop;
            RefreshTiles();
        }
        UpdateHoverLabel(head);
        UpdateDropLine();
    }

    public void SetPointerHover(Component c, bool on)
    {
        if (on) pointerHover = c;
        else if (pointerHover == c) pointerHover = null;
    }

    int SquareUnder(PieceView v)
    {
        Vector3 local = content.InverseTransformPoint(v.transform.position);
        int f = Mathf.RoundToInt(local.x / S + 3.5f), r = Mathf.RoundToInt(local.z / S + 3.5f);
        return f >= 0 && f < 8 && r >= 0 && r < 8 ? r * 8 + f : -1;
    }

    bool Movable(int sq) => sq >= 0 && pos.b[sq] != 0 && Math.Sign(pos.b[sq]) == pos.side && HumanTurn && !thinking;

    void UpdateHoverLabel(Transform head)
    {
        int sq = held != null ? dropSq : hoverSq;
        if (sq < 0) { hoverLabel.gameObject.SetActive(false); return; }
        string name = ChessRules.SquareName(sq);
        float top = 0.01f;
        string text;
        if (held != null)
        {
            bool ok = legal.Any(m => m.from == held.square && m.to == sq);
            text = sq == held.square ? "back to " + name
                 : ok ? $"<color=#66FF77>drop: {PieceNames[Math.Abs(held.code)]} to {name}</color>"
                      : $"<color=#FF6666>{name} - not allowed</color>";
        }
        else if (pos.b[sq] != 0)
        {
            int code = pos.b[sq];
            text = $"{(code > 0 ? "White" : "Black")} {PieceNames[Math.Abs(code)]} {name}";
            if (selected >= 0 && legal.Any(m => m.from == selected && m.to == sq)) text = $"<color=#FF9944>capture {text}</color>";
            else if (Movable(sq)) text += selected == sq ? "  <color=#FFD633>(selected)</color>" : "  <color=#99EEFF>- grab or tap</color>";
            top = ChessPieceMesh.Height(Math.Abs(code)) + 0.012f;
        }
        else
        {
            bool ok = selected >= 0 && legal.Any(m => m.from == selected && m.to == sq);
            text = ok ? $"<color=#66FF77>move here: {name}</color>" : name;
        }
        Vector3 p = held != null ? held.transform.position + transform.up * 0.06f
                                 : transform.TransformPoint(SquareLocal(sq)) + transform.up * (top + 0.012f);
        hoverLabel.gameObject.SetActive(true);
        hoverLabel.text = text;
        hoverLabel.transform.position = p;
        hoverLabel.transform.rotation = Quaternion.LookRotation(p - head.position, Vector3.up);
    }

    void UpdateDropLine()
    {
        bool on = held != null && dropSq >= 0 && dropSq != held.square;
        dropLine.enabled = on;
        if (!on) return;
        bool ok = legal.Any(m => m.from == held.square && m.to == dropSq);
        dropLine.material.color = ok ? MoveColor : CheckColor;
        dropLine.SetPosition(0, held.transform.position);
        dropLine.SetPosition(1, transform.TransformPoint(SquareLocal(dropSq)) + transform.up * 0.002f);
    }

    // ---------------- input ----------------

    /// <summary>Tap on a square or on a piece standing on it.</summary>
    public void OnSquareTapped(int sq)
    {
        if (!HumanTurn || thinking) return;
        if (selected >= 0 && legal.Any(m => m.from == selected && m.to == sq)) { TryMove(selected, sq); return; }
        Select(pos.b[sq] != 0 && Math.Sign(pos.b[sq]) == pos.side ? sq : -1);
    }

    public void OnPieceGrabbed(PieceView v)
    {
        if (!HumanTurn || thinking || Math.Sign(v.code) != pos.side) return;
        held = v;
        Select(v.square);
    }

    public void OnPieceDropped(PieceView v)
    {
        if (held == v) held = null;
        dropSq = -1;
        int to = SquareUnder(v);
        if (to >= 0 && to != v.square && HumanTurn && !thinking && legal.Any(m => m.from == v.square && m.to == to))
        {
            TryMove(v.square, to, dropped: true);
            return;
        }
        if (to != v.square && Vector3.Distance(v.transform.localPosition, SquareLocal(v.square)) > S * 0.6f)
            Sfx.Play(Sfx.Kind.Error, v.transform.position);
        StartCoroutine(Animate(v.transform, SquareLocal(v.square), 0.2f, 0f));
        RefreshTiles();
    }

    void Select(int sq)
    {
        selected = sq;
        legal = ChessRules.Legal(pos);
        if (sq >= 0) Sfx.Play(Sfx.Kind.Click, transform.TransformPoint(SquareLocal(sq)), 0.5f);
        RefreshTiles();
    }

    void TryMove(int from, int to, bool dropped = false)
    {
        var options = ChessRules.Legal(pos).Where(m => m.from == from && m.to == to).ToList();
        if (options.Count == 0) { Sfx.Play(Sfx.Kind.Error, transform.position); return; }
        var move = options.FirstOrDefault(m => m.promo == ChessPosition.Q || m.promo == 0);
        Apply(move, dropped);
    }

    void Apply(ChessMove m, bool dropped = false)
    {
        history.Add(pos);
        moveHistory.Add(m);
        var before = pos;
        pos = ChessRules.Make(pos, m);
        lastMove = m; selected = -1; hint = null;

        // captured piece
        int capSq = m.enPassant ? m.to - 8 * Math.Sign(before.b[m.from]) : m.to;
        if (at[capSq] != null && capSq != m.from) { ToGraveyard(at[capSq], true); at[capSq] = null; }
        // moving piece
        var v = at[m.from];
        at[m.from] = null;
        if (v != null)
        {
            at[m.to] = v;
            v.square = m.to;
            if (m.promo != 0) v.SetType(m.promo * Math.Sign(v.code));
            StartCoroutine(Animate(v.transform, SquareLocal(m.to), dropped ? 0.12f : 0.35f, dropped ? 0f : 0.05f));
        }
        if (m.castling)
        {
            int rf = m.to > m.from ? m.from + 3 : m.from - 4, rt = m.to > m.from ? m.from + 1 : m.from - 1;
            var rook = at[rf]; at[rf] = null; at[rt] = rook;
            if (rook != null) { rook.square = rt; StartCoroutine(Animate(rook.transform, SquareLocal(rt), 0.35f, 0.05f)); }
        }

        var st = ChessRules.Status(pos);
        Vector3 where = transform.TransformPoint(SquareLocal(m.to));
        if (st == ChessStatus.Checkmate) Sfx.Play(Sfx.Kind.Win, where);
        else if (st == ChessStatus.Check) Sfx.Play(Sfx.Kind.Check, where);
        else Sfx.Play(m.capture ? Sfx.Kind.Capture : Sfx.Kind.Place, where);

        legal = ChessRules.Legal(pos);
        RefreshInteractivity();
        RefreshTiles();
        UpdateStatus();
        MaybeComputerMove();
    }

    void RefreshInteractivity()
    {
        if (pos == null) return;
        foreach (var v in at)
            if (v != null) v.Interactive(Math.Sign(v.code) == pos.side && (!vsComputer || pos.side == humanSide));
    }

    // ---------------- visuals ----------------

    void RefreshTiles()
    {
        if (!built) return;
        for (int sq = 0; sq < 64; sq++) tiles[sq].material.color = BaseColor(sq);
        if (lastMove.HasValue)
        {
            Tint(lastMove.Value.from, LastColor, 0.55f);
            Tint(lastMove.Value.to, LastColor, 0.55f);
        }
        if (ChessRules.InCheck(pos, pos.side)) Tint(ChessRules.FindKing(pos, pos.side), CheckColor, 0.75f);
        // looking at one of your pieces (nothing selected): preview where it can go
        if (hoverSq >= 0 && selected < 0 && Movable(hoverSq))
            foreach (var m in legal.Where(m => m.from == hoverSq)) Tint(m.to, m.capture ? CapColor : MoveColor, 0.35f);
        if (hoverSq >= 0) Tint(hoverSq, HoverColor, 0.5f);
        if (selected >= 0)
        {
            Tint(selected, SelColor, 0.8f);
            foreach (var m in legal.Where(m => m.from == selected)) Tint(m.to, m.capture ? CapColor : MoveColor, 0.7f);
            if (hoverSq >= 0 && legal.Any(m => m.from == selected && m.to == hoverSq))
                tiles[hoverSq].material.color = Color.Lerp(MoveColor, Color.white, 0.35f); // "this is where it goes"
        }
        if (hint.HasValue) { Tint(hint.Value.from, HintColor, 0.8f); Tint(hint.Value.to, HintColor, 0.8f); }
        if (held != null && dropSq >= 0 && dropSq != held.square)
        {
            bool ok = legal.Any(m => m.from == held.square && m.to == dropSq);
            tiles[dropSq].material.color = ok ? Color.Lerp(MoveColor, Color.white, 0.35f) : Color.Lerp(BaseColor(dropSq), CheckColor, 0.8f);
        }
        // pieces: hovered glows cyan, selected yellow and a bit bigger, held bigger still
        foreach (var v in at)
            if (v != null)
                v.SetLook(v == held || v.square == selected ? SelColor : v.square == hoverSq ? HoverColor : (Color?)null,
                          v == held ? 1.15f : v.square == selected ? 1.1f : v.square == hoverSq ? 1.05f : 1f);
    }

    void Tint(int sq, Color c, float k)
    {
        if (sq < 0) return;
        tiles[sq].material.color = Color.Lerp(BaseColor(sq), c, k);
    }

    void UpdateStatus()
    {
        if (!built) return;
        var st = ChessRules.Status(pos);
        string side = pos.side > 0 ? "White" : "Black";
        string who = vsComputer ? (pos.side == humanSide ? "Your move" : "Computer") : side + " to move";
        string text;
        DebugPanel.Status ds = DebugPanel.Status.Idle;
        switch (st)
        {
            case ChessStatus.Checkmate:
                bool youWon = vsComputer && pos.side != humanSide;
                text = vsComputer ? (youWon ? "<color=#55FF77>CHECKMATE - YOU WIN!</color>" : "<color=#FF5555>CHECKMATE - computer wins</color>")
                                  : $"<color=#55FF77>CHECKMATE - {(pos.side > 0 ? "Black" : "White")} wins</color>";
                ds = DebugPanel.Status.Done;
                break;
            case ChessStatus.Stalemate: text = "Stalemate - draw"; break;
            case ChessStatus.Draw: text = "Draw"; break;
            default:
                text = thinking ? "<color=#FFD633>Computer thinking...</color>" : who;
                if (st == ChessStatus.Check) { text += "  <color=#FF5555>CHECK!</color>"; ds = DebugPanel.Status.Error; }
                break;
        }
        string mode = vsComputer ? $"vs computer ({LevelName}) - you play {(humanSide > 0 ? "white" : "black")}" : "two players";
        status.text = $"<b>{text}</b>\n<size=32>{mode}  |  move {history.Count / 2 + 1}</size>";
        Status("chess: " + System.Text.RegularExpressions.Regex.Replace(text, "<.*?>", ""), ds);
    }

    IEnumerator Animate(Transform t, Vector3 target, float duration, float arc)
    {
        Vector3 start = t.localPosition;
        for (float e = 0; e < duration; e += Time.deltaTime)
        {
            if (t == null) yield break;
            float k = Mathf.SmoothStep(0, 1, e / duration);
            t.localPosition = Vector3.Lerp(start, target, k) + Vector3.up * arc * Mathf.Sin(k * Mathf.PI);
            yield return null;
        }
        if (t != null) t.localPosition = target;
    }

    // ---------------- components on squares / pieces ----------------

    public class SquareView : MonoBehaviour, IMixedRealityPointerHandler, IMixedRealityFocusHandler
    {
        ChessGame game; int sq; int focus;
        public ChessGame Game => game;
        public int Square => sq;
        public void Init(ChessGame g, int s) { game = g; sq = s; }
        public void OnFocusEnter(FocusEventData e) { focus++; game.SetPointerHover(this, true); }
        public void OnFocusExit(FocusEventData e) { focus = Mathf.Max(0, focus - 1); if (focus == 0) game.SetPointerHover(this, false); }
        public void OnPointerClicked(MixedRealityPointerEventData e) => game.OnSquareTapped(sq);
        public void OnPointerDown(MixedRealityPointerEventData e) { }
        public void OnPointerDragged(MixedRealityPointerEventData e) { }
        public void OnPointerUp(MixedRealityPointerEventData e) { }
    }

    public class PieceView : MonoBehaviour, IMixedRealityPointerHandler, IMixedRealityFocusHandler
    {
        public int code, square;
        ChessGame game;
        ObjectManipulator manip;
        Renderer rend;
        Color baseColor;
        int focus;
        public ChessGame Game => game;

        public void Init(ChessGame g, int c, int sq, ObjectManipulator m, Renderer r)
        {
            game = g; code = c; square = sq; manip = m; rend = r; baseColor = r.material.color;
            manip.OnManipulationStarted.AddListener(_ => game.OnPieceGrabbed(this));
            manip.OnManipulationEnded.AddListener(_ =>
            {
                transform.localRotation = Quaternion.Euler(0, code > 0 ? 0 : 180, 0);
                game.OnPieceDropped(this);
            });
        }

        public void SetLook(Color? glow, float scale)
        {
            rend.material.color = glow.HasValue ? Color.Lerp(baseColor, glow.Value, 0.45f) : baseColor;
            transform.localScale = Vector3.one * scale;
        }

        public void OnFocusEnter(FocusEventData e) { focus++; if (square >= 0) game.SetPointerHover(this, true); }
        public void OnFocusExit(FocusEventData e) { focus = Mathf.Max(0, focus - 1); if (focus == 0) game.SetPointerHover(this, false); }

        /// <summary>Only the pieces of the side to move can be grabbed; the others react to taps (captures).</summary>
        public void Interactive(bool grabbable) { if (manip != null) manip.enabled = grabbable; }

        public void SetType(int newCode)
        {
            code = newCode;
            GetComponent<MeshFilter>().sharedMesh = ChessPieceMesh.Get(Math.Abs(code));
            var col = GetComponent<CapsuleCollider>();
            float h = ChessPieceMesh.Height(Math.Abs(code));
            col.height = h; col.center = new Vector3(0, h / 2, 0);
        }

        // taps on a piece that cannot be grabbed (opponent's piece = capture target)
        public void OnPointerClicked(MixedRealityPointerEventData e) { if (square >= 0 && (manip == null || !manip.enabled)) game.OnSquareTapped(square); }
        public void OnPointerDown(MixedRealityPointerEventData e) { }
        public void OnPointerDragged(MixedRealityPointerEventData e) { }
        public void OnPointerUp(MixedRealityPointerEventData e) { }
    }
}
