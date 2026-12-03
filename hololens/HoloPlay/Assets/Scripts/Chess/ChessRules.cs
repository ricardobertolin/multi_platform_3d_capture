using System;
using System.Collections.Generic;

/// <summary>
/// Chess position: 64 squares, index = rank * 8 + file (rank 0 = white's first rank, file 0 = a).
/// Piece codes: 0 empty, +white / -black, 1 pawn, 2 knight, 3 bishop, 4 rook, 5 queen, 6 king.
/// </summary>
public sealed class ChessPosition
{
    public int[] b = new int[64];
    public int side = 1;        // +1 white to move, -1 black
    public int castle = 15;     // 1 white O-O, 2 white O-O-O, 4 black O-O, 8 black O-O-O
    public int ep = -1;         // en passant target square
    public int halfmove;        // for the 50-move rule

    public const int P = 1, N = 2, B = 3, R = 4, Q = 5, K = 6;

    public static ChessPosition Start()
    {
        var p = new ChessPosition();
        int[] back = { R, N, B, Q, K, B, N, R };
        for (int f = 0; f < 8; f++)
        {
            p.b[f] = back[f];
            p.b[8 + f] = P;
            p.b[48 + f] = -P;
            p.b[56 + f] = -back[f];
        }
        return p;
    }

    public ChessPosition Clone()
    {
        var c = new ChessPosition { side = side, castle = castle, ep = ep, halfmove = halfmove };
        Array.Copy(b, c.b, 64);
        return c;
    }
}

public struct ChessMove
{
    public int from, to, promo;    // promo = piece type (2..5) or 0
    public bool capture, enPassant, castling;

    public override string ToString() => ChessRules.SquareName(from) + ChessRules.SquareName(to) + (promo != 0 ? "qrbn"[5 - promo].ToString() : "");
}

public enum ChessStatus { Playing, Check, Checkmate, Stalemate, Draw }

public static class ChessRules
{
    static readonly int[,] KnightD = { { 1, 2 }, { 2, 1 }, { 2, -1 }, { 1, -2 }, { -1, -2 }, { -2, -1 }, { -2, 1 }, { -1, 2 } };
    static readonly int[,] KingD = { { 1, 0 }, { 1, 1 }, { 0, 1 }, { -1, 1 }, { -1, 0 }, { -1, -1 }, { 0, -1 }, { 1, -1 } };
    static readonly int[,] BishopD = { { 1, 1 }, { -1, 1 }, { -1, -1 }, { 1, -1 } };
    static readonly int[,] RookD = { { 1, 0 }, { 0, 1 }, { -1, 0 }, { 0, -1 } };

    public static string SquareName(int sq) => "" + (char)('a' + sq % 8) + (char)('1' + sq / 8);
    static bool On(int f, int r) => f >= 0 && f < 8 && r >= 0 && r < 8;
    static int Sign(int v) => v > 0 ? 1 : v < 0 ? -1 : 0;

    // ---------------- move generation ----------------

    public static List<ChessMove> Legal(ChessPosition p)
    {
        var pseudo = new List<ChessMove>(48);
        Pseudo(p, pseudo);
        var legal = new List<ChessMove>(pseudo.Count);
        foreach (var m in pseudo)
        {
            var n = Make(p, m);
            if (!InCheck(n, p.side)) legal.Add(m);
        }
        return legal;
    }

    static void Add(List<ChessMove> list, ChessPosition p, int from, int to, bool promoRank)
    {
        bool cap = p.b[to] != 0;
        if (promoRank)
        {
            for (int pr = ChessPosition.Q; pr >= ChessPosition.N; pr--)
                list.Add(new ChessMove { from = from, to = to, promo = pr, capture = cap });
        }
        else list.Add(new ChessMove { from = from, to = to, capture = cap });
    }

    static void Pseudo(ChessPosition p, List<ChessMove> list)
    {
        int s = p.side;
        for (int sq = 0; sq < 64; sq++)
        {
            int pc = p.b[sq];
            if (pc == 0 || Sign(pc) != s) continue;
            int type = Math.Abs(pc), f = sq % 8, r = sq / 8;
            switch (type)
            {
                case ChessPosition.P:
                {
                    int dir = s, start = s == 1 ? 1 : 6, last = s == 1 ? 7 : 0;
                    int r1 = r + dir;
                    if (On(f, r1) && p.b[r1 * 8 + f] == 0)
                    {
                        Add(list, p, sq, r1 * 8 + f, r1 == last);
                        int r2 = r + 2 * dir;
                        if (r == start && p.b[r2 * 8 + f] == 0) list.Add(new ChessMove { from = sq, to = r2 * 8 + f });
                    }
                    for (int df = -1; df <= 1; df += 2)
                    {
                        int tf = f + df;
                        if (!On(tf, r1)) continue;
                        int to = r1 * 8 + tf;
                        if (p.b[to] != 0 && Sign(p.b[to]) == -s) Add(list, p, sq, to, r1 == last);
                        else if (to == p.ep) list.Add(new ChessMove { from = sq, to = to, capture = true, enPassant = true });
                    }
                    break;
                }
                case ChessPosition.N: Steps(p, list, sq, f, r, KnightD); break;
                case ChessPosition.B: Slides(p, list, sq, f, r, BishopD); break;
                case ChessPosition.R: Slides(p, list, sq, f, r, RookD); break;
                case ChessPosition.Q: Slides(p, list, sq, f, r, BishopD); Slides(p, list, sq, f, r, RookD); break;
                case ChessPosition.K:
                    Steps(p, list, sq, f, r, KingD);
                    Castling(p, list, sq);
                    break;
            }
        }
    }

