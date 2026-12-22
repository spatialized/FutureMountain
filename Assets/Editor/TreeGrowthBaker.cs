using UnityEngine;
using UnityEditor;
using System.Text;
using System.Collections.Generic;
using System.IO;
using Unity.VisualScripting;

// Bakes a per-vertex "growth order" into tree meshes so a shader can grow branches and leaves together.
public static class TreeGrowthBaker
{
    // 3 tunables
    private const float WeldPrecision = 0.001f; // 1mm vertices closer than this are the same point
    private const float JumpRadius = 0.35f; // max gap (m) we may jump between disconnected bark pieces
    private const float JumpPenalty = 3f; // a jump coast this many times its length so paths prefer real mesh edges

    // 1 print what the baker sees in the selected tree prefab(read-only)
    [MenuItem("Tools/CC/Tree Growth Baker/Inspect Selected Tree Prefab")]
    public static void InspectSelectedTreePrefab()
    {
        GameObject selectedObject = Selection.activeGameObject;
        if (selectedObject == null)
        {
            Debug.LogError("No GameObject selected.");
            return;
        }

        LODGroup lodGroup = selectedObject.GetComponentInChildren<LODGroup>(true);

        if (lodGroup == null)
        {
            Debug.Log("No LoD Group found.");
            return;
        }

        StringBuilder sb = new StringBuilder();
        sb.AppendLine($"[BAKER]Inspecting Tree Prefab: {selectedObject.name}");

        LOD[] lods = lodGroup.GetLODs();
        for (int i = 0; i < lods.Length; i++)
        {
            sb.AppendLine($"LOD {i}: {lods[i].renderers.Length} renderers");
            foreach (Renderer renderer in lods[i].renderers)
            {
                if (renderer == null) continue;
                MeshFilter meshFilter = renderer.GetComponent<MeshFilter>();
                Mesh mesh = meshFilter != null ? meshFilter.sharedMesh : null;
                if (mesh == null) {sb.AppendLine(" " + renderer.name + " has no mesh."); continue;}

                sb.AppendLine(" " + renderer.name + " has mesh: " + mesh.name + " verts: " + mesh.vertexCount + " submeshes: " + mesh.subMeshCount
                 + " readable: " + mesh.isReadable + " path: " + AssetDatabase.GetAssetPath(mesh));

                Material[] materials = renderer.sharedMaterials;
                for (int s =0; s < mesh.subMeshCount; s++)
                {
                    // Count the vertices this submesh uses, from its triangles
                    int[] triangles = mesh.GetTriangles(s);
                    bool[] vertexUsed = new bool[mesh.vertexCount];
                    int usedVertices = 0;
                    foreach (int index in triangles)
                    {
                        if (!vertexUsed[index])
                        {
                            vertexUsed[index] = true;
                            usedVertices++;
                        }
                    }

                    Material material = s < materials.Length ? materials[s] : null;
                    sb.AppendLine("    sub" + s + "  tris: " + triangles.Length / 3 + "  usedVerts: " + usedVertices +
                                "  material: " + (material != null ? material.name : "none") +
                                "  shader: " + (material != null && material.shader != null ? material.shader.name : "none"));
                }
            }
        }

        Debug.Log(sb.ToString());
    }

    // 2 weld the LOD0 bark by position and count its disconnected pieces (read-only)
    [MenuItem("Tools/CC/Tree Growth Baker/Analyze Bark Connectivity")]
    public static void AnalyzeBarkConnectivity()
    {
        GameObject selectedObject = Selection.activeGameObject;
        if (selectedObject == null)
        {
            Debug.LogError("No GameObject selected.");
            return;
        }

        LODGroup lodGroup = selectedObject.GetComponentInChildren<LODGroup>(true);

        if (lodGroup == null)
        {
            Debug.Log("No LoD Group found.");
            return;
        }

        // Find the bark mesh in LOD0: the submesh whose material is not a leaf shader
        Mesh barkMesh = null;
        int barkSub = -1;
        foreach (Renderer renderer in lodGroup.GetLODs()[0].renderers)
        {
            if (renderer == null) continue;
            MeshFilter meshFilter = renderer.GetComponent<MeshFilter>();
            if (meshFilter == null || meshFilter.sharedMesh == null) continue;

            Material[] materials = renderer.sharedMaterials;
            for (int s = 0; s < meshFilter.sharedMesh.subMeshCount; s++)
            {
                if (s < materials.Length && !IsLeafMaterial(materials[s]))
                {
                    barkMesh = meshFilter.sharedMesh;
                    barkSub = s;
                }
            }
        }
        if (barkMesh == null) { Debug.LogError("No bark mesh found in LOD0."); return; }

        Vector3[] vertices = barkMesh.vertices;
        int[] triangles = barkMesh.GetTriangles(barkSub);

        StringBuilder sb = new StringBuilder();
        sb.AppendLine("[BAKER] Bark connectivity: " + selectedObject.name + "  mesh: " + barkMesh.name + "  raw verts: " + vertices.Length);

        // Edge length statistics: helps pick a "close enough to connect" radius later
        float edgeSum = 0f, edgeMax = 0f;
        for (int t = 0; t < triangles.Length; t += 3)
        {
            for (int k = 0; k < 3; k++)
            {
                float len = Vector3.Distance(vertices[triangles[t + k]], vertices[triangles[t + (k + 1) % 3]]);
                edgeSum += len;
                if (len > edgeMax) edgeMax = len;
            }
        }
        sb.AppendLine("  edge length  avg: " + (edgeSum / triangles.Length).ToString("F4") + "  max: " + edgeMax.ToString("F4"));

        // Try several weld precisions and see how many pieces remain
        float[] precisions = { 0.0001f, 0.001f, 0.005f, 0.01f, 0.02f, 0.05f };
        foreach (float precision in precisions)
        {
            int weldedCount;
            int[] weldID = WeldByPosition(vertices, precision, out weldedCount);

            // Union-find over triangle edges: welded vertices that share a triangle join the same piece
            int[] parent = new int[weldedCount];
            for (int i = 0; i < weldedCount; i++) parent[i] = i;
            for (int t = 0; t < triangles.Length; t += 3)
            {
                Union(parent, weldID[triangles[t]], weldID[triangles[t + 1]]);
                Union(parent, weldID[triangles[t + 1]], weldID[triangles[t + 2]]);
            }

            // Size of each piece in welded vertices
            Dictionary<int, int> pieceSizes = new Dictionary<int, int>();
            for (int i = 0; i < weldedCount; i++)
            {
                int root = Find(parent, i);
                pieceSizes.TryGetValue(root, out int size);
                pieceSizes[root] = size + 1;
            }
            List<int> sizes = new List<int>(pieceSizes.Values);
            sizes.Sort((x, y) => y.CompareTo(x)); // descending

            sb.AppendLine("  weld " + (precision * 1000f) + " mm  ->  welded verts: " + weldedCount + "  pieces: " + sizes.Count +
                          "  biggest: " + string.Join(", ", sizes.GetRange(0, Mathf.Min(5, sizes.Count))));
        }

        // Gap analysis at 1 mm weld: for each piece, how far is the nearest vertex of a DIFFERENT piece?
        {
            int weldedCount;
            int[] weldID = WeldByPosition(vertices, 0.001f, out weldedCount);
            int[] parent = new int[weldedCount];
            for (int i = 0; i < weldedCount; i++) parent[i] = i;
            for (int t = 0; t < triangles.Length; t += 3)
            {
                Union(parent, weldID[triangles[t]], weldID[triangles[t + 1]]);
                Union(parent, weldID[triangles[t + 1]], weldID[triangles[t + 2]]);
            }

            // One position and one piece id per welded vertex
            Vector3[] weldedPos = new Vector3[weldedCount];
            for (int i = 0; i < vertices.Length; i++) weldedPos[weldID[i]] = vertices[i];
            int[] pieceOf = new int[weldedCount];
            for (int i = 0; i < weldedCount; i++) pieceOf[i] = Find(parent, i);

            // Brute force (about 150M distance checks, a second or two in the Editor)
            Dictionary<int, float> pieceGap = new Dictionary<int, float>();
            for (int i = 0; i < weldedCount; i++)
            {
                float best = float.MaxValue;
                for (int j = 0; j < weldedCount; j++)
                {
                    if (pieceOf[j] == pieceOf[i]) continue;
                    float d = (weldedPos[i] - weldedPos[j]).sqrMagnitude;
                    if (d < best) best = d;
                }
                best = Mathf.Sqrt(best);
                if (!pieceGap.TryGetValue(pieceOf[i], out float old) || best < old) pieceGap[pieceOf[i]] = best;
            }

            List<float> gaps = new List<float>(pieceGap.Values);
            gaps.Sort();
            sb.AppendLine("  gap to nearest other piece (m)  50%: " + gaps[gaps.Count / 2].ToString("F3") +
                          "  90%: " + gaps[gaps.Count * 9 / 10].ToString("F3") +
                          "  99%: " + gaps[gaps.Count * 99 / 100].ToString("F3") +
                          "  max: " + gaps[gaps.Count - 1].ToString("F3"));
            int[] thresholds = { 5, 10, 20, 30, 50 };
            foreach (int cm in thresholds)
            {
                int over = 0;
                foreach (float g in gaps) if (g > cm / 100f) over++;
                sb.AppendLine("    pieces with gap > " + cm + " cm: " + over);
            }
        }
        Debug.Log(sb.ToString());
    }

