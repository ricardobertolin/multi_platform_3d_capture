using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Staunton-like chess pieces made in code: a lathe (profile revolved around the vertical axis) for the body,
/// plus a few boxes for the knight's head and the king's cross. Sizes in millimeters (scaled by 0.001):
/// pawn 46 mm ... king 88 mm, for 50 mm squares. Origin at the center of the base, +Z = front (towards the opponent).
/// </summary>
public static class ChessPieceMesh
{
    static readonly Dictionary<int, Mesh> cache = new Dictionary<int, Mesh>();

    // (radius, height) in mm, bottom to top
    static readonly Vector2[] Pawn = V(0, 0, 16, 0, 16, 3, 13.5f, 5, 12, 8, 7, 12, 4.5f, 23, 8.5f, 25, 8.5f, 27, 5, 28.5f, 7.5f, 31, 9, 35, 8.5f, 39, 6.5f, 42.5f, 3.5f, 45, 0, 46);
    static readonly Vector2[] Rook = V(0, 0, 17, 0, 17, 3, 14.5f, 6, 12.5f, 9, 10.5f, 30, 13.5f, 33, 13.5f, 45, 10, 45, 10, 41, 0, 41);
    static readonly Vector2[] Bishop = V(0, 0, 17, 0, 17, 3, 14.5f, 6, 12, 9, 6.5f, 35, 10.5f, 37.5f, 10.5f, 39.5f, 6, 41, 8, 46, 9.5f, 52, 8.5f, 57, 5.5f, 61, 2.5f, 63, 3.8f, 65, 3.8f, 67, 0, 68.5f);
    static readonly Vector2[] Queen = V(0, 0, 18.5f, 0, 18.5f, 3, 16, 6, 13, 9, 7, 40, 12, 43, 12, 45, 7, 47, 8.5f, 56, 12.5f, 66, 11, 68, 8, 68.5f, 5.5f, 72, 3.5f, 74, 4.5f, 76, 3.5f, 78.5f, 0, 79.5f);
    static readonly Vector2[] King = V(0, 0, 19, 0, 19, 3, 16.5f, 6, 13.5f, 9, 7.5f, 42, 12.5f, 45, 12.5f, 47, 7.5f, 49, 9, 59, 12, 67, 10, 70, 6, 71, 0, 71);
    static readonly Vector2[] KnightBase = V(0, 0, 17, 0, 17, 3, 14.5f, 6, 12.5f, 9, 11, 14, 0, 14);

    static Vector2[] V(params float[] xy)
    {
        var v = new Vector2[xy.Length / 2];
        for (int i = 0; i < v.Length; i++) v[i] = new Vector2(xy[2 * i], xy[2 * i + 1]);
        return v;
    }

    /// <summary>Mesh for a piece type (ChessPosition.P..K), in meters.</summary>
    public static Mesh Get(int type)
    {
        if (cache.TryGetValue(type, out var m)) return m;
        var b = new Builder();
        switch (type)
        {
            case ChessPosition.P: b.Lathe(Pawn); break;
            case ChessPosition.R:
                b.Lathe(Rook);
                for (int i = 0; i < 6; i++) // battlements
                {
                    float a = i * 60f;
                    b.Box(Quaternion.Euler(0, a, 0) * new Vector3(0, 0, 11.7f) + new Vector3(0, 48, 0), new Vector3(5.5f, 6, 3.5f), Quaternion.Euler(0, a, 0));
                }
                break;
            case ChessPosition.B: b.Lathe(Bishop); break;
            case ChessPosition.Q:
                b.Lathe(Queen);
                for (int i = 0; i < 8; i++) // crown points
                {
                    float a = i * 45f;
                    b.Box(Quaternion.Euler(0, a, 0) * new Vector3(0, 0, 11f) + new Vector3(0, 68.5f, 0), new Vector3(3, 4, 3), Quaternion.Euler(0, a, 0));
                }
                break;
            case ChessPosition.K:
                b.Lathe(King);
                b.Box(new Vector3(0, 78, 0), new Vector3(4, 15, 4), Quaternion.identity); // cross
                b.Box(new Vector3(0, 80, 0), new Vector3(12, 4, 4), Quaternion.identity);
                break;
            case ChessPosition.N:
                b.Lathe(KnightBase);
                // neck and head (faces +Z), a slightly stylized horse
                b.Box(new Vector3(0, 27, -2), new Vector3(13, 28, 16), Quaternion.Euler(-12, 0, 0));      // neck
                b.Box(new Vector3(0, 44, 5), new Vector3(11, 12, 24), Quaternion.Euler(18, 0, 0));        // head + muzzle
                b.Box(new Vector3(0, 41, -9), new Vector3(4, 26, 6), Quaternion.Euler(-20, 0, 0));        // mane
                b.Box(new Vector3(-3, 53, -3), new Vector3(3, 7, 3), Quaternion.Euler(-10, 0, 0));        // ears
                b.Box(new Vector3(3, 53, -3), new Vector3(3, 7, 3), Quaternion.Euler(-10, 0, 0));
                break;
        }
        m = b.ToMesh("piece" + type);
        cache[type] = m;
        return m;
    }

