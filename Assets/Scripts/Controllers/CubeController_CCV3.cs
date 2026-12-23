using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using Assets.Scripts.Models;   // CubeData (stream reads row.streamflow)

/// <summary>
/// Central Coast V3 cube controller.
///
/// Inherits <see cref="CubeController"/> (BigCreek) in full. Every method and
/// field of the base class is retained as-is; this subclass only adds and
/// overrides the Central Coast V3 per-patch behaviour (patch1 / patch2 as equal
/// members that split the cube by area, riparian clustering, grass as a carbon
/// layer, drought / fire death, stream response curve, per-patch dead prefabs).
///
/// Because it derives from CubeController, it slots into GameController's
/// CubeController[] arrays and is driven exactly like any other cube, so nothing
/// in the base game loop needs to change.
///
/// Extraction plan: V3-specific code is moved down from the base class into this
/// subclass one seam at a time. Until a feature is moved, it still runs from the
/// inherited base implementation, so behaviour is identical to the pre-refactor
/// build at every step. BigCreek cubes keep using CubeController directly and are
/// never affected by anything in this file.
/// </summary>
public class CubeController_CCV3 : CubeController
{
    // Stage 1: empty subclass. Swapping a Central Coast cube's component from
    // CubeController to CubeController_CCV3 changes nothing yet, because all V3
    // logic still lives in the base class and is inherited unchanged. This lets
    // us do the Unity component swap first, verify identical behaviour, and only
    // then move code down -- so no further scene rewiring is needed later.
    //
    // Later stages will move the V3 fields and methods here as overrides:
    //   - PatchDisplayInfo gains memberID + deadPrefab (patch1/patch2 fully equal)
    //   - two per-patch data buffers; hydrology area-weighted into the base buffer
    //   - per-patch overstory balance, grass-as-carbon, drought/fire death
    //   - stream response curve, per-patch dead prefabs, riparian clustering

    // ----- Stage 2: vegetation balance seam -----
    // The base class calls UpdateVegetationCore() once per step inside its
    // UpdateVegetation() scaffold (which still handles simulationOn plus roots /
    // shrubs / grass). Central Coast cubes run the per-patch balance instead of
    // the BigCreek single-patch path. The per-patch logic itself still lives in
    // the base class for now (UpdateVegetationCentralCoast, inherited as
    // protected); a later stage relocates it into this file.
    protected override void UpdateVegetationCore()
    {
        UpdateVegetationCentralCoast();         // Trees balanced per patch; grass stands in for the understory
        UpdateTerrainCoverFromData();
    }

    // ----- Terrain cover shader (GroundBurn.shadergraph) -----
    // Per-cube values go through the terrain's own splat property block, so every CC cube can share one
    // material while showing its own grass / litter / burn. BigCreek terrains never get this block.
    [Header("Central Coast terrain cover")]
    public bool terrainCoverTest = false;
    [Range(0f, 1f)] public float GrassCover = 0.5f;
    [Range(0f, 1f)] public float LitterCover = 0.2f;
    [Range(0f, 1f)] public float BurnAmount = 0.5f;

    [Header("Terrain cover (data)")]
    public float grassCoverGain = 1f;    // >1 makes grass reach full cover sooner
    public float litterCoverGain = 1f;   // >1 makes litter reach full cover sooner
    [Header("Terrain cover (current values, read-only)")]
    public float currentGrassCover;    // shown for debugging; written every step
    public float currentLitterCover;
    public float currentBurnScar;

    [Header("Terrain burn scar")]
    public float bigFireScar = 0.8f;        // scar strength right after a big fire
    public float smallFireScar = 0.15f;   // scar strength after a small fire
    public float scarFadeSteps = 365f;    // steps for the scar to fade out after the fire ends

    private float scarStrength = 0f;      // strength of the most recent fire's scar
    private int scarStartIdx = -1;        // last step that fire was active (fade starts after it)

    // CC shows burn scars through the terrain shader, not by rewriting the splatmap.
    protected override bool UseSplatmapFire => false;

    private MaterialPropertyBlock terrainCoverBlock;
    private static readonly int GrassCoverId = Shader.PropertyToID("_GrassCover");
    private static readonly int LitterCoverId = Shader.PropertyToID("_LitterCover");
    private static readonly int BurnAmountId = Shader.PropertyToID("_BurnAmount");
    private static readonly int BurnMaskId = Shader.PropertyToID("_BurnMask");
    private Texture2D burnMaskTex;          // burn map uploaded to the terrain shader (one texel per fire-grid cell)