    [MenuItem("Tools/CC/Tree Growth Baker/Bake Bark Growth (LOD0)")]
    public static void BakeBarkGrowth()
    {
        GameObject selectedObject = Selection.activeGameObject;
        if (selectedObject == null) { Debug.LogError("No GameObject selected."); return; }
        LODGroup lodGroup = selectedObject.GetComponentInChildren<LODGroup>(true);
        if (lodGroup == null) { Debug.Log("No LoD Group found."); return; }
        
        int barkSub;
        Mesh barkMesh = FindLod0Bark(lodGroup, out barkSub);
        if (barkMesh == null) { Debug.LogError("No bark mesh found in LOD0."); return; }

        Vector3[] vertices = barkMesh.vertices;
        int[] triangles = barkMesh.GetTriangles(barkSub);

        //Weld seams, then work on the welded points only
        int weldedCount;
        int[] weldID = WeldByPosition(vertices, WeldPrecision, out weldedCount);
        Vector3[] weldedPos = new Vector3[weldedCount];
        for (int i = 0; i < vertices.Length; i++) weldedPos[weldID[i]] = vertices[i];

        // Which piece each welded vertex belongs to, and the size of each piece
        int[] parent = new int[weldedCount];
        for (int i = 0; i < weldedCount; i++) parent[i] = i;
        for (int t = 0; t < triangles.Length; t += 3)
        {
            Union(parent, weldID[triangles[t]], weldID[triangles[t + 1]]);
            Union(parent, weldID[triangles[t + 1]], weldID[triangles[t + 2]]);
        }
        int[] pieceOf = new int[weldedCount];
        for (int i = 0; i < weldedCount; i++) pieceOf[i] = Find(parent, i);

        //1. Build the graph
        List<Edge>[] graph = new List<Edge>[weldedCount];
        for (int i = 0; i < weldedCount; i++) graph[i] = new List<Edge>();

        //Mesh edges: cost = real length
        int meshEdges =0;
        for (int t = 0; t < triangles.Length; t += 3)
        {
            for (int k = 0; k < 3; k++)
            {
                int a = weldID[triangles[t + k]];
                int b = weldID[triangles[t + (k + 1) % 3]];
                if (a == b) continue;
                AddEdge(graph, a, b, Vector3.Distance(weldedPos[a], weldedPos[b]));
                meshEdges++;
            }
        }

        //Jump edges between different pieces closer than Jumpradius: cost = length * JumpPenalty
        //Spatial grid cell size = Jumpradius, so we only check nearby cells for jump edges
        Dictionary<Vector3Int, List<int>> spatialGrid = new Dictionary<Vector3Int, List<int>>();
        for (int i = 0; i < weldedCount; i++)
        {
            Vector3Int cell = CellOf(weldedPos[i], JumpRadius);
            if (!spatialGrid.TryGetValue(cell, out List<int> list))
            {
                list = new List<int>();
                spatialGrid[cell] = list;
            }
            list.Add(i);
        }

        int jumpEdges = 0;
        for (int i=0; i< weldedCount; i++)
        {
            Vector3Int c = CellOf(weldedPos[i], JumpRadius);
            for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            for (int dz = -1; dz <= 1; dz++)
            {
                if(!spatialGrid.TryGetValue(new Vector3Int(c.x + dx, c.y + dy, c.z + dz), out List<int> nearby)) continue;
                foreach (int j in nearby)
                {
                    if (j <= i || pieceOf[j] == pieceOf[i]) continue; // same piece, already connected by mesh edges
                    float d = Vector3.Distance(weldedPos[i], weldedPos[j]);
                    if (d > JumpRadius) continue;
                    AddEdge(graph, i, j, d * JumpPenalty);
                    jumpEdges++;
                }
            }
        }

        // 2. Dijkstra's algorithm from the base of the tree (lowest vertex)
        int root =0;
        for (int i = 1; i < weldedCount; i++) if (weldedPos[i].y < weldedPos[root].y) root = i;

        float[] dist = new float[weldedCount];
        for (int i = 0; i < weldedCount; i++) dist[i] = float.MaxValue;
        dist[root] = 0f;
        MinHeap heap = new MinHeap();
        heap.Push(root, 0f);
        while (heap.Count > 0)
        {
            int u = heap.Pop(out float du);
            if (du > dist[u]) continue; // stale entry
            foreach (Edge edge in graph[u])
            {
                float nd = du + edge.cost;
                if (nd < dist[edge.to])
                {
                    dist[edge.to] = nd;
                    heap.Push(edge.to, nd);
                }
            }
        }

        //3.Normalize to t in 1..1
        float maxDist = 0f;
        int unreached = 0;
        for (int i = 0; i < weldedCount; i++)
        {
            if(dist[i] == float.MaxValue) unreached++;
            else if (dist[i] > maxDist) maxDist = dist[i];
        }
        float[] growT =new float[weldedCount];
        for (int i = 0; i < weldedCount; i++)
            {growT[i] = dist[i] == float.MaxValue ? 1f : dist[i] / maxDist;}  // unreached grows last
        // 4. Copy the mesh and write UV2 = (position xyz, t)
        Mesh grown = Object.Instantiate(barkMesh);
        grown.name = barkMesh.name + "_grow";
        List<Vector4> uv2 = new List<Vector4>(vertices.Length);
        for (int i = 0; i < vertices.Length; i++)
        {uv2.Add(new Vector4(vertices[i].x, vertices[i].y, vertices[i].z, growT[weldID[i]]));}
        grown.SetUVs(2, uv2);  // channel 2 = "UV2" in Shader Graph (channel 1 is the lightmap UV)

        string path = SaveGrowMesh(grown, barkMesh);
        Debug.Log("[BAKER] Bark growth baked: " + selectedObject.name +
                    "\n  welded points: " + weldedCount + "  mesh edges: " + meshEdges + "  jump edges: "
  + jumpEdges +
                    "\n  root: " + weldedPos[root].ToString("F3") + "  max path cost: " +
  maxDist.ToString("F2") + "  unreached: " + unreached +
                    "\n  saved: " + path);
    }
    
