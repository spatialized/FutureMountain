using UnityEditor;
using UnityEngine;

// TEMP diagnostic for "can't paint part of the terrain":
//   Tools/Probe Selected Terrain  -> setup + a 16x16 map of the dominant layer per cell
//   Tools/Probe Snapshot         -> remember the current splat weights
//   Tools/Probe Diff             -> where the splat weights changed since the snapshot (normalized + world)
public static class TerrainPaintProbe
{
    static float[,,] snapshot;
    static Terrain snapshotTerrain;

    static Terrain Selected()
    {
        Terrain t = Selection.activeGameObject ? Selection.activeGameObject.GetComponent<Terrain>() : null;
        if (t == null) Debug.LogWarning("Select a Terrain first.");
        return t;
    }

    [MenuItem("Tools/Probe Selected Terrain")]
    static void Probe()
    {
        Terrain t = Selected();
        if (t == null) return;
        TerrainData d = t.terrainData;

        Debug.Log($"[PROBE] {t.name} pos={t.GetPosition()} size={d.size} alphamapRes={d.alphamapResolution} " +
                  $"layers={d.alphamapLayers} controlTextures={d.alphamapTextureCount} group={t.groupingID} " +
                  $"data={AssetDatabase.GetAssetPath(d)} material={(t.materialTemplate ? t.materialTemplate.name : "none")}");

        // Layer order matters: GroundBurn expects 0 = mud, 1 = grass, 2 = litter, 3 = burnt.
        TerrainLayer[] layers = d.terrainLayers;
        for (int i = 0; i < layers.Length; i++)
            Debug.Log($"[PROBE] layer {i}: {(layers[i] ? layers[i].name : "missing")} " +
                      $"(diffuse={(layers[i] && layers[i].diffuseTexture ? layers[i].diffuseTexture.name : "none")})");

        // Dominant layer per cell (M=mud G=grass L=litter B=burnt). Top row = far edge (z=1), left column = x=0.
        int res = d.alphamapResolution;
        float[,,] a = d.GetAlphamaps(0, 0, res, res);
        const int N = 16;
        string map = "[PROBE] dominant layer map (rows z=1 -> 0, columns x=0 -> 1):\n";
        string letters = "MGLB";
        for (int r = N - 1; r >= 0; r--)
        {
            int z = Mathf.Min(res - 1, Mathf.RoundToInt((r + 0.5f) / N * res));
            for (int c = 0; c < N; c++)
            {
                int x = Mathf.Min(res - 1, Mathf.RoundToInt((c + 0.5f) / N * res));
                int best = 0;
                for (int l = 1; l < d.alphamapLayers; l++) if (a[z, x, l] > a[z, x, best]) best = l;
                map += best < letters.Length ? letters[best] : '?';
            }
            map += "\n";
        }
        Debug.Log(map);
    }

    // Write a burnt (layer 3) square into the DATA at x 0.05-0.20, z 0.80-0.95 (top-left of the probe map),
    // so we can see where the renderer actually shows it. Undo with Ctrl+Z.
    [MenuItem("Tools/Probe Mark Top-Left")]
    static void MarkTopLeft()
    {
        Terrain t = Selected();
        if (t == null) return;
        TerrainData d = t.terrainData;
        int res = d.alphamapResolution;
        int x0 = Mathf.RoundToInt(0.05f * res), x1 = Mathf.RoundToInt(0.20f * res);
        int z0 = Mathf.RoundToInt(0.80f * res), z1 = Mathf.RoundToInt(0.95f * res);

        Undo.RegisterCompleteObjectUndo(d, "Probe Mark Top-Left");
        float[,,] block = new float[z1 - z0, x1 - x0, d.alphamapLayers];   // [z, x, layer]
        for (int z = 0; z < z1 - z0; z++)
            for (int x = 0; x < x1 - x0; x++)
                block[z, x, Mathf.Min(3, d.alphamapLayers - 1)] = 1f;
        d.SetAlphamaps(x0, z0, block);
        Debug.Log("[PROBE] wrote a burnt square into the data at x 0.05-0.20, z 0.80-0.95 (Ctrl+Z to undo).");
    }

    [MenuItem("Tools/Probe Snapshot")]
    static void Snapshot()
    {
        Terrain t = Selected();
        if (t == null) return;
        int res = t.terrainData.alphamapResolution;
        snapshot = t.terrainData.GetAlphamaps(0, 0, res, res);
        snapshotTerrain = t;
        Debug.Log("[PROBE] snapshot taken. Paint one stroke, then run Tools/Probe Diff.");
    }

    [MenuItem("Tools/Probe Diff")]
    static void Diff()
    {
        Terrain t = Selected();
        if (t == null) return;
        if (snapshot == null || snapshotTerrain != t) { Debug.LogWarning("[PROBE] take a snapshot of this terrain first."); return; }

        TerrainData d = t.terrainData;
        int res = d.alphamapResolution;
        float[,,] now = d.GetAlphamaps(0, 0, res, res);

        int minX = res, minZ = res, maxX = -1, maxZ = -1, count = 0;
        for (int z = 0; z < res; z++)
            for (int x = 0; x < res; x++)
                for (int l = 0; l < d.alphamapLayers; l++)
                    if (Mathf.Abs(now[z, x, l] - snapshot[z, x, l]) > 0.01f)
                    {
                        count++;
                        minX = Mathf.Min(minX, x); maxX = Mathf.Max(maxX, x);
                        minZ = Mathf.Min(minZ, z); maxZ = Mathf.Max(maxZ, z);
                        break;
                    }

        if (count == 0) { Debug.Log("[PROBE] diff: NOTHING changed on this terrain."); return; }

        Vector3 p = t.GetPosition();
        Vector3 s = d.size;
        float nx0 = (float)minX / res, nx1 = (float)maxX / res, nz0 = (float)minZ / res, nz1 = (float)maxZ / res;
        Debug.Log($"[PROBE] diff: {count} texels changed. normalized x {nx0:F2}-{nx1:F2}, z {nz0:F2}-{nz1:F2}. " +
                  $"world x {p.x + nx0 * s.x:F1}-{p.x + nx1 * s.x:F1}, z {p.z + nz0 * s.z:F1}-{p.z + nz1 * s.z:F1}");
    }
}