    static void Steps(ChessPosition p, List<ChessMove> list, int sq, int f, int r, int[,] d)
    {
        for (int i = 0; i < d.GetLength(0); i++)
        {
            int tf = f + d[i, 0], tr = r + d[i, 1];
            if (!On(tf, tr)) continue;
            int to = tr * 8 + tf;
            if (p.b[to] == 0 || Sign(p.b[to]) == -p.side) list.Add(new ChessMove { from = sq, to = to, capture = p.b[to] != 0 });
        }
    }

    static void Slides(ChessPosition p, List<ChessMove> list, int sq, int f, int r, int[,] d)
    {
        for (int i = 0; i < d.GetLength(0); i++)
        {
            int tf = f + d[i, 0], tr = r + d[i, 1];
            while (On(tf, tr))
            {
                int to = tr * 8 + tf;
                if (p.b[to] == 0) list.Add(new ChessMove { from = sq, to = to });
                else
                {
                    if (Sign(p.b[to]) == -p.side) list.Add(new ChessMove { from = sq, to = to, capture = true });
                    break;
                }
                tf += d[i, 0]; tr += d[i, 1];
            }
        }
    }

    static void Castling(ChessPosition p, List<ChessMove> list, int sq)
    {
        int s = p.side, home = s == 1 ? 4 : 60;
        if (sq != home || Attacked(p, home, -s)) return;
        int kBit = s == 1 ? 1 : 4, qBit = s == 1 ? 2 : 8;
        if ((p.castle & kBit) != 0 && p.b[home + 1] == 0 && p.b[home + 2] == 0 && p.b[home + 3] == ChessPosition.R * s
            && !Attacked(p, home + 1, -s) && !Attacked(p, home + 2, -s))
            list.Add(new ChessMove { from = home, to = home + 2, castling = true });
        if ((p.castle & qBit) != 0 && p.b[home - 1] == 0 && p.b[home - 2] == 0 && p.b[home - 3] == 0 && p.b[home - 4] == ChessPosition.R * s
            && !Attacked(p, home - 1, -s) && !Attacked(p, home - 2, -s))
            list.Add(new ChessMove { from = home, to = home - 2, castling = true });
    }

    // ---------------- making moves ----------------

    public static ChessPosition Make(ChessPosition p, ChessMove m)
    {
        var n = p.Clone();
        int pc = n.b[m.from], s = Sign(pc), type = Math.Abs(pc);
        n.b[m.to] = m.promo != 0 ? m.promo * s : pc;
        n.b[m.from] = 0;
        if (m.enPassant) n.b[m.to - 8 * s] = 0;
        if (m.castling)
        {
            if (m.to > m.from) { n.b[m.from + 1] = n.b[m.from + 3]; n.b[m.from + 3] = 0; }
            else { n.b[m.from - 1] = n.b[m.from - 4]; n.b[m.from - 4] = 0; }
        }
        if (type == ChessPosition.K) n.castle &= s == 1 ? ~3 : ~12;
        foreach (int sq in new[] { m.from, m.to })
        {
            if (sq == 0) n.castle &= ~2;
            if (sq == 7) n.castle &= ~1;
            if (sq == 56) n.castle &= ~8;
            if (sq == 63) n.castle &= ~4;
        }
        n.ep = type == ChessPosition.P && Math.Abs(m.to - m.from) == 16 ? (m.from + m.to) / 2 : -1;
        n.halfmove = type == ChessPosition.P || p.b[m.to] != 0 || m.enPassant ? 0 : p.halfmove + 1;
        n.side = -p.side;
        return n;
    }

    // ---------------- attacks / status ----------------

    public static int FindKing(ChessPosition p, int side)
    {
        for (int i = 0; i < 64; i++) if (p.b[i] == ChessPosition.K * side) return i;
        return -1;
    }

    public static bool InCheck(ChessPosition p, int side)
    {
        int k = FindKing(p, side);
        return k >= 0 && Attacked(p, k, -side);
    }