    // 5 bake leaves growth (LOD0) by copying the bark growth t to the leaves submesh UV2(attach point xyz, t)
    [MenuItem("Tools/CC/Tree Growth Baker/Bake Leaves Growth (LOD0)")]
    public static void BakeLeavesGrowth()
    {
        GameObject selectedObject = Selection.activeGameObject;
        if (selectedObject == null) { Debug.LogError("No GameObject selected."); return; }
        LODGroup lodGroup = selectedObject.GetComponentInChildren<LODGroup>(true);
        if (lodGroup == null) { Debug.Log("No LoD Group found."); return; }

        Renderer barkRenderer = FindLod0Part(lodGroup, false, out int barkSub);
        Renderer leafRenderer = FindLod0Part(lodGroup, true, out int leafSub);
        if (barkRenderer == null || leafRenderer == null) { Debug.LogError("Could not find both bark and leaf renderers in LOD0."); return; }

        // Reuse the baked bark growth mesh to get the t values
        Mesh barkMesh = barkRenderer.GetComponent<MeshFilter>().sharedMesh;
        Mesh barGrown = AssetDatabase.LoadAssetAtPath<Mesh>(GrowMeshPath(barkMesh));
        if (barGrown == null) { Debug.LogError("No baked bark growth mesh found. Please bake bark growth first." + GrowMeshPath(barkMesh)); return; }
        List<Vector4> barkUV2 = new List<Vector4>();
        barGrown.GetUVs(2, barkUV2); // channel 2 = "UV2" in Shader Graph (channel 1 is the lightmap UV)
        Vector3[] barkVerts = barkMesh.vertices;

        //Bark points in the LEAF object space ( the 2 renderers may have different transforms)
        Vector3[] barkInLeafSpace = new Vector3[barkVerts.Length];
        for ( int i = 0; i < barkVerts.Length; i++)
        {
            barkInLeafSpace[i] = leafRenderer.transform.InverseTransformPoint(barkRenderer.transform.TransformPoint(barkVerts[i]));
        }

        //Spatial grid over bark points for fast nearest neighbor search
        const float gridCellSize = 0.25f;
        const int maxRing = 12; // search up to 12 cells (3m) away
        Dictionary<Vector3Int, List<int>> barkGrid = new Dictionary<Vector3Int, List<int>>();
        for (int i = 0; i < barkInLeafSpace.Length; i++)
        {
            Vector3Int cell = CellOf(barkInLeafSpace[i], gridCellSize);
            if (!barkGrid.TryGetValue(cell, out List<int> list))
            {
                list = new List<int>();
                barkGrid[cell] = list;
            }
            list.Add(i);
        }

        Mesh leafSource = leafRenderer.GetComponent<MeshFilter>().sharedMesh;;
        Vector3[] leafVerts = leafSource.vertices;
        int[] leafTris = leafSource.GetTriangles(leafSub);

        // 1. Leaf inslands: vertices that share a triangle are in the same island (union-find)
        int[] parent = new int[leafVerts.Length];
        for (int i = 0; i < leafVerts.Length; i++) parent[i] = i;
        for (int t = 0; t < leafTris.Length; t += 3)
        {
            Union(parent, leafTris[t], leafTris[t + 1]);
            Union(parent, leafTris[t + 1], leafTris[t + 2]);
        }

        // 2. Attach point: the leaf vertex closest to the bark
        Dictionary<int, int> attachVert = new Dictionary<int, int>(); // island root -> leaf vertex index
        Dictionary<int, int> attachBark = new Dictionary<int, int>(); // island root -> bark vertex index
        Dictionary<int, float> attachDist = new Dictionary<int, float>(); // island root -> distance to bark
        for (int i = 0; i < leafVerts.Length; i++)
        {
            int island = Find(parent, i);
            int nearest = NearestPoint(barkGrid, barkInLeafSpace, leafVerts[i], gridCellSize, maxRing, out float dist);
            if (nearest <0) continue; // no bark nearby
            if (!attachVert.TryGetValue(island, out int oldLeaf) || dist < attachDist[island])
            {
                attachVert[island] = i;
                attachBark[island] = nearest;
                attachDist[island] = dist;
            }
        }

        int notFound = 0;
        HashSet<int> islands = new HashSet<int>();
        List<Vector4> leafUV2 = new List<Vector4>(leafVerts.Length);
        for (int i = 0; i < leafVerts.Length; i++)
        {
            int island = Find(parent, i);
            if (islands.Add(island) && ! attachVert.ContainsKey(island)) notFound++;
            if(attachVert.TryGetValue(island, out int av))
            {
                leafUV2.Add(new Vector4(leafVerts[av].x, leafVerts[av].y, leafVerts[av].z, barkUV2[attachBark[island]].w));
            }
            else
            {
                leafUV2.Add(new Vector4(leafVerts[i].x, leafVerts[i].y, leafVerts[i].z, 1f));
            }
        }

            Mesh grown = Object.Instantiate(leafSource);
            grown.name = leafSource.name + "_grow";
            grown.SetUVs(2, leafUV2);
            string path=SaveGrowMesh(grown, leafSource);

            // Attach distance stats: how far leaves hang from the bark
            List<float> dists = new List<float>(attachDist.Values);
            dists.Sort();
            Debug.Log("[BAKER] Leaf growth baked: " + selectedObject.name +
                    "\n  leaf verts: " + leafVerts.Length + "  leaves (islands): " + islands.Count + "  no bark found: " + notFound +
                    "\n  attach distance (m)  50%: " + dists[dists.Count / 2].ToString("F3") +
                    "  99%: " + dists[dists.Count * 99 / 100].ToString("F3") + " max: " + dists[dists.Count - 1].ToString("F3") +
                    "\n  saved: " + path);
    }