    // Upload the burn map as _BurnMask (white = scar may show). null map = whole cube (white texture).
    // Fire-grid cell (x, y) == terrain UV, because FitFireGridToTerrain lays the grid exactly over the terrain.
    private void ApplyBurnMask(bool[,] map)
    {
        if (terrain == null) return;

        Texture2D tex = Texture2D.whiteTexture;
        if (map != null)
        {
            int w = map.GetLength(0), h = map.GetLength(1);
            if (burnMaskTex == null || burnMaskTex.width != w || burnMaskTex.height != h)
            {
                if (burnMaskTex != null) Destroy(burnMaskTex);
                burnMaskTex = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
                burnMaskTex.wrapMode = TextureWrapMode.Clamp;
                burnMaskTex.filterMode = FilterMode.Bilinear;   // soft cell edges; the shader noise roughens them
            }

            Color32[] pixels = new Color32[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    pixels[y * w + x] = map[x, y] ? new Color32(255, 255, 255, 255) : new Color32(0, 0, 0, 255);
            burnMaskTex.SetPixels32(pixels);
            burnMaskTex.Apply(false);
            tex = burnMaskTex;
        }

        if (terrainCoverBlock == null) terrainCoverBlock = new MaterialPropertyBlock();
        terrain.GetSplatMaterialPropertyBlock(terrainCoverBlock);
        terrainCoverBlock.SetTexture(BurnMaskId, tex);
        terrain.SetSplatMaterialPropertyBlock(terrainCoverBlock);
    }

    void OnDestroy()
    {
        if (burnMaskTex != null) Destroy(burnMaskTex);   // runtime texture, not an asset
    }

    // ----- Detail grass (CC_GrassDetail.shadergraph) -----
    // Terrain details have no per-terrain property block, so each CC cube publishes its terrain rectangle and
    // cover values into small global arrays; the grass shader finds its cube by world position (CCCubeCover.hlsl).
    // Detail draw distance comes from each Terrain's own Inspector value (no runtime override).
    // Density is scaled per camera view (set by CameraController_CCV3). 1 = the Terrain's Inspector density.
    // Needs the terrain's Detail Scatter Mode = Coverage; in Instance Count mode small fractions round to zero.
    public enum GrassView { Hidden, Overview, CubeView, Immersive }

    [Header("Detail grass density per camera view (fraction of the Terrain's density)")]
    [Range(0f, 1f)] public float grassFractionOverview = 0.4f;    // zoomed all the way out (idle / zone overview)
    [Range(0f, 1f)] public float grassFractionCubeView = 0.4f;    // normal zoom into this cube
    [Range(0f, 1f)] public float grassFractionImmersive = 1f;     // eye-level view inside this cube

    private float baseDetailDensity = -1f;                        // the Terrain's Inspector density (= 100%)
    private float appliedGrassFraction = -1f;

    public void SetGrassView(GrassView view)
    {
        if (terrain == null) return;
        if (baseDetailDensity < 0f) baseDetailDensity = terrain.detailObjectDensity;

        float f;
        switch (view)
        {
            case GrassView.Hidden:    f = 0f; break;
            case GrassView.Overview:  f = grassFractionOverview; break;
            case GrassView.CubeView:  f = grassFractionCubeView; break;
            default:                  f = grassFractionImmersive; break;
        }

        // Changing the density makes the terrain rebuild its detail patches, so only do it when it changes
        if (Mathf.Approximately(f, appliedGrassFraction)) return;
        appliedGrassFraction = f;
        terrain.detailObjectDensity = baseDetailDensity * f;
    }

    private const int MaxCoverCubes = 16;                                         // must match the HLSL arrays
    private static readonly Vector4[] coverRects  = new Vector4[MaxCoverCubes];   // xMin, zMin, xMax, zMax
    private static readonly Vector4[] coverValues = new Vector4[MaxCoverCubes];   // grass cover, burn, -, -
    private static int coverCubeCount = 0;
    private static readonly int CoverRectsId  = Shader.PropertyToID("_CCCoverRects");
    private static readonly int CoverValuesId = Shader.PropertyToID("_CCCoverValues");
    private static readonly int CoverCountId  = Shader.PropertyToID("_CCCoverCount");
    private int coverSlot = -1;                                                   // this cube's slot in the arrays

    // Reset the shared slots when play starts, also when domain reload is disabled in the editor.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetDetailCover()
    {
        coverCubeCount = 0;
        System.Array.Clear(coverRects, 0, MaxCoverCubes);
        System.Array.Clear(coverValues, 0, MaxCoverCubes);
    }

    private void PublishDetailCover(float grass, float burn)
    {
        if (terrain == null) return;
        if (coverSlot < 0)
        {
            if (coverCubeCount >= MaxCoverCubes) return;
            coverSlot = coverCubeCount++;
        }

        if (terrain.gameObject.activeInHierarchy)
        {
            Vector3 p = terrain.GetPosition();
            Vector3 s = terrain.terrainData.size;
            coverRects[coverSlot] = new Vector4(p.x, p.z, p.x + s.x, p.z + s.z);
        }
        else
        {
            coverRects[coverSlot] = Vector4.zero;   // hidden cube (e.g. side cube at the same spot): match nothing
        }
        coverValues[coverSlot] = new Vector4(grass, burn, 0f, 0f);

        Shader.SetGlobalVectorArray(CoverRectsId, coverRects);
        Shader.SetGlobalVectorArray(CoverValuesId, coverValues);
        Shader.SetGlobalFloat(CoverCountId, coverCubeCount);
    }

    // Push this cube's cover values to its terrain material.
    protected void ApplyTerrainCover(float grass, float litter, float burn)
    {
        if (terrain == null) return;
        if(terrainCoverBlock == null)
            terrainCoverBlock = new MaterialPropertyBlock();

        terrain.GetSplatMaterialPropertyBlock(terrainCoverBlock);
        terrainCoverBlock.SetFloat(GrassCoverId, Mathf.Clamp01(grass));
        terrainCoverBlock.SetFloat(LitterCoverId, Mathf.Clamp01(litter));
        terrainCoverBlock.SetFloat(BurnAmountId, Mathf.Clamp01(burn));
        terrain.SetSplatMaterialPropertyBlock(terrainCoverBlock);

        currentGrassCover  = Mathf.Clamp01(grass);    // debug: what the shader actually receives
        currentLitterCover = Mathf.Clamp01(litter);
        currentBurnScar    = Mathf.Clamp01(burn);

        PublishDetailCover(currentGrassCover, currentBurnScar);   // same values for the 3D detail grass
    }

    // Map this step's data to 0..1 cover values (normalized by this cube's own data range) plus the burn scar.
    private void UpdateTerrainCoverFromData()
    {
        if (terrainCoverTest) return;   // Inspector sliders win while testing

        float grassMax  = LeafCarbonUnderDataMax;
        float litterMax = LitterDataMax;

        float grass  = (grassMax  > 0f) ? LeafCarbonUnder / grassMax * grassCoverGain   : 0f;
        float litter = (litterMax > 0f) ? Litter          / litterMax * litterCoverGain : 0f;

        // Burn scar: refresh while a fire is active, then let it fade.
        if (timeIdx < scarStartIdx) { scarStartIdx = -1; scarStrength = 0f; }   // time jumped back: clear old scar

        CubeData row = GetDataRow(timeIdx);
        if (row != null)
        {
            float scar = FireScarFromRow(row);
            if (scar > 0f && scar >= CurrentBurnScar())
            {
                scarStrength = scar;
                scarStartIdx = timeIdx;
            }
        }

        ApplyTerrainCover(grass, litter, CurrentBurnScar());
    }

    // Scar strength implied by one data row (0 = no fire). Thresholds follow the agreed severity rules:
    // zone: fire > 0, burn >= 20 big / >= 1 small; aggregate: burn (pctWS_burned) >= 30 big / >= 1 small.
    private float FireScarFromRow(CubeData row)
    {
        bool burning = isAggregate ? row.burn >= 1f : row.fire > 0f;
        if (!burning) return 0f;

        float bigThreshold = isAggregate ? 30f : 20f;
        if (row.burn >= bigThreshold) return bigFireScar;
        if (row.burn >= 1f) return smallFireScar;
        return 0f;
    }

    // Current scar (0..1): full while burning, then fades linearly over scarFadeSteps.
    private float CurrentBurnScar()
    {
        if (scarStartIdx < 0) return 0f;
        float t = (timeIdx - scarStartIdx) / Mathf.Max(scarFadeSteps, 1f);
        return scarStrength * Mathf.Clamp01(1f - t);
    }

     // ----- Fire severity (big / small) -----
    [Header("Burn area (aggregate)")]
    [Range(0f, 1f)] public float minBurnFraction = 0.05f;   // smallest visible burned share of the grid
    public float burnEdgeNoise = 2f;                        // cells of randomness on the patch edge
    protected bool[,] currentBurnMap;                       // burn area of the latest fire (later: scar + trees)
    private int burnMapFromIdx = -1;                        // tree deaths prefer the burn area from this step...
    private int burnMapUntilIdx = -1;                       // ...until this step
    [Header("Fire severity")]
    public float minFireBurn = 1f;             // below this burn value there is no visible fire
    public float zoneBigFireBurn = 20f;        // zone: burn >= this is a big fire
    public float aggregateBigFireBurn = 30f;   // aggregate: burn (pctWS_burned) >= this is a big fire
    public int severityLookaheadSteps = 60;    // how far ahead to scan for the end of this fire

    [Header("Small fire")]
    public GameObject smallFirePrefab;         // Fire_Unlit_Small, burned by the fire grid
    public int smallFirePoolSize = 300;        // flames kept ready (>= burning cells x flames per cell)
    private GameObjectPool smallFirePool;      // second pool, created on the first small fire
    // // Classify the fire starting after fireTimeIdx by the largest burn value while it lasts.
    // public override FireSeverity GetFireSeverity(int fireTimeIdx)
    // {
    //     float maxBurn = 0f;
    //     bool anyFire = false;
    //     for (int i = 1; i <= severityLookaheadSteps; i++)
    //     {
    //         CubeData row = GetDataRow(fireTimeIdx + i);
    //         if (row == null) break;
    //         bool burning = isAggregate ? row.burn >= minFireBurn : row.fire > 0f;
    //         if (!burning) break;                      // this fire has ended
    //         anyFire = true;
    //         maxBurn = Mathf.Max(maxBurn, row.burn);
    //     }

    //     if (!anyFire || maxBurn < minFireBurn) return FireSeverity.None;
    //     float bigThreshold = isAggregate ? aggregateBigFireBurn : zoneBigFireBurn;
    //     return maxBurn >= bigThreshold ? FireSeverity.Big : FireSeverity.Small;
    // }

    // Largest burn value over the fire that starts after fireTimeIdx (scans until the fire ends).
    private float MaxBurnOfFire(int fireTimeIdx, out bool anyFire)
    {
        float maxBurn = 0f;
        anyFire = false;
        for (int i = 1; i <= severityLookaheadSteps; i++)
        {
            CubeData row = GetDataRow(fireTimeIdx + i);
            if (row == null) break;
            bool burning = isAggregate ? row.burn >= minFireBurn : row.fire > 0f;
            if (!burning) break;                      // this fire has ended
            anyFire = true;
            maxBurn = Mathf.Max(maxBurn, row.burn);
        }
        return maxBurn;
    }

    // Classify the fire starting after fireTimeIdx by its largest burn value.
    public override FireSeverity GetFireSeverity(int fireTimeIdx)
    {
        float maxBurn = MaxBurnOfFire(fireTimeIdx, out bool anyFire);
        if (!anyFire || maxBurn < minFireBurn) return FireSeverity.None;
        float bigThreshold = isAggregate ? aggregateBigFireBurn : zoneBigFireBurn;
        return maxBurn >= bigThreshold ? FireSeverity.Big : FireSeverity.Small;
    }

    // Small fire: scatter a few small flames over this cube's terrain for a few seconds.
    // No fire grid, no tree ignition (deaths still follow ind_died), terrain scar comes from the shader.
    // public override void IgniteSmallFire(int fireTimeIdx)
    // {
    //     if (smallFirePrefab == null || terrain == null) return;
    //     if (!terrain.gameObject.activeInHierarchy) return;   // cube hidden
    //     if (Time.time < smallFireEndTime) return;           // already showing one

    //     smallFireEndTime = Time.time + smallFireSeconds;
    //     Vector3 origin = terrain.GetPosition();
    //     Vector3 size = terrain.terrainData.size;

    //     for (int i = 0; i < smallFireCount; i++)
    //     {
    //         Vector3 p = origin + new Vector3(Random.Range(0.15f, 0.85f) * size.x, 0f,
    //                                         Random.Range(0.15f, 0.85f) * size.z);
    //         p.y = terrain.SampleHeight(p) + origin.y;
    //         GameObject flame = Instantiate(smallFirePrefab, p, Quaternion.identity, terrain.transform);
    //         // Fire cell prefabs switch their particles off on enable; ignite them like the fire grid does.
    //         SERI_FireVisualManager visual = flame.GetComponentInChildren<SERI_FireVisualManager>();
    //         if (visual != null) visual.SetIgnitionState();
    //         Destroy(flame, smallFireSeconds);
    //     }
    // }

    // Aggregate: burn pctWS_burned % of the grid as one patch. Zone: whole cube (no mask).
    // Small fire: swap in the small flame pool. Aggregate: burn pctWS_burned % of the grid as one patch.
    // Zone: whole cube (no mask).
    protected override void PrepareFireArea(int fireTimeIdx, bool smallFire)
    {
        // Start this fire's scar at ignition. The data-row check in UpdateTerrainCoverFromData only sees the
        // current step, so with a weekly/monthly time step it can skip the one or two burning days entirely.
        float fireScar = smallFire ? smallFireScar : bigFireScar;
        if (fireScar >= CurrentBurnScar())
        {
            scarStrength = fireScar;
            scarStartIdx = Mathf.Min(fireTimeIdx, timeIdx);   // never ahead of the cube's clock, or the
                                                              // "time jumped back" check would clear it at once
        }

        SERI_FireManager fm = FireManager;
        if (fm == null) return;

        fm.SetFirePool(smallFire ? GetSmallFirePool() : null);   // null = the cube's normal flame pool

        if (!isAggregate)
        {
            currentBurnMap = null;
            fm.SetBurnMask(null);                 // zone cubes burn their whole area
            ApplyBurnMask(null);                  // scar may show anywhere on a zone cube
            return;
        }

        float maxBurn = MaxBurnOfFire(fireTimeIdx, out bool anyFire);
        float fraction = Mathf.Max(minBurnFraction, Mathf.Clamp01(maxBurn / 100f));   // pctWS_burned is a percent
        currentBurnMap = BuildBurnMap(fm.GetGridWidth(), fm.GetGridHeight(), fraction, BurnMapSeed(fireTimeIdx));
        fm.SetBurnMask(currentBurnMap);
        ApplyBurnMask(currentBurnMap);            // scar only where this fire burned
        burnMapFromIdx = fireTimeIdx;                                   // deaths over this fire's span
        burnMapUntilIdx = fireTimeIdx + severityLookaheadSteps;         // prefer trees in the burn area
    }

    // While this fire's deaths land, the ind_died count is unchanged but the trees that die are picked
    // inside the burn area first, so they match the flames and the scar. Zone cubes (no map), steps outside
    // the fire window, or no alive tree inside the area -> the base random pick.
    protected override int PickTreeToKill(List<FirController> aliveTrees)
    {
        if (currentBurnMap == null || terrain == null || timeIdx < burnMapFromIdx || timeIdx > burnMapUntilIdx)
            return base.PickTreeToKill(aliveTrees);

        Vector3 origin = terrain.GetPosition();
        Vector3 size = terrain.terrainData.size;
        int w = currentBurnMap.GetLength(0), h = currentBurnMap.GetLength(1);

        List<int> inside = new List<int>();
        for (int i = 0; i < aliveTrees.Count; i++)
        {
            Vector3 p = aliveTrees[i].transform.position;
            int x = Mathf.FloorToInt((p.x - origin.x) / size.x * w);     // world -> burn map cell
            int y = Mathf.FloorToInt((p.z - origin.z) / size.z * h);
            if (x >= 0 && y >= 0 && x < w && y < h && currentBurnMap[x, y])
                inside.Add(i);
        }

        if (inside.Count > 0)
            return inside[Random.Range(0, inside.Count)];
        return base.PickTreeToKill(aliveTrees);   // nobody alive inside the burn area: any tree
    }

    // Second flame pool holding the small fire prefab, created the first time a small fire burns.
    private GameObjectPool GetSmallFirePool()
    {
        if (smallFirePool == null && smallFirePrefab != null)
        {
            GameObject holder = new GameObject("SmallFirePool");
            holder.transform.SetParent(transform, false);
            smallFirePool = holder.AddComponent<GameObjectPool>();
            smallFirePool.objectPool = holder;              // idle flames wait under this object
            smallFirePool.amountToPool = smallFirePoolSize;
            smallFirePool.Initialize(smallFirePrefab);
        }
        return smallFirePool;   // null (no prefab assigned) -> grid keeps the normal pool
    }

    // Same fire -> same seed, so scrubbing the timeline always shows the same burn area.
    private int BurnMapSeed(int fireTimeIdx)
    {
        unchecked { return patchID * 73856093 ^ fireTimeIdx * 19349663; }
    }

    // One contiguous patch: rank cells by distance from a seeded ignition cell (plus a little seeded noise
    // for a natural edge) and take the closest `fraction` of them.
    private bool[,] BuildBurnMap(int width, int height, float fraction, int seed)
    {
        bool[,] map = new bool[width, height];
        int target = Mathf.Clamp(Mathf.RoundToInt(width * height * fraction), 0, width * height);
        if (target == 0) return map;

        System.Random rng = new System.Random(seed);
        int cx = rng.Next(width), cy = rng.Next(height);

        List<(float key, int x, int y)> cells = new List<(float, int, int)>(width * height);
        for (int x = 0; x < width; x++)
            for (int y = 0; y < height; y++)
            {
                float dist = Mathf.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                cells.Add((dist + (float)rng.NextDouble() * burnEdgeNoise, x, y));
            }
        cells.Sort((a, b) => a.key.CompareTo(b.key));

        for (int i = 0; i < target; i++)
            map[cells[i].x, cells[i].y] = true;
        return map;
    }

    //TEMP test hook: push the Inspector values to the terrain every frame so we can tweak them in play mode.
    void LateUpdate()
    {
        if (terrainCoverTest)
            ApplyTerrainCover(GrassCover, LitterCover, BurnAmount);
    }

     // ----- single-load seam: no second web fetch at StartSimulation -----
    // CC V3 already loads this cube's data once in GameController.FinishStarting (with the correct
    // scenario). Base StartSimulation would fire a SECOND UpdateDataFromWeb; two concurrent loads race
    // and cause the wrong-then-right flash. So here we don't fetch again -- we just grow from the data:
    //   - if the early load already arrived, UpdateVegetationFromData grows it now (simulationOn is set);
    //   - if it's still in flight, that load's own callback grows it when it lands.
    // Either way the cube grows exactly once, correctly.
    // True once StartSimulation has run for this cube. Until then, the early web-load callback must not
    // grow (the cube isn't fully placed yet -> wrong tree positions). After it, late data / scenario
    // changes may grow through the callback as usual.
    private bool ccStartupGrowReady = false;

    protected override void PerformInitialDataLoad(int newTimeIdx)
    {
        // This is the correct startup grow: it runs from StartSimulation, when the cube is fully set up,
        // so tree positions are right. If the data isn't in yet, this is a no-op and the next load
        // callback grows it (ccStartupGrowReady is now set, so GrowFromLoadedData is allowed).
        ccStartupGrowReady = true;
        UpdateVegetationFromData();
    }

    // protected override void GrowFromLoadedData()
    // {
    //     // Suppress the early FinishStarting-load grow (wrong positions); only grow once StartSimulation has
    //     // run. That covers data that arrives after StartSimulation and later scenario-change reloads too.
    //     if (ccStartupGrowReady)
    //         UpdateVegetationFromData();
    // }

    protected override void GrowFromLoadedData()
    {
        if (dataOnlyLoad) return;          // preload: data only, don't grow (same as the base)
        if (!ccStartupGrowReady) return;   // suppress the early FinishStarting-load grow (wrong positions)

        // Mid-play reload (e.g. scenario change) while the stand already exists: keep the trees and let
        // them retarget to the new data, instead of ResetCube + regrow (froze the frame, wiped every tree).
        if (GetAliveTrees().Count > 0)
        {
            RefreshFromDataKeepVegetation();
            return;
        }
        UpdateVegetationFromData();        // empty cube (first grow / side cube) -> full grow
    }

    // Central coast timeline jum: rebuild from the jump target's data, then resync the ind_died cursor
    public override void RebuildVegetationAtTime(int newTimeIdx)
    {
        timeIdx = newTimeIdx;
        base.RebuildVegetationAtTime(newTimeIdx);
        RefreshFromDataKeepVegetation();
    }


    // Streamflow (mapped into StreamHeight) at which the channel is exactly bankfull. Per-cube in the
    // Inspector: a zone stream (e.g. CubeF/Riparian) runs ~10x the aggregate's streamflow, so they need
    // different thresholds. Units follow the data: raw streamflow if FluxScale is 1, x1000 if FluxScale is 1000.
    [Header("CC V3 stream")]
    public float streamBankfullFlow = 60f;

    // CC V3's stream data lives in the `streamflow` field (the V3 API has no Qout column), so read that
    // instead of the base's row.qout — otherwise StreamHeight is always 0 and the stream never moves.
    protected override float StreamflowFromRow(CubeData row) => row.streamflow;

    // CC V3 data is imported RAW (unscaled RHESSys fluxes). The visuals are calibrated for x1000-scaled
    // fluxes (e.g. StreamBankfullFlow = 60 above), so scale the raw fluxes up on ingestion. Keeps the data
    // files authoritative-raw and leaves every downstream threshold unchanged.
    //protected override float FluxScale => 1000f;

    // ----- Stage 3 / flood: stream response seam -----
    // Central Coast data has no snow and drives the stream from raw streamflow. Map the cube's own
    // minimum streamflow -> 0 (empty channel) and the fixed bankfull threshold -> 1 (full channel).
    // Streamflow above the threshold (up to the cube's data max) returns > 1, so the water rises past
    // the bank and floods -- UpdateStream no longer clamps the upper end, so the spline lifts above
    // streamFullHeight. The cube's data max maps to its flood peak.
    protected override float ComputeStreamPos()
    {
        // 0 streamflow -> empty channel (streamZeroHeight); the fixed bankfull threshold -> full channel
        // (streamFullHeight). Above the threshold the value exceeds 1, so the water rises past the bank
        // and floods (UpdateStream no longer clamps the upper end).
        return Mathf.Max(0f, StreamHeight / streamBankfullFlow);   // 0 empty, 1 = bankfull, >1 = flood
    }

    // ----- Stage 3b: fire-death seam -----
    // When a fire hits, queue tree/grass deaths per patch (percent-scaled, maturity-based) instead of
    // the BigCreek single-patch shrub/tree accounting. The per-patch logic still lives in the base
    // class for now (SetCentralCoastVegetationToDieFromFire, inherited as protected); a later stage
    // relocates it into this file.
    protected override void SetVegetationToDieFromFire(int fireTimeIdx)
    {
        // Fixed-N_stems model: deaths come only from ind_died (explicit data), applied by
        // QueuePatchIndDiedDeaths. The fire itself queues no extra carbon-based deaths.
        QueuePatchIndDiedDeathsThrough(fireTimeIdx);
    }

    // ----- Stage 4: per-cube tree-carbon-factor override -----
    // A cube whose carbon needs more than MaxTrees to represent it (saturated riparian cubes) can
    // raise the per-tree carbon factor so fewer, "heavier" trees represent the same carbon. Only set
    // cubeTreeCarbonFactorOverride on such cubes; it stays 0 elsewhere and falls through to BigCreek.
    public override float GetTreeCarbonFactor()
    {
        if (cubeTreeCarbonFactorOverride > 0f)
            return cubeTreeCarbonFactorOverride;
        return base.GetTreeCarbonFactor();
    }

    // ----- Stage 5: fire burns the whole cube -----
    // BigCreek keeps one tree standing even in a total burn; Central Coast lets a full burn clear the
    // cube so a fire that removes all overstory carbon actually leaves no trees.
    protected override int LastBurnableTreeIndex()
    {
        return 0;
    }

    // ----- Stage 5: no trailing burn after the fire stops -----
    // When the cube's fire goes out, kill any tree still burning right away, so the fire leaving the
    // cube and the trees dying happen together instead of the tree burning on for its own duration.
    // protected override void OnFireExtinguished()
    // {
    //     // Iterate a copy of the full fir list (not just alive trees): a tree ignited by fire may
    //     // already be mid-death (dying) or have had its chain disabled by a later SetTreesToBurn, so
    //     // checking only alive + enabled left one or two still burning. Kill anything still dying or
    //     // burning outright so nothing keeps burning after the fire is out.
    //     foreach (FirController fir in new List<FirController>(firs))
    //     {
    //         if (fir == null)
    //             continue;

    //         bool burning = fir.fireNodeChain != null &&
    //                        (fir.fireNodeChain.enabled || fir.fireNodeChain.ToBeDestroyed());
    //         if (fir.IsDying() || burning)
    //             fir.Kill(true);
    //     }
    // }

    protected override void OnFireExtinguished()
    {
        // Central Coast: deaths come only from ind_died. When the fire goes out, finish the trees that
        // ind_died already started killing (IsDying) so they end with the fire; every other tree just has
        // its fire put out. fireNodeChain.enabled is NOT a "burning" signal here -- it is true on every
        // tree prefab by default, so using it killed the whole stand at once.
        foreach (FirController fir in new List<FirController>(firs))
        {
            if (fir == null)
                continue;

            if (fir.IsDying())
            {
                fir.Kill(true);
            }
            else if (fir.fireNodeChain != null && fir.fireNodeChain.ToBeDestroyed())
            {
                fir.fireNodeChain.ClearToBeDestroyed();   // fire out: don't let FirController kill it next tick
            }
        }
    }

    // ----- Stage 5: deterministic initial grass fill -----
    // Central Coast grass is a real carbon layer, so seed it with a deterministic background fill
    // instead of BigCreek's random scatter.
    protected override void GrowInitialGrassLayer()
    {
        GrowGrassPatches(ccBackgroundGrassPatches);
    }

    // ----- Stage 5: load the second patch member -----
    // Each Central Coast cube (zone) is driven by two patch members. patch1 uses this cube's own
    // rows; patch2's overstory carbon comes from the next member (patchID + 1). Load it as well, and
    // hold off growing until both members have arrived so patch2 uses its own carbon from the start.
    protected override void RequestExtraPatchData(int warmingIdx)
    {
        // Zone cubes fetch the real second member (patchID + 1). The aggregate has no second member
        // (patchID -1), so it re-fetches its OWN rows: patch2 (chaparral) then draws from the same
        // aggregate data as patch1 (oak), and the failed patchID+1 (=0) request is avoided.
        int p2PatchId = isAggregate ? patchID : patchID + 1;
        // WebManager.Instance.RequestCubeData(p2PatchId, warmingIdx, this.FinishUpdateDataFromWebP2);
        WebManager.Instance.RequestCubeRows(p2PatchId, warmingIdx, this.FinishUpdateDataFromWebP2);
    }

    protected override bool ReadyToGrowFromData()
    {
        return p2Loaded;
    }

    // ----- Stage 5: patch2 fills tree slots from the far end -----
    // Locations are sorted nearest-stream-first. patch1 (sp0) fills from the near end so oak clusters
    // along the riparian strip; patch2 (sp1+) fills from the far end so the understory species stays
    // on the outer banks.
    protected override bool FillTreeSlotsFromFarEnd(int speciesIdx)
    {
        // patch2 species fill from the far (outer) end; patch1 from the near (stream) end.
          // Keyed off patchSlot so a patch can hold multiple species without breaking placement.
          if (patchSlotBySpecies != null && speciesIdx >= 0 && speciesIdx < patchSlotBySpecies.Length)
              return patchSlotBySpecies[speciesIdx] == 2;
          return speciesIdx > 0;   // Fallback for pre-migration cubes.
    }

    // ----- Stage 5: riparian clustering of tree locations -----
    // Sort the tree locations into groves. If the cube has a stream, grove centers hug the stream line
    // and the sort (anisotropic in NearestClumpDist) runs near-stream -> far-stream, so patch1 (grown
    // first, from the near end) clusters along the banks and patch2 fills outward.
    protected override void ClusterTreeLocations(float offsetX, float offsetZ, float cubeZMin, float cubeZMax)
    {
        const int numClumps = 4;   // number of patch1 groves; tune to taste
        Vector3[] clumpCenters = new Vector3[numClumps];
        for (int c = 0; c < numClumps; c++)
        {
            if (hasStream)
            {
                // Clump centers hug the stream line.
                float sx = Random.Range(streamCenter - streamWidth, streamCenter + streamWidth) + offsetX;
                float sz = Random.Range(cubeZMin, cubeZMax) + offsetZ;
                clumpCenters[c] = new Vector3(sx, 0f, sz);
            }
            else
            {
                clumpCenters[c] = firLocations[Random.Range(0, firLocations.Length)];
            }
        }

        // Sort so locations nearest a clump come first: patch1 (grown first) fills the clumps, patch2 fills the rest.
        System.Array.Sort(firLocations, (a, b) =>
            NearestClumpDist(a, clumpCenters).CompareTo(NearestClumpDist(b, clumpCenters)));
    }

    // ----- Stage 5: initial overstory grown per patch -----
    // patch1 = this cube's member (member 01); patch2 = the second member (member 02). Each grows from
    // its own carbon and area percentage (GrowPatchOverstory), so neither species starves the other.
    protected override void GrowInitialOverstory(float combinedCarbonOver)
    {
        GrowPatchOverstory(patch1, combinedCarbonOver);
        GrowPatchOverstory(patch2, GetOverstoryCarbonP2(timeIdx));
    }

    // ----- Stage 3: per-patch overstory flattened into the cube's flat species list -----
    // Built by PrepareVegetationList() and index-aligned with the base treeList / speciesIdx:
    //   patchSlotBySpecies[idx]   -> which patch (1 or 2) this species belongs to
    //   targetStemsBySpecies[idx] -> initial individuals for this species (N_stems * percentInPatch)
    protected int[] patchSlotBySpecies;
    protected int[] targetStemsBySpecies;

    // Rebuild vegetation.species from the two patches' overstory lists so the base tree-list build
    // (and all speciesIdx-keyed runtime state) is driven by the per-patch community definition.
    protected override void PrepareVegetationList()
    {
        // Not migrated yet: leave the Inspector-assigned list alone (legacy overstorySpecies still works).
        bool hasP1 = patch1 != null && patch1.overstory != null && patch1.overstory.Count > 0;
        bool hasP2 = patch2 != null && patch2.overstory != null && patch2.overstory.Count > 0;
        if (!hasP1 && !hasP2) return;

        var flat  = new List<Species>();
        var slots = new List<int>();
        var stems = new List<int>();

        AppendPatchOverstory(patch1, 1, flat, slots, stems);
        AppendPatchOverstory(patch2, 2, flat, slots, stems);

        vegetation.species   = flat;
        patchSlotBySpecies   = slots.ToArray();
        targetStemsBySpecies = stems.ToArray();
    }

    // ----- Stage 4: per-cube tree budget follows the patch stem counts -----
    // Central Coast follows cube_info N_stems literally, so the pool must hold the sum of both patches'
    // stems (can exceed the global MaxTrees). base.MaxTreesForCube() returns the global cap.
    protected override int MaxTreesForCube()
    {
        int p1 = (patch1 != null) ? patch1.nStems : 0;
        int p2 = (patch2 != null) ? patch2.nStems : 0;
        return Mathf.Max(base.MaxTreesForCube(), p1 + p2);
    }

    // Append one patch's overstory species to the flat list, recording each species' patch slot and
    // its share of the patch's N_stems. Overstory species must be trees (isShrub = false) so their
    // flat index lines up with the base treeList index.
    private void AppendPatchOverstory(PatchDisplayInfo patch, int slot,
                                    List<Species> flat, List<int> slots, List<int> stems)
    {
        if (patch == null || patch.overstory == null) return;
        foreach (Species sp in patch.overstory)
        {
            if (sp == null) continue;
            sp.runtimeSpeciesIdx = flat.Count;
            flat.Add(sp);
            slots.Add(slot);
            stems.Add(Mathf.RoundToInt(patch.nStems * sp.percentInPatch / 100f));
        }
    }

    // ----- Tree height driven by data heightOver (replaces the random 0.66–0.8) -----
    // Each step, set every alive tree's full-grown height to its patch's heightOver (m): patch1 from this
    // cube's row (HeightOverP1), patch2 from the second member (GetHeightOverP2). Height then tracks the data —
    // shrinking after fire and regrowing as heightOver recovers.
    protected override void UpdateOverstoryHeights()
    {
        if (firs == null || patchSlotBySpecies == null) return;
        foreach (FirController fir in firs)
        {
            if (fir == null || !fir.IsAlive()) continue;
            int idx = fir.speciesIdx;
            if (idx < 0 || idx >= patchSlotBySpecies.Length) continue;
            float h;
            float aggMaxH = -1f;   // aggregate: cap height at the species' full configured height; -1 (zone cubes) = no cap
            if (isAggregate)
              {
                // Each species has a base height (oak 10m, chaparral 2.75m); scale them all by the data's
                // average height so the count-weighted mean tracks heightOver (fire shrinks, recovery grows).
                // 3.11 = natural mean of the configured mix: (10 oak x10 + 190 chaparral x2.75) / 200.
                const float AggregateMeanHeightBase = 3.11f;
                float baseH = (vegetation != null && vegetation.species != null && idx < vegetation.species.Count)
                    ? vegetation.species[idx].fullHeightMeters : 0f;
                float avgNow = GetHeightOver(timeIdx, false);   // aggregate's single height (patch1 data)
                // h = (avgNow > 0f) ? baseH * (avgNow / AggregateMeanHeightBase) : baseH;
                 h = baseH;   // no whole-cube shrink on fire; trees only die via ind_died, like a zone
                aggMaxH = baseH;   // data heightOver can exceed the base mean -> cap so trees don't overshoot the cube
              }
            else
            {
                h = GetHeightOver(timeIdx, patchSlotBySpecies[idx] == 2);   // zone cubes: unchanged
            }

            // Central Coast: hand the species' declared display size to the controller so SetFullHeightMeters scales
            // against it instead of the measured mesh (lets art shrink/enlarge a species independent of its model).
            float declaredH = (vegetation != null && vegetation.species != null && idx < vegetation.species.Count)
                ? vegetation.species[idx].displaySizeMeters : 0f;
            fir.SetDeclaredSizeMeters(declaredH);
            
            if (h > 0f)
            {
                if (!isAggregate)
                {
                    GetHeightOverRange(patchSlotBySpecies[idx] == 2, out float hMin, out float hMax);
                    fir.SetFullHeightMeters(h, hMin, hMax);   // clamp per-tree jitter to this patch's height range
                }
                else
                    fir.SetFullHeightMeters(h, 0f, aggMaxH);   // cap at the species' full height
            }
            if (fir.leafDensity != null)
                  fir.leafDensity.SetDensity(GetLeafFraction(timeIdx, patchSlotBySpecies[idx] == 2));
            float rd = GetRootDepth(timeIdx, patchSlotBySpecies[idx] == 2);
            if (rd > 0f) fir.SetRootDepthMeters(rd);
        }
    }
    // ----- Per-patch collider regions (only used when patch1/patch2 are different overstory species) -----
    // Each patch can have several boxes (the stream often splits a patch into pieces). Trees of a patch
    // spawn only inside its boxes, so species never bleed into each other's zone regardless of counts.
    public List<BoxCollider> patch1Regions;
    public List<BoxCollider> patch2Regions;
    public int frontTreesPerPatch = 1;

    protected override Vector3 ResolveTreeLocation(int index, int speciesIdx)
    {
        bool split = patch1 != null && patch2 != null && patch1.overstorySpecies != patch2.overstorySpecies;

        int slot = (patchSlotBySpecies != null && speciesIdx >= 0 && speciesIdx < patchSlotBySpecies.Length)
                    ? patchSlotBySpecies[speciesIdx] : 1;
        PatchDisplayInfo patch = (slot == 2) ? patch2 : patch1;
        float spacing = (patch != null) ? patch.treeMinSpacing : 1f;

        List<BoxCollider> regions = split ? ((slot == 2) ? patch2Regions : patch1Regions) : AllRegions();
        if (regions == null || regions.Count == 0)
            return base.ResolveTreeLocation(index, speciesIdx);

        // Deterministic per-slot (stable across scrubs). Front tree(s) sit on the section; interior trees
        // fill the patch with a per-patch minimum spacing.
        Random.State prev = Random.state;
        Random.InitState(unchecked(patchID * 73856093 ^ index * 19349663 ^ speciesIdx * 83492791));
        Vector3 p = IsFrontTreeSlot(index, speciesIdx) ? FrontFaceInRegions(regions) : RandomPointInRegions(regions, spacing);
        Random.state = prev;
        return p;
    }

    private List<BoxCollider> _allRegions;
    private List<BoxCollider> AllRegions()
    {
        if (_allRegions == null)
        {
            _allRegions = new List<BoxCollider>();
            if (patch1Regions != null) _allRegions.AddRange(patch1Regions);
            if (patch2Regions != null) _allRegions.AddRange(patch2Regions);
        }
        return _allRegions;
    }

    // The front tree(s) per patch: placed on the front (camera-facing) EDGE of one of this patch's boxes,
    // so it reads on the section while still sitting inside the collider region (not forced onto z=0).
    // Reuse BigCreek's front placement: pin the section tree to the cube's cut face (local z = cubeFront,
    // the camera-facing side), taking X from this patch's box so it stays on the correct side of the stream.
    private Vector3 FrontFaceInRegions(List<BoxCollider> regions)
    {
        float total = 0f;
        foreach (BoxCollider r in regions)
            if (r != null) total += Mathf.Abs(r.size.x * r.transform.lossyScale.x);

        BoxCollider b = null;
        float pick = Random.value * total;
        foreach (BoxCollider r in regions)
        {
            if (r == null) continue;
            float w = Mathf.Abs(r.size.x * r.transform.lossyScale.x);
            if (pick <= w) { b = r; break; }
            pick -= w;
        }
        if (b == null) b = regions[0];

        // BigCreek accuracy + collider constraint: aim for the cut face (cubeFront) at a random X across the
        // box, then clamp into the box with ClosestPoint. If the box reaches the cut face the tree lands
        // exactly on the section (roots hang on the cut like BigCreek); otherwise it lands on the box's edge.
        Vector3 c = b.transform.TransformPoint(b.center);
        float halfX = Mathf.Abs(b.size.x * b.transform.lossyScale.x) * 0.5f;
        Vector3 target = new Vector3(c.x + Random.Range(-halfX, halfX), c.y, terrain.GetPosition().z + cubeWidth);
        Vector3 p = b.ClosestPoint(target);      // guaranteed inside/on the collider
        p.y = terrain.SampleHeight(p) + terrain.GetPosition().y;
        return p;
    }

    // Pick a box weighted by its ground footprint (bigger box -> more trees), then a random point inside it
    // (works for rotated/scaled boxes via local space), projected onto the terrain surface.
    // Interior tree point with a minimum spacing to already-placed trees (retries, then gives up so a
      // packed patch can't loop forever).
      private Vector3 RandomPointInRegions(List<BoxCollider> regions, float minSpacing)
      {
        float minSpacingSq = minSpacing * minSpacing;
        Vector3 fallback = WeightedPointInRegions(regions);

        for (int attempt = 0; attempt < 15; attempt++)
        {
            Vector3 p = (attempt == 0) ? fallback : WeightedPointInRegions(regions);
            bool ok = true;
            if (activeFirLocations != null && firLocations != null)
            {
                foreach (int i in activeFirLocations)
                {
                    if (i < 0 || i >= firLocations.Length) continue;
                    if ((firLocations[i] - p).sqrMagnitude < minSpacingSq) { ok = false; break; }
                }
            }
            if (ok) return p;
        }
        return fallback;
      }

      // Weighted-by-footprint box pick, then a random point inside it, projected onto the terrain.
      private Vector3 WeightedPointInRegions(List<BoxCollider> regions)
      {
          float total = 0f;
          foreach (BoxCollider b in regions)
              if (b != null) total += Mathf.Abs(b.size.x * b.transform.lossyScale.x * b.size.z * b.transform.lossyScale.z);

          BoxCollider chosen = null;
          float pick = Random.value * total;
          foreach (BoxCollider b in regions)
          {
              if (b == null) continue;
              float area = Mathf.Abs(b.size.x * b.transform.lossyScale.x * b.size.z * b.transform.lossyScale.z);
              if (pick <= area) { chosen = b; break; }
              pick -= area;
          }
          if (chosen == null) chosen = regions[0];

          Vector3 local = chosen.center + new Vector3(
              (Random.value - 0.5f) * chosen.size.x, 0f, (Random.value - 0.5f) * chosen.size.z);
          Vector3 p = chosen.transform.TransformPoint(local);
          p.y = terrain.SampleHeight(p) + terrain.GetPosition().y;
          return p;
      }

    // CC V3 places trees via collider regions (see ResolveTreeLocation), not the base
    // stream/padding math, which does not fit a small (10 m) cube. Allocate the arrays and
    // pre-seed every slot with an in-region point so the same-species fallback also lands on terrain.
    protected override void CreateTreeLocations()
    {
    firLocations = new Vector3[MaxTreesForCube()];
    activeFirLocations = new List<int>();

    List<BoxCollider> all = new List<BoxCollider>();
    if (patch1Regions != null) all.AddRange(patch1Regions);
    if (patch2Regions != null) all.AddRange(patch2Regions);

    if (all.Count > 0)
        for (int i = 0; i < firLocations.Length; i++)
            firLocations[i] = RandomPointInRegions(all, patch1 != null ? patch1.treeMinSpacing : 1f);
    firs = new List<FirController>();
    }

    // Small 10 m zone cubes need a smaller edge padding; the CC aggregate cube keeps the full value.
    protected override float CubePadding => isAggregate ? settings.CubeTreePadding : settings.CubeTreePaddingSmall;

    // One section (front) tree per PATCH (not per species): count the trees already alive in THIS species'
    // patch, across all of that patch's species, so only the first tree grown in the patch sits on the
    // section and grows roots. (Both patches still get their own section tree.)
    protected override bool IsFrontTreeSlot(int index, int speciesIdx)
    {
        if (patchSlotBySpecies == null || speciesIdx < 0 || speciesIdx >= patchSlotBySpecies.Length)
            return GetAliveTrees(speciesIdx).Count < frontTreesPerPatch;   // fallback: per-species

        int slot = patchSlotBySpecies[speciesIdx];
        int aliveInPatch = 0;
        for (int s = 0; s < patchSlotBySpecies.Length; s++)
            if (patchSlotBySpecies[s] == slot)
                aliveInPatch += GetAliveTrees(s).Count;

        return aliveInPatch < frontTreesPerPatch;   // frontTreesPerPatch now counts per patch
    }

    // ----- per-patch ET seam -----
    // patch1 species (sp0) use the primary member's transpiration; patch2 species (sp1) use the second
    // member's, so each patch's ET vapor reflects its own transpiration instead of both using patch1's.
    protected override float GetFirTranspiration(FirController fir, float cubeTrans)
    {
        if (fir == null || fir.speciesIdx == 0) return cubeTrans;   // patch1 -> primary member (TransOver)
        float p2 = GetTransOverP2(timeIdx);
        return p2 > 0f ? p2 : cubeTrans;                            // patch2 -> its own member (fall back if no P2 data)
    }

}