    /// <summary>Is square sq attacked by side "by"?</summary>
    public static bool Attacked(ChessPosition p, int sq, int by)
    {
        int f = sq % 8, r = sq / 8;
        // pawns: a pawn of "by" attacks diagonally forward
        int pr = r - by;
        for (int df = -1; df <= 1; df += 2)
            if (On(f + df, pr) && p.b[pr * 8 + f + df] == ChessPosition.P * by) return true;
        for (int i = 0; i < 8; i++)
        {
            int tf = f + KnightD[i, 0], tr = r + KnightD[i, 1];
            if (On(tf, tr) && p.b[tr * 8 + tf] == ChessPosition.N * by) return true;
            tf = f + KingD[i, 0]; tr = r + KingD[i, 1];
            if (On(tf, tr) && p.b[tr * 8 + tf] == ChessPosition.K * by) return true;
        }
        if (Ray(p, f, r, BishopD, by, ChessPosition.B)) return true;
        if (Ray(p, f, r, RookD, by, ChessPosition.R)) return true;
        return false;
    }

    static bool Ray(ChessPosition p, int f, int r, int[,] d, int by, int slider)
    {
        for (int i = 0; i < 4; i++)
        {
            int tf = f + d[i, 0], tr = r + d[i, 1];
            while (On(tf, tr))
            {
                int pc = p.b[tr * 8 + tf];
                if (pc != 0)
                {
                    if (pc == slider * by || pc == ChessPosition.Q * by) return true;
                    break;
                }
                tf += d[i, 0]; tr += d[i, 1];
            }
        }
        return false;
    }

    public static ChessStatus Status(ChessPosition p)
    {
        bool check = InCheck(p, p.side);
        if (Legal(p).Count == 0) return check ? ChessStatus.Checkmate : ChessStatus.Stalemate;
        if (p.halfmove >= 100 || InsufficientMaterial(p)) return ChessStatus.Draw;
        return check ? ChessStatus.Check : ChessStatus.Playing;
    }

    static bool InsufficientMaterial(ChessPosition p)
    {
        int minors = 0;
        foreach (int pc in p.b)
        {
            int t = Math.Abs(pc);
            if (t == ChessPosition.P || t == ChessPosition.R || t == ChessPosition.Q) return false;
            if (t == ChessPosition.N || t == ChessPosition.B) minors++;
        }
        return minors <= 1;
    }
}

/// <summary>
/// Simple chess engine: negamax + alpha-beta, captures first, quiescence search on captures,
/// material + piece-square tables. Level 1 (easy) = 1 ply with some randomness, 2 = 2 ply, 3 = 4 ply.
/// Runs on a background thread (ChessGame).
/// </summary>
public static class ChessAI
{
    const int Mate = 100000;
    static readonly int[] Value = { 0, 100, 320, 330, 500, 900, 0 };

    // Piece-square tables from white's point of view, rank 8 first (Michniewski's simplified evaluation).
    static readonly int[][] Pst =
    {
        null,
        new[] { 0,0,0,0,0,0,0,0, 50,50,50,50,50,50,50,50, 10,10,20,30,30,20,10,10, 5,5,10,25,25,10,5,5, 0,0,0,20,20,0,0,0, 5,-5,-10,0,0,-10,-5,5, 5,10,10,-20,-20,10,10,5, 0,0,0,0,0,0,0,0 },
        new[] { -50,-40,-30,-30,-30,-30,-40,-50, -40,-20,0,0,0,0,-20,-40, -30,0,10,15,15,10,0,-30, -30,5,15,20,20,15,5,-30, -30,0,15,20,20,15,0,-30, -30,5,10,15,15,10,5,-30, -40,-20,0,5,5,0,-20,-40, -50,-40,-30,-30,-30,-30,-40,-50 },
        new[] { -20,-10,-10,-10,-10,-10,-10,-20, -10,0,0,0,0,0,0,-10, -10,0,5,10,10,5,0,-10, -10,5,5,10,10,5,5,-10, -10,0,10,10,10,10,0,-10, -10,10,10,10,10,10,10,-10, -10,5,0,0,0,0,5,-10, -20,-10,-10,-10,-10,-10,-10,-20 },
        new[] { 0,0,0,0,0,0,0,0, 5,10,10,10,10,10,10,5, -5,0,0,0,0,0,0,-5, -5,0,0,0,0,0,0,-5, -5,0,0,0,0,0,0,-5, -5,0,0,0,0,0,0,-5, -5,0,0,0,0,0,0,-5, 0,0,0,5,5,0,0,0 },
        new[] { -20,-10,-10,-5,-5,-10,-10,-20, -10,0,0,0,0,0,0,-10, -10,0,5,5,5,5,0,-10, -5,0,5,5,5,5,0,-5, 0,0,5,5,5,5,0,-5, -10,5,5,5,5,5,0,-10, -10,0,5,0,0,0,0,-10, -20,-10,-10,-5,-5,-10,-10,-20 },
        new[] { -30,-40,-40,-50,-50,-40,-40,-30, -30,-40,-40,-50,-50,-40,-40,-30, -30,-40,-40,-50,-50,-40,-40,-30, -30,-40,-40,-50,-50,-40,-40,-30, -20,-30,-30,-40,-40,-30,-30,-20, -10,-20,-20,-20,-20,-20,-20,-10, 20,20,0,0,0,0,20,20, 20,30,10,0,0,10,30,20 },
    };

