using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Procedural meshes for shapes Unity has no primitive for (pyramid, cone).
/// Both fit a 1 x 1 x 1 box centered on the origin, like Unity's cube, so scaling and
/// outlines behave the same way for every shape.
/// </summary>
public static class ShapeMeshes
{
    static Mesh pyramid, cone;

    /// <summary>Square-based pyramid, apex up.</summary>
    public static Mesh Pyramid
    {
        get
        {
            if (pyramid != null) return pyramid;
            Vector3 a = new Vector3(-0.5f, -0.5f, -0.5f), b = new Vector3(0.5f, -0.5f, -0.5f),
                    c = new Vector3(0.5f, -0.5f, 0.5f), d = new Vector3(-0.5f, -0.5f, 0.5f),
                    top = new Vector3(0f, 0.5f, 0f);
            var verts = new List<Vector3>();
            var tris = new List<int>();
            void Tri(Vector3 p0, Vector3 p1, Vector3 p2)
            {
                int i = verts.Count;
                verts.Add(p0); verts.Add(p1); verts.Add(p2);
                tris.Add(i); tris.Add(i + 1); tris.Add(i + 2);
            }
            // sides (clockwise seen from outside = Unity front faces)
            Tri(a, top, b); Tri(b, top, c); Tri(c, top, d); Tri(d, top, a);
            // base (seen from below)
            Tri(a, b, c); Tri(a, c, d);
            pyramid = Build("Pyramid", verts, tris);
            return pyramid;
        }
    }

    /// <summary>Cone, apex up, 24 segments.</summary>
    public static Mesh Cone
    {
        get
        {
            if (cone != null) return cone;
            const int seg = 24;
            var verts = new List<Vector3>();
            var tris = new List<int>();
            var top = new Vector3(0f, 0.5f, 0f);
            var bottomCenter = new Vector3(0f, -0.5f, 0f);
            for (int i = 0; i < seg; i++)
            {
                float a0 = i * Mathf.PI * 2f / seg, a1 = (i + 1) * Mathf.PI * 2f / seg;
                var p0 = new Vector3(Mathf.Cos(a0) * 0.5f, -0.5f, Mathf.Sin(a0) * 0.5f);
                var p1 = new Vector3(Mathf.Cos(a1) * 0.5f, -0.5f, Mathf.Sin(a1) * 0.5f);
                int k = verts.Count;
                // side
                verts.Add(p0); verts.Add(top); verts.Add(p1);
                tris.Add(k); tris.Add(k + 1); tris.Add(k + 2);
                // base
                k = verts.Count;
                verts.Add(p1); verts.Add(bottomCenter); verts.Add(p0);
                tris.Add(k); tris.Add(k + 1); tris.Add(k + 2);
            }
            cone = Build("Cone", verts, tris);
            return cone;
        }
    }

    static Mesh Build(string name, List<Vector3> verts, List<int> tris)
    {
        var m = new Mesh { name = name };
        m.SetVertices(verts);
        m.SetTriangles(tris, 0);
        m.RecalculateNormals();
        m.RecalculateBounds();
        return m;
    }
}