    // 6 bake LOD1+ (combined bark+leaf meshes) by copying t from the baked LOD0 bark
    [MenuItem("Tools/CC/Tree Growth Baker/Bake LOD1+ Growth")]
    public static void BakeLodsGrowth()
    {
        GameObject selectedObject = Selection.activeGameObject;
        if (selectedObject == null) { Debug.LogError("No GameObject selected."); return; }
        LODGroup lodGroup = selectedObject.GetComponentInChildren<LODGroup>(true);
        if (lodGroup == null) { Debug.LogError("No LODGroup found."); return; }

        // The baked LOD0 bark is the reference for every lower LOD
        Renderer barkRenderer = FindLod0Part(lodGroup, false, out int barkSub);
        if (barkRenderer == null) { Debug.LogError("No LOD0 bark renderer found."); return; }
        Mesh barkMesh = barkRenderer.GetComponent<MeshFilter>().sharedMesh;
        Mesh barkGrown = AssetDatabase.LoadAssetAtPath<Mesh>(GrowMeshPath(barkMesh));
        if (barkGrown == null) { Debug.LogError("Bake LOD0 bark first: " + GrowMeshPath(barkMesh)); return; }
        List<Vector4> allUV2 = new List<Vector4>();
        barkGrown.GetUVs(2, allUV2);
        Vector3[] allVerts = barkMesh.vertices;

        // Reference points = vertices used by LOD0's non-leaf submeshes only. For a separate bark mesh (oak)
        // that is every vertex, as before; for a combined LOD0 (bark + leaves in one mesh) it skips the leaves.
        Material[] lod0Materials = barkRenderer.sharedMaterials;
        HashSet<int> barkUsed = new HashSet<int>();
        for (int s = 0; s < barkMesh.subMeshCount; s++)
            if (s < lod0Materials.Length && !IsLeafMaterial(lod0Materials[s]))
                barkUsed.UnionWith(barkMesh.GetTriangles(s));
        Vector3[] barkVerts = new Vector3[barkUsed.Count];
        List<Vector4> barkUV2 = new List<Vector4>(barkUsed.Count);
        int k = 0;
        foreach (int v in barkUsed)
        {
            barkVerts[k++] = allVerts[v];
            barkUV2.Add(allUV2[v]);
        }

        LOD[] lods = lodGroup.GetLODs();
        for (int lodIndex = 1; lodIndex < lods.Length; lodIndex++)
        {
            foreach (Renderer renderer in lods[lodIndex].renderers)
            {
                if (renderer == null) continue;
                MeshFilter meshFilter = renderer.GetComponent<MeshFilter>();
                if (meshFilter == null || meshFilter.sharedMesh == null) continue;
                string log = BakeOneLodMesh(renderer, meshFilter.sharedMesh, barkRenderer, barkVerts, barkUV2);
                Debug.Log("[BAKER] LOD" + lodIndex + " " + log);
            }
        }
    }

    // One LOD1+ mesh: bark submeshes copy the nearest LOD0 bark t, leaf submeshes get islands + attach points
    private static string BakeOneLodMesh(Renderer renderer, Mesh source, Renderer barkRenderer, Vector3[] barkVerts, List<Vector4> barkUV2)
    {
        // LOD0 bark points in THIS renderer's object space
        Vector3[] barkLocal = new Vector3[barkVerts.Length];
        for (int i = 0; i < barkVerts.Length; i++)
        {
            barkLocal[i] = renderer.transform.InverseTransformPoint(barkRenderer.transform.TransformPoint(barkVerts[i]));
        }
        const float cellSize = 0.25f;
        const int maxRing = 12;
        Dictionary<Vector3Int, List<int>> grid = BuildGrid(barkLocal, cellSize);

        Vector3[] verts = source.vertices;
        Vector4[] uv2 = new Vector4[verts.Length];
        for (int i = 0; i < verts.Length; i++)
        {
            uv2[i] = new Vector4(verts[i].x, verts[i].y, verts[i].z, 1f);  // default for unused vertices
        }

        Material[] materials = renderer.sharedMaterials;
        string log = source.name + " (" + verts.Length + " verts)";
        for (int s = 0; s < source.subMeshCount; s++)
        {
            int[] tris = source.GetTriangles(s);
            bool isLeaf = s < materials.Length && IsLeafMaterial(materials[s]);
            if (!isLeaf)
            {
                // Bark: each vertex takes t from the nearest LOD0 bark point
                HashSet<int> used = new HashSet<int>(tris);
                foreach (int v in used)
                {
                    int nearest = NearestPoint(grid, barkLocal, verts[v], cellSize, maxRing, out float dist);
                    uv2[v].w = nearest >= 0 ? barkUV2[nearest].w : 1f;
                }
                log += "\n  sub" + s + " bark: " + used.Count + " verts";
            }
            else
            {
                BakeLeafIslands(verts, tris, grid, barkLocal, barkUV2, cellSize, maxRing, uv2,
                                out int islandCount, out int maxIslandSize, out int notFound);
                log += "\n  sub" + s + " leaf: islands " + islandCount + "  biggest island " + maxIslandSize +
                       " verts  no bark found " + notFound;
            }
        }

        Mesh grown = Object.Instantiate(source);
        grown.name = source.name + "_grow";
        grown.SetUVs(2, uv2);
        log += "\n  saved: " + SaveGrowMesh(grown, source);
        return log;
    }

