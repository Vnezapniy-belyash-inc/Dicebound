using System.Collections.Generic;
using UnityEngine;

// Keep the original hull for collisions and scoring. Trim each rendered face,
// join the matching edges, then cap the small openings around the vertices.
internal static class DiceFinish
{
    internal static void Release(GameObject die)
    {
        // Generated hull and private face materials belong to this die, unlike the cached bevel.
        if (Application.isPlaying && die.TryGetComponent<MeshCollider>(out var collider) && collider.sharedMesh)
            Object.Destroy(collider.sharedMesh);
        if (!Application.isPlaying) return;
        foreach (var renderer in die.GetComponentsInChildren<MeshRenderer>(true))
            if ((renderer.transform == die.transform || renderer.name.StartsWith("FaceLabel")) && renderer.sharedMaterial)
                Object.Destroy(renderer.sharedMaterial);
    }

    private static readonly Dictionary<DieType, Mesh> Cache = new();

    private static readonly Dictionary<Mesh, Mesh> Rims = new();

    internal static Mesh Rim(Mesh visual) => Rims.TryGetValue(visual, out var rim) ? rim : null;

    internal static Mesh Visual(DieType type, Mesh hull, DieFaceData[] faces)
    {
        if (Cache.TryGetValue(type, out var cached) && cached) return cached;
        var vertices = hull.vertices;
        var triangles = hull.triangles;
        var output = new List<Vector3>();
        var indices = new List<int>();
        var rimIndices = new List<int>();
        var edges = new Dictionary<(int, int), (Vector3 a, Vector3 b)>();
        var corners = new Dictionary<int, List<Vector3>>();

        void Triangle(Vector3 a, Vector3 b, Vector3 c, bool rim = true)
        {
            if (Vector3.Dot(Vector3.Cross(b - a, c - a), a) < 0) (b, c) = (c, b);
            if (rim)
                for (int k = 0; k < 3; k++) rimIndices.Add(output.Count + k);
            indices.Add(output.Count);
            output.Add(a);
            indices.Add(output.Count);
            output.Add(b);
            indices.Add(output.Count);
            output.Add(c);
        }

        void Edge(int i, int j, Vector3 a, Vector3 b)
        {
            if (i > j) { (i, j) = (j, i); (a, b) = (b, a); }
            if (!edges.TryGetValue((i, j), out var old)) { edges[(i, j)] = (a, b); return; }
            edges.Remove((i, j));
            if (old.a == a && old.b == b) return;
            Triangle(old.a, old.b, b);
            Triangle(old.a, b, a);
        }

        int stride = triangles.Length / faces.Length;
        for (int t = 0; t < triangles.Length; t += 3)
        {
            int face = t / stride;
            if (type is DieType.d10 or DieType.d100)
                face = face / 2 + (face % 2) * 5;
            Vector3 Trim(int index)
            {
                var point = Vector3.Lerp(vertices[index], faces[face].center, .068f);
                if (!corners.TryGetValue(index, out var ring)) corners[index] = ring = new();
                if (!ring.Contains(point)) ring.Add(point);
                return point;
            }
            int i = triangles[t], j = triangles[t+1], k = triangles[t+2];
            Vector3 a = Trim(i), b = Trim(j), c = Trim(k);
            Triangle(a, b, c, rim: false);
            Edge(i, j, a, b);
            Edge(j, k, b, c);
            Edge(k, i, c, a);
        }
        foreach (var pair in corners)
        {
            var ring = pair.Value;
            var center = Vector3.zero;
            foreach (var p in ring) center += p;
            center /= ring.Count;
            var axis = vertices[pair.Key].normalized;
            var x = (ring[0] - center).normalized;
            var y = Vector3.Cross(axis, x);
            float Angle(Vector3 p) => Mathf.Atan2(Vector3.Dot(p-center, y), Vector3.Dot(p-center, x));
            ring.Sort((a,b) => Angle(a).CompareTo(Angle(b)));
            for (int j = 0; j < ring.Count; j++)
                Triangle(center, ring[j], ring[(j+1) % ring.Count]);
        }
        var mesh = new Mesh { name = type + " polished" };
        mesh.SetVertices(output);
        mesh.SetTriangles(indices, 0);
        mesh.RecalculateNormals();
        var selection = new Mesh { name = type + " selection edges" };
        selection.SetVertices(output);
        selection.SetTriangles(rimIndices, 0);
        Rims[mesh] = selection;
        return Cache[type] = mesh;
    }
}