    /// <summary>Height of a piece in meters (for colliders and lifting).</summary>
    public static float Height(int type)
    {
        switch (type)
        {
            case ChessPosition.P: return 0.046f;
            case ChessPosition.N: return 0.057f;
            case ChessPosition.B: return 0.068f;
            case ChessPosition.R: return 0.051f;
            case ChessPosition.Q: return 0.08f;
            default: return 0.088f;
        }
    }

    class Builder
    {
        readonly List<Vector3> v = new List<Vector3>();
        readonly List<Vector3> n = new List<Vector3>();
        readonly List<int> t = new List<int>();
        const int Segments = 28;
        const float S = 0.001f; // mm -> m

        /// <summary>Revolve a profile; each profile segment gets its own normals (sharp edges between segments).</summary>
        public void Lathe(Vector2[] profile)
        {
            for (int i = 0; i < profile.Length - 1; i++)
            {
                Vector2 a = profile[i], c = profile[i + 1];
                Vector2 d = c - a;
                if (d.sqrMagnitude < 1e-6f) continue;
                // outward normal in the (r, y) plane
                Vector2 nn = new Vector2(d.y, -d.x).normalized;
                int start = v.Count;
                for (int s = 0; s <= Segments; s++)
                {
                    float ang = s * Mathf.PI * 2f / Segments;
                    float cos = Mathf.Cos(ang), sin = Mathf.Sin(ang);
                    v.Add(new Vector3(a.x * cos, a.y, a.x * sin) * S);
                    v.Add(new Vector3(c.x * cos, c.y, c.x * sin) * S);
                    var normal = new Vector3(nn.x * cos, nn.y, nn.x * sin).normalized;
                    n.Add(normal); n.Add(normal);
                }
                for (int s = 0; s < Segments; s++)
                {
                    int i0 = start + s * 2, i1 = i0 + 1, i2 = i0 + 2, i3 = i0 + 3;
                    t.Add(i0); t.Add(i1); t.Add(i2);
                    t.Add(i2); t.Add(i1); t.Add(i3);
                }
            }
        }

        public void Box(Vector3 centerMm, Vector3 sizeMm, Quaternion rot)
        {
            Vector3 h = sizeMm * 0.5f;
            Vector3[] faceN = { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
            foreach (var fn in faceN)
            {
                Vector3 u = Mathf.Abs(fn.y) > 0.5f ? Vector3.right : Vector3.up;
                Vector3 w = Vector3.Cross(fn, u);
                int start = v.Count;
                Vector3 c = Vector3.Scale(fn, h);
                Vector3 du = Vector3.Scale(u, h), dw = Vector3.Scale(w, h);
                Vector3[] corners = { c - du - dw, c + du - dw, c + du + dw, c - du + dw };
                foreach (var p in corners) { v.Add((centerMm + rot * p) * S); n.Add(rot * fn); }
                t.Add(start); t.Add(start + 1); t.Add(start + 2);
                t.Add(start); t.Add(start + 2); t.Add(start + 3);
            }
        }

        public Mesh ToMesh(string name)
        {
            var m = new Mesh { name = name };
            m.SetVertices(v);
            m.SetNormals(n);
            m.SetTriangles(t, 0);
            m.RecalculateBounds();
            return m;
        }
    }
}