    // 7 shrubs made only of leaf cards (no bark, e.g. Chamise): t = distance from the bush base, all LODs
    [MenuItem("Tools/CC/Tree Growth Baker/Bake Shrub Growth (cards only)")]
    public static void BakeShrubGrowth()
    {
        GameObject selectedObject = Selection.activeGameObject;
        if (selectedObject == null) { Debug.LogError("No GameObject selected."); return; }
        LODGroup lodGroup = selectedObject.GetComponentInChildren<LODGroup>(true);
        if (lodGroup == null) { Debug.LogError("No LODGroup found."); return; }
        LOD[] lods = lodGroup.GetLODs();

        // Root = bottom centre of the LOD0 vertices (world space), shared by every LOD so their fronts match.
        // Computed from vertices because Renderer.bounds is not valid on a prefab asset.
        bool hasBounds = false;
        Bounds bounds = new Bounds();
        foreach (Renderer renderer in lods[0].renderers)
        {
            Mesh mesh = MeshOf(renderer);
            if (mesh == null) continue;
            foreach (Vector3 v in mesh.vertices)
            {
                Vector3 w = renderer.transform.TransformPoint(v);
                if (!hasBounds) { bounds = new Bounds(w, Vector3.zero); hasBounds = true; }
                else bounds.Encapsulate(w);
            }
        }
        if (!hasBounds) { Debug.LogError("No LOD0 mesh found."); return; }
        Vector3 rootWorld = new Vector3(bounds.center.x, bounds.min.y, bounds.center.z);

        // LOD0 sets the scale: t = 1 at its farthest card pivot; lower LODs reuse it (clamped)
        float maxDist = 0.0001f;
        foreach (Renderer renderer in lods[0].renderers)
        {
            Mesh mesh = MeshOf(renderer);
            if (mesh == null) continue;
            int[] pivotOf = CardPivots(mesh, renderer.transform, rootWorld, out float[] dist, out int islands, out int biggest);
            foreach (int p in pivotOf)
                if (p >= 0) maxDist = Mathf.Max(maxDist, dist[p]);
        }

        StringBuilder log = new StringBuilder("[BAKER] Shrub growth baked: " + selectedObject.name +
            "  root: " + rootWorld.ToString("F3") + "  max distance: " + maxDist.ToString("F2") + " m");
        for (int lodIndex = 0; lodIndex < lods.Length; lodIndex++)
        {
            foreach (Renderer renderer in lods[lodIndex].renderers)
            {
                Mesh source = MeshOf(renderer);
                if (source == null) continue;
                int[] pivotOf = CardPivots(source, renderer.transform, rootWorld, out float[] dist, out int islands, out int biggest);

                Vector3[] verts = source.vertices;
                Vector4[] uv2 = new Vector4[verts.Length];
                for (int i = 0; i < verts.Length; i++)
                {
                    int p = pivotOf[i];
                    if (p < 0)
                    {
                        uv2[i] = new Vector4(verts[i].x, verts[i].y, verts[i].z, 1f);   // unused vertex
                        continue;
                    }
                    float t = Mathf.Clamp01(dist[p] / maxDist);
                    uv2[i] = new Vector4(verts[p].x, verts[p].y, verts[p].z, t);       // same layout as oak leaves
                }

                Mesh grown = Object.Instantiate(source);
                grown.name = source.name + "_grow";
                grown.SetUVs(2, uv2);
                string path = SaveGrowMesh(grown, source);
                log.Append("\n  LOD" + lodIndex + " " + source.name + " (" + verts.Length + " verts)  islands: " + islands +
                           "  biggest island: " + biggest + " verts\n    saved: " + path);
            }
        }
        Debug.Log(log.ToString());
    }

    // 8 LOD0 where bark and leaves share ONE mesh (e.g. SpeedTree Manzanita). Assign the CC grow materials first:
    // submeshes are split by material (leaf shader = leaves, anything else = bark), same rule as the other menus.
    // Afterwards run "Bake LOD1+ Growth" for the lower LODs.
    [MenuItem("Tools/CC/Tree Growth Baker/Bake Combined LOD0 Growth")]
    public static void BakeCombinedLod0Growth()
    {
        GameObject selectedObject = Selection.activeGameObject;
        if (selectedObject == null) { Debug.LogError("No GameObject selected."); return; }
        LODGroup lodGroup = selectedObject.GetComponentInChildren<LODGroup>(true);
        if (lodGroup == null) { Debug.LogError("No LODGroup found."); return; }

        // The LOD0 renderer that has both a bark and a leaf submesh
        Renderer renderer = null;
        foreach (Renderer r in lodGroup.GetLODs()[0].renderers)
        {
            Mesh m = MeshOf(r);
            if (m == null) continue;
            bool hasBark = false, hasLeaf = false;
            Material[] mats = r.sharedMaterials;
            for (int s = 0; s < m.subMeshCount && s < mats.Length; s++)
            {
                if (IsLeafMaterial(mats[s])) hasLeaf = true; else hasBark = true;
            }
            if (hasBark && hasLeaf) { renderer = r; break; }
        }
        if (renderer == null)
        {
            Debug.LogError("No LOD0 renderer with both bark and leaf submeshes. Assign CC_BarkGrow / CC_LeafGrow materials first.");
            return;
        }

        Mesh source = MeshOf(renderer);
        Vector3[] verts = source.vertices;
        Material[] materials = renderer.sharedMaterials;
        List<int> barkTris = new List<int>();
        List<int[]> leafTriLists = new List<int[]>();
        for (int s = 0; s < source.subMeshCount && s < materials.Length; s++)
        {
            if (IsLeafMaterial(materials[s])) leafTriLists.Add(source.GetTriangles(s));
            else barkTris.AddRange(source.GetTriangles(s));
        }

        // 1. Bark: weld, pieces, mesh edges + jump edges, Dijkstra from the lowest bark vertex
        float[] barkT = ComputeBarkT(verts, barkTris.ToArray(), out HashSet<int> barkUsed, out string barkLog);

        Vector4[] uv2 = new Vector4[verts.Length];
        for (int i = 0; i < verts.Length; i++)
            uv2[i] = new Vector4(verts[i].x, verts[i].y, verts[i].z, 1f);   // default for unused vertices
        foreach (int v in barkUsed)
            uv2[v].w = barkT[v];

        // 2. Leaves: islands + attach point, t of the nearest bark point (same mesh, so no space conversion)
        Vector3[] barkPoints = new Vector3[barkUsed.Count];
        List<Vector4> barkPointUV2 = new List<Vector4>(barkUsed.Count);
        int k = 0;
        foreach (int v in barkUsed)
        {
            barkPoints[k++] = verts[v];
            barkPointUV2.Add(uv2[v]);
        }
        const float cellSize = 0.25f;
        const int maxRing = 12;
        Dictionary<Vector3Int, List<int>> grid = BuildGrid(barkPoints, cellSize);

        StringBuilder log = new StringBuilder("[BAKER] Combined LOD0 growth baked: " + selectedObject.name +
                                              "  mesh: " + source.name + " (" + verts.Length + " verts)\n  " + barkLog);
        foreach (int[] leafTris in leafTriLists)
        {
            BakeLeafIslands(verts, leafTris, grid, barkPoints, barkPointUV2, cellSize, maxRing, uv2,
                            out int islandCount, out int maxIslandSize, out int notFound);
            log.Append("\n  leaf submesh: islands " + islandCount + "  biggest island " + maxIslandSize +
                       " verts  no bark found " + notFound);
        }

        Mesh grown = Object.Instantiate(source);
        grown.name = source.name + "_grow";
        grown.SetUVs(2, uv2);
        log.Append("\n  saved: " + SaveGrowMesh(grown, source));
        Debug.Log(log.ToString());
    }