    static int nodes, nodeLimit;
    [ThreadStatic] static Random rng;

    /// <summary>Evaluation from the point of view of the side to move.</summary>
    static int Evaluate(ChessPosition p)
    {
        int score = 0;
        for (int sq = 0; sq < 64; sq++)
        {
            int pc = p.b[sq];
            if (pc == 0) continue;
            int t = Math.Abs(pc), f = sq % 8, r = sq / 8;
            int idx = pc > 0 ? (7 - r) * 8 + f : r * 8 + f;
            int v = Value[t] + Pst[t][idx];
            score += pc > 0 ? v : -v;
        }
        return score * p.side;
    }

    static int OrderKey(ChessPosition p, ChessMove m)
    {
        int k = 0;
        if (m.capture) k += 10 * Value[Math.Abs(p.b[m.to]) == 0 ? 1 : Math.Abs(p.b[m.to])] - Value[Math.Abs(p.b[m.from])] + 10000;
        if (m.promo != 0) k += Value[m.promo] + 5000;
        return k;
    }

    static List<ChessMove> Ordered(ChessPosition p, List<ChessMove> moves)
    {
        moves.Sort((a, b) => OrderKey(p, b).CompareTo(OrderKey(p, a)));
        return moves;
    }

    public static ChessMove? BestMove(ChessPosition root, int level)
    {
        rng = rng ?? new Random();
        int depth = level <= 1 ? 1 : level == 2 ? 2 : 4;
        nodes = 0;
        nodeLimit = level >= 3 ? 400000 : 150000;
        var moves = Ordered(root, ChessRules.Legal(root));
        if (moves.Count == 0) return null;

        var scored = new List<(ChessMove m, int s)>();
        int alpha = -Mate - 1;
        foreach (var m in moves)
        {
            var n = ChessRules.Make(root, m);
            // easy: full window so the random choice among good moves is fair
            int s = level <= 1 ? -Search(n, depth - 1, -Mate - 1, Mate + 1, 1)
                               : -Search(n, depth - 1, -Mate - 1, -alpha, 1);
            scored.Add((m, s));
            if (s > alpha) alpha = s;
        }
        scored.Sort((a, b) => b.s.CompareTo(a.s));
        if (level <= 1)
        {
            // easy: any move within 80 centipawns of the best (but never miss a mate in one)
            int best = scored[0].s;
            if (best > Mate / 2) return scored[0].m;
            var ok = scored.FindAll(x => x.s >= best - 80);
            return ok[rng.Next(ok.Count)].m;
        }
        // small variety between equal moves
        var top = scored.FindAll(x => x.s >= scored[0].s - 5);
        return top[rng.Next(top.Count)].m;
    }

    static int Search(ChessPosition p, int depth, int alpha, int beta, int ply)
    {
        nodes++;
        if (depth <= 0 || nodes > nodeLimit) return Quiesce(p, alpha, beta, 4);
        var moves = ChessRules.Legal(p);
        if (moves.Count == 0) return ChessRules.InCheck(p, p.side) ? -Mate + ply : 0;
        if (p.halfmove >= 100) return 0;
        foreach (var m in Ordered(p, moves))
        {
            int s = -Search(ChessRules.Make(p, m), depth - 1, -beta, -alpha, ply + 1);
            if (s >= beta) return beta;
            if (s > alpha) alpha = s;
        }
        return alpha;
    }

    static int Quiesce(ChessPosition p, int alpha, int beta, int qdepth)
    {
        nodes++;
        int stand = Evaluate(p);
        if (qdepth == 0 || stand >= beta) return stand >= beta ? beta : stand;
        if (stand > alpha) alpha = stand;
        var moves = ChessRules.Legal(p);
        if (moves.Count == 0) return ChessRules.InCheck(p, p.side) ? -Mate : 0;
        foreach (var m in Ordered(p, moves))
        {
            if (!m.capture && m.promo == 0) continue;
            int s = -Quiesce(ChessRules.Make(p, m), -beta, -alpha, qdepth - 1);
            if (s >= beta) return beta;
            if (s > alpha) alpha = s;
        }
        return alpha;
    }
}