    // Growth order t (0 root .. 1 farthest) for the vertices used by barkTris; same graph rules as Bake Bark Growth.
    // Returns t per original vertex index (only meaningful for vertices in barkUsed).
    private static float[] ComputeBarkT(Vector3[] vertices, int[] barkTris, out HashSet<int> barkUsed, out string log)
    {
        barkUsed = new HashSet<int>(barkTris);
        int[] weldID = WeldByPosition(vertices, WeldPrecision, out int weldedCount);
        Vector3[] weldedPos = new Vector3[weldedCount];
        bool[] isBark = new bool[weldedCount];
        for (int i = 0; i < vertices.Length; i++) weldedPos[weldID[i]] = vertices[i];
        foreach (int v in barkUsed) isBark[weldID[v]] = true;

        int[] parent = new int[weldedCount];
        for (int i = 0; i < weldedCount; i++) parent[i] = i;
        for (int t = 0; t < barkTris.Length; t += 3)
        {
            Union(parent, weldID[barkTris[t]], weldID[barkTris[t + 1]]);
            Union(parent, weldID[barkTris[t + 1]], weldID[barkTris[t + 2]]);
        }

        List<Edge>[] graph = new List<Edge>[weldedCount];
        for (int i = 0; i < weldedCount; i++) graph[i] = new List<Edge>();
        int meshEdges = 0;
        for (int t = 0; t < barkTris.Length; t += 3)
        {
            for (int e = 0; e < 3; e++)
            {
                int a = weldID[barkTris[t + e]];
                int b = weldID[barkTris[t + (e + 1) % 3]];
                if (a == b) continue;
                AddEdge(graph, a, b, Vector3.Distance(weldedPos[a], weldedPos[b]));
                meshEdges++;
            }
        }

        // Jump edges between different bark pieces closer than JumpRadius (leaf vertices are never graph nodes)
        Dictionary<Vector3Int, List<int>> spatialGrid = new Dictionary<Vector3Int, List<int>>();
        for (int i = 0; i < weldedCount; i++)
        {
            if (!isBark[i]) continue;
            Vector3Int cell = CellOf(weldedPos[i], JumpRadius);
            if (!spatialGrid.TryGetValue(cell, out List<int> list))
            {
                list = new List<int>();
                spatialGrid[cell] = list;
            }
            list.Add(i);
        }
        int jumpEdges = 0;
        for (int i = 0; i < weldedCount; i++)
        {
            if (!isBark[i]) continue;
            Vector3Int c = CellOf(weldedPos[i], JumpRadius);
            for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            for (int dz = -1; dz <= 1; dz++)
            {
                if (!spatialGrid.TryGetValue(new Vector3Int(c.x + dx, c.y + dy, c.z + dz), out List<int> nearby)) continue;
                foreach (int j in nearby)
                {
                    if (j <= i || Find(parent, j) == Find(parent, i)) continue;
                    float d = Vector3.Distance(weldedPos[i], weldedPos[j]);
                    if (d > JumpRadius) continue;
                    AddEdge(graph, i, j, d * JumpPenalty);
                    jumpEdges++;
                }
            }
        }

        // Root = lowest BARK vertex
        int root = -1;
        for (int i = 0; i < weldedCount; i++)
            if (isBark[i] && (root < 0 || weldedPos[i].y < weldedPos[root].y)) root = i;

        float[] dist = new float[weldedCount];
        for (int i = 0; i < weldedCount; i++) dist[i] = float.MaxValue;
        if (root >= 0)
        {
            dist[root] = 0f;
            MinHeap heap = new MinHeap();
            heap.Push(root, 0f);
            while (heap.Count > 0)
            {
                int u = heap.Pop(out float du);
                if (du > dist[u]) continue;   // stale entry
                foreach (Edge edge in graph[u])
                {
                    float nd = du + edge.cost;
                    if (nd < dist[edge.to]) { dist[edge.to] = nd; heap.Push(edge.to, nd); }
                }
            }
        }

        float maxDist = 0.0001f;
        int unreached = 0, barkPoints = 0;
        for (int i = 0; i < weldedCount; i++)
        {
            if (!isBark[i]) continue;
            barkPoints++;
            if (dist[i] == float.MaxValue) unreached++;
            else maxDist = Mathf.Max(maxDist, dist[i]);
        }

        float[] tPerVertex = new float[vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
        {
            float d = dist[weldID[i]];
            tPerVertex[i] = d == float.MaxValue ? 1f : d / maxDist;   // unreached grows last
        }

        log = "bark: welded points " + barkPoints + "  mesh edges " + meshEdges + "  jump edges " + jumpEdges +
              "  root " + (root >= 0 ? weldedPos[root].ToString("F3") : "none") +
              "  max path cost " + maxDist.ToString("F2") + "  unreached " + unreached;
        return tPerVertex;
    }

    private static Mesh MeshOf(Renderer renderer)
    {
        if (renderer == null) return null;
        MeshFilter meshFilter = renderer.GetComponent<MeshFilter>();
        return meshFilter != null ? meshFilter.sharedMesh : null;
    }

    // LOD0 renderer submesh whose material is not a leaf shader
    private static Mesh FindLod0Bark(LODGroup lodGroup, out int barkSub)
    {
        barkSub = -1;
        foreach (Renderer renderer in lodGroup.GetLODs()[0].renderers)
        {
            if (renderer == null) continue;
            MeshFilter meshFilter = renderer.GetComponent<MeshFilter>();
            if (meshFilter == null || meshFilter.sharedMesh == null) continue;
            Material[] materials = renderer.sharedMaterials;
            for (int s = 0; s < meshFilter.sharedMesh.subMeshCount; s++)
            {
                if (s < materials.Length && !IsLeafMaterial(materials[s]))
                {
                    barkSub = s;
                    return meshFilter.sharedMesh;
                }
            }
        }
        return null;
    }

    // First LOD0 renderer whose submes is (wantleaf = true) or have leaf material
    private static Renderer FindLod0Part(LODGroup lodGroup, bool wantLeaf, out int sub)
    {
        sub =-1;
        foreach(Renderer renderer in lodGroup.GetLODs()[0].renderers)
        {
            if (renderer == null) continue;
            MeshFilter meshFilter = renderer.GetComponent<MeshFilter>();
            if (meshFilter == null || meshFilter.sharedMesh == null) continue;
            Material[] materials = renderer.sharedMaterials;
            for (int s=0; s < meshFilter.sharedMesh.subMeshCount; s++)
            {
                if (s < materials.Length && IsLeafMaterial(materials[s]) == wantLeaf)
                {
                    sub = s;
                    return renderer;
                }
            }
        }

        return null;
    }

    // Where SaveGrowthMesh puts the baked copy of a source mesh
    private static string GrowMeshPath(Mesh source)
    {
        string folder =  Path.GetDirectoryName(AssetDatabase.GetAssetPath(source)).Replace('\\', '/') + "/Grow";
        
        return folder + "/" + source.name + "_grow.asset";
    }

    // Nearest point to p, searching the grid ring by ring outward; -1 if nothing within maxRing cells
    private static int NearestPoint(Dictionary<Vector3Int, List<int>> grid, Vector3[] points, Vector3 p, float cellSize, int maxRing, out float bestDist)
    {
    Vector3Int c = CellOf(p, cellSize);
    int best = -1;
    float bestSq = float.MaxValue;
    for (int ring = 0; ring <= maxRing; ring++)
    {
        for (int dx = -ring; dx <= ring; dx++)
        for (int dy = -ring; dy <= ring; dy++)
        for (int dz = -ring; dz <= ring; dz++)
        {
            if (Mathf.Max(Mathf.Abs(dx), Mathf.Max(Mathf.Abs(dy), Mathf.Abs(dz))) != ring) continue;  // only this ring's shell
            if (!grid.TryGetValue(new Vector3Int(c.x + dx, c.y + dy, c.z + dz), out List<int> list)) 
                continue;
            foreach (int j in list)
            {
                float d = (points[j] - p).sqrMagnitude;
                if (d < bestSq) { bestSq = d; best = j; }
            }
        }
        // Every cell outside this ring is at least ring * cellSize away, so nothing farther can beat it
        if (best >= 0 && bestSq <= (ring * cellSize) * (ring * cellSize))
        break;
    }
    
    bestDist = best >= 0 ? Mathf.Sqrt(bestSq) : float.MaxValue;
    return best;
    }
    private static Vector3Int CellOf(Vector3 p, float cellSize)
    {
        return new Vector3Int(Mathf.FloorToInt(p.x / cellSize), Mathf.FloorToInt(p.y / cellSize),
Mathf.FloorToInt(p.z / cellSize));
    }

    // Spatial grid: cell -> point indices
    private static Dictionary<Vector3Int, List<int>> BuildGrid(Vector3[] points, float cellSize)
    {
        Dictionary<Vector3Int, List<int>> grid = new Dictionary<Vector3Int, List<int>>();
        for (int i = 0; i < points.Length; i++)
        {
            Vector3Int cell = CellOf(points[i], cellSize);
            if (!grid.TryGetValue(cell, out List<int> list))
            {
                list = new List<int>();
                grid[cell] = list;
            }
            list.Add(i);
        }
        return grid;
    }

    // Leaf islands of one submesh: every vertex of an island gets (attach point xyz, t of the bark nearest to it)
    private static void BakeLeafIslands(Vector3[] verts, int[] tris, Dictionary<Vector3Int, List<int>> grid,
                                        Vector3[] barkLocal, List<Vector4> barkUV2, float cellSize, int maxRing,
                                        Vector4[] uv2, out int islandCount, out int maxIslandSize, out int notFound)
    {
        int[] parent = new int[verts.Length];
        for (int i = 0; i < verts.Length; i++) parent[i] = i;
        for (int t = 0; t < tris.Length; t += 3)
        {
            Union(parent, tris[t], tris[t + 1]);
            Union(parent, tris[t + 1], tris[t + 2]);
        }

        HashSet<int> used = new HashSet<int>(tris);
        Dictionary<int, int> attachVert = new Dictionary<int, int>();     // island root -> leaf vertex
        Dictionary<int, int> attachBark = new Dictionary<int, int>();     // island root -> bark point
        Dictionary<int, float> attachDist = new Dictionary<int, float>(); // island root -> distance
        Dictionary<int, int> islandSize = new Dictionary<int, int>();     // island root -> vertex count
        foreach (int v in used)
        {
            int island = Find(parent, v);
            islandSize[island] = islandSize.TryGetValue(island, out int n) ? n + 1 : 1;
            int nearest = NearestPoint(grid, barkLocal, verts[v], cellSize, maxRing, out float dist);
            if (nearest < 0) continue;
            if (!attachDist.TryGetValue(island, out float oldDist) || dist < oldDist)
            {
                attachVert[island] = v;
                attachBark[island] = nearest;
                attachDist[island] = dist;
            }
        }

        foreach (int v in used)
        {
            int island = Find(parent, v);
            if (attachVert.TryGetValue(island, out int av))
            {
                Vector3 p = verts[av];
                uv2[v] = new Vector4(p.x, p.y, p.z, barkUV2[attachBark[island]].w);
            }
            // else keep the default (own position, t = 1)
        }

        islandCount = islandSize.Count;
        maxIslandSize = 0;
        foreach (int size in islandSize.Values) maxIslandSize = Mathf.Max(maxIslandSize, size);
        notFound = islandCount - attachVert.Count;
    }

    // Card islands over ALL submeshes: each used vertex -> its island's pivot (the vertex nearest the root), -1 if unused.
    // dist[i] = world distance from vertex i to the root.
    private static int[] CardPivots(Mesh mesh, Transform transform, Vector3 rootWorld, out float[] dist,
                                    out int islandCount, out int maxIslandSize)
    {
        Vector3[] verts = mesh.vertices;
        int[] parent = new int[verts.Length];
        for (int i = 0; i < verts.Length; i++) parent[i] = i;

        HashSet<int> used = new HashSet<int>();
        for (int s = 0; s < mesh.subMeshCount; s++)
        {
            int[] tris = mesh.GetTriangles(s);
            for (int t = 0; t < tris.Length; t += 3)
            {
                Union(parent, tris[t], tris[t + 1]);
                Union(parent, tris[t + 1], tris[t + 2]);
            }
            used.UnionWith(tris);
        }

        dist = new float[verts.Length];
        for (int i = 0; i < verts.Length; i++)
            dist[i] = Vector3.Distance(transform.TransformPoint(verts[i]), rootWorld);

        Dictionary<int, int> pivotOfIsland = new Dictionary<int, int>();  // island root -> pivot vertex
        Dictionary<int, int> islandSize = new Dictionary<int, int>();     // island root -> vertex count
        foreach (int v in used)
        {
            int island = Find(parent, v);
            islandSize[island] = islandSize.TryGetValue(island, out int n) ? n + 1 : 1;
            if (!pivotOfIsland.TryGetValue(island, out int best) || dist[v] < dist[best])
                pivotOfIsland[island] = v;
        }

        int[] pivotOf = new int[verts.Length];
        for (int i = 0; i < verts.Length; i++) pivotOf[i] = -1;
        foreach (int v in used) pivotOf[v] = pivotOfIsland[Find(parent, v)];

        islandCount = pivotOfIsland.Count;
        maxIslandSize = 0;
        foreach (int size in islandSize.Values) maxIslandSize = Mathf.Max(maxIslandSize, size);
        return pivotOf;
    }

    private static void AddEdge(List<Edge>[] adjacency, int a, int b, float cost)
    {
        adjacency[a].Add(new Edge(b, cost));
        adjacency[b].Add(new Edge(a, cost));
    }

    // Saves next to the source asset in a "Grow" folder; overwrites in place so references (GUID) survive re-baking
    private static string SaveGrowMesh(Mesh grown, Mesh source)
    {
        string sourceFolder = Path.GetDirectoryName(AssetDatabase.GetAssetPath(source)).Replace('\\','/');
        string folder = sourceFolder + "/Grow";
        if (!AssetDatabase.IsValidFolder(folder)) AssetDatabase.CreateFolder(sourceFolder, "Grow");

        string path = folder + "/" + grown.name + ".asset";
        Mesh existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        if (existing != null)
        {
            EditorUtility.CopySerialized(grown, existing);
            Object.DestroyImmediate(grown);
        }
        else
        {
            AssetDatabase.CreateAsset(grown, path);
        }
        AssetDatabase.SaveAssets();
        return path;
    }
    private static bool IsLeafMaterial(Material mat)
    {
        return mat != null && mat.shader != null && mat.shader.name.Contains("Leaf");
    }

    // Give vertices that sit at the same position (within "precision" meters) the same id
    private static int[] WeldByPosition(Vector3[] vertices, float precision, out int weldedCount)
    {
        Dictionary<Vector3Int, int> map = new Dictionary<Vector3Int, int>();
        int[] ids = new int[vertices.Length];
        weldedCount = 0;
        for (int i = 0; i < vertices.Length; i++)
        {
            Vector3 pos = vertices[i];
            Vector3Int key = new Vector3Int(Mathf.RoundToInt(pos.x / precision), Mathf.RoundToInt(pos.y / precision), Mathf.RoundToInt(pos.z / precision));
            if (!map.TryGetValue(key, out int id))
            {
                id = weldedCount++;
                map[key] = id;
            }
            ids[i] = id;
        }
        return ids;
    }

    // Iterative (not recursive) so long chains cannot overflow the stack
    private static int Find(int[] parent, int x)
    {
        while (parent[x] != x)
        {
            parent[x] = parent[parent[x]];  // path halving keeps the trees shallow
            x = parent[x];
        }
        return x;
    }

    private static void Union(int[] parent, int x, int y)
    {
        int rootX = Find(parent, x);
        int rootY = Find(parent, y);
        if (rootX != rootY)
            parent[rootY] = rootX;
    }
    private struct Edge
      {
          public int to;
          public float cost;
          public Edge(int to, float cost) { this.to = to; this.cost = cost; }
      }

      // Minimal binary min-heap of (point, cost) for Dijkstra (Unity's .NET has no PriorityQueue)
    private class MinHeap
    {
        private readonly List<int> items = new List<int>();
        private readonly List<float> keys = new List<float>();
        public int Count { get { return items.Count; } }

        public void Push(int item, float key)
        {
            items.Add(item);
            keys.Add(key);
            int i = items.Count - 1;
            while (i > 0)                                  // bubble up while smaller than parent
            {
                int p = (i - 1) / 2;
                if (keys[p] <= keys[i]) break;
                Swap(i, p);
                i = p;
            }
        }

        public int Pop(out float key)
        {
            int top = items[0];
            key = keys[0];
            int last = items.Count - 1;
            items[0] = items[last];
            keys[0] = keys[last];
            items.RemoveAt(last);
            keys.RemoveAt(last);
            int i = 0;
            while (true)                                   // sink down while bigger than a child
            {
                int l = 2 * i + 1, r = l + 1, s = i;
                if (l < items.Count && keys[l] < keys[s]) s = l;
                if (r < items.Count && keys[r] < keys[s]) s = r;
                if (s == i) break;
                Swap(i, s);
                i = s;
            }
            return top;
        }

        private void Swap(int a, int b)
        {
            int ti = items[a]; items[a] = items[b]; items[b] = ti;
            float tk = keys[a]; keys[a] = keys[b]; keys[b] = tk;
        }
      }
}
