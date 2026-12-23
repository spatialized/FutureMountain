using UnityEngine;
using System.Collections.Generic;

// CC-only: drives the baked growth shaders (_Grow) on every renderer of one tree size-stage prefab.
// Only prefabs that carry this component are affected; BigCreek prefabs don't have it.
//
// Why materials and not a MaterialPropertyBlock: a renderer with a property block is kicked out of the
// SRP Batcher (one slow draw call per renderer). The SRP Batcher only needs the same SHADER, not the same
// material, so in Play mode we swap in shared material variants instead: _Grow is rounded to growSteps
// steps and every tree at the same step shares one material. LeafDensity's _Cutoff goes through here too
// (SetCutoff), so both values end up in the same variant instead of overwriting each other.
[DisallowMultipleComponent]
public class TreeGrowDriver : MonoBehaviour
{
    private static readonly int GrowId = Shader.PropertyToID("_Grow");
    private static readonly int CutoffId =Shader.PropertyToID("_Cutoff");
    private const float CutoffStepSize = 0.02f;

    [Tooltip("Height (m) of a mature tree of this species; at or above it the tree counts as fully grown.")]
    public float matureHeightMeters = 10f;

    [Tooltip("x = current height / mature height (0..1), y = _Grow. Keep y(0) > 0 or a young tree is invisible.")]
    public AnimationCurve growByHeight = new AnimationCurve(new Keyframe(0f, 0.3f), new Keyframe(1f, 1f));

    [Tooltip("Number of _Grow steps. Trees at the same step share one material. Raise it if growth looks steppy.")]
    [Range(8,128)] public int growSteps = 32;

    // [Tooltip("On: full-grown trees drop the MaterialPropertyBlock (back to the SRP Batcher). " +
    //          "Turn OFF when another component also writes this prefab's block (e.g. LeafDensity's _Cutoff), " +
    //          "or clearing would wipe its values; _Grow is then set to 1 instead.")]
    // public bool clearBlockWhenFullGrown = true;

    [Header("Editor preview")]
    public bool previewInEditor = false;
    [Range(0f, 1f)] public float previewGrow = 1f;

    [Header("Debug (read only, Play mode)")]
    [SerializeField] private float currentHeightMeters;
    [SerializeField] private float currentGrow = 1f;

    private Renderer[] renderers;
    private Material[][] originalMaterials; //the prefab's own materials, per renderer
    private Material[][] appliedMaterials; //what's currently assigned, per renderer (reused arrays)
    private int[] cutoffSteps; // per renderer, -1 = no cutoff override
    private int growStep =-1; //current step; growSteps = fully grown
    // private MaterialPropertyBlock block;
    // private float lastGrow = -1f;

    // Called by TreeController with the tree's real height in metres
    public void SetHeightMeters(float meters)
    {
        currentHeightMeters = meters;
        float fraction = matureHeightMeters > 0f ? meters / matureHeightMeters : 1f;
        SetGrow(growByHeight.Evaluate(Mathf.Clamp01(fraction)));
    }

    public void SetGrow(float grow)
    {
        grow = Mathf.Clamp01(grow);
        currentGrow = grow;
    
        if (!Application.isPlaying)
        {
            PreviewWithBlock(grow); //Edit mode: never touch the prefab's materials
            return;
        }

        Init();
        int step =Mathf.Clamp(Mathf.RoundToInt(grow * growSteps), 0, growSteps);
        if (step == growStep) return;                      // same step, nothing to do
        growStep = step;

        for (int i = 0; i < renderers.Length; i++)
            ApplyRenderer(i);
    }

    // Called by LeafDensity: per-renderer alpha cutoff, combined with _Grow in the same shared variant
    public void SetCutoff(Renderer r, float cutoff)
    {
        if (!Application.isPlaying) return;
        Init();

        int i = System.Array.IndexOf(renderers, r);
        if (i < 0) return;                                 // not one of this tree's renderers

        int step = Mathf.RoundToInt(cutoff / CutoffStepSize);
        if (cutoffSteps[i] == step) return;
        cutoffSteps[i] = step;
        ApplyRenderer(i);
    }

    private void Init()
    {
        if (renderers != null) return;

        renderers = GetComponentsInChildren<Renderer>(true);
        originalMaterials = new Material[renderers.Length][];
        appliedMaterials = new Material[renderers.Length][];
        cutoffSteps = new int[renderers.Length];
        for (int i = 0; i < renderers.Length; i++)
        {
            originalMaterials[i] = renderers[i] != null ? renderers[i].sharedMaterials : new Material[0];
            appliedMaterials[i] = (Material[])originalMaterials[i].Clone();
            cutoffSteps[i] = -1;
        }
        growStep = growSteps;                              // prefab materials = fully grown
    }

    private void ApplyRenderer(int i)
    {
        Renderer r = renderers[i];
        if (r == null) return;

        Material[] original = originalMaterials[i];
        Material[] applied = appliedMaterials[i];
        bool changed = false;
        for (int s = 0; s < original.Length; s++)
        {
            Material m = GetVariant(original[s], growStep < growSteps ? growStep : -1, cutoffSteps[i]);
            if (m != applied[s])
            {
                applied[s] = m;
                changed = true;
            }
        }
        if (changed)
            r.sharedMaterials = applied;                   // only when a step actually changed
    }

    // ---------- Shared variant cache (all trees, all species) ----------

    private static readonly Dictionary<(Material, int, int, int), Material> variants =
        new Dictionary<(Material, int, int, int), Material>();

    // Clear on entering Play mode (static fields can survive when domain reload is disabled)
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetCache() { variants.Clear(); }

    // growStep -1 = full grown (no _Grow override), cutoffStep -1 = no _Cutoff override
    private Material GetVariant(Material baseMat, int step, int cutoffStep)
    {
        if (baseMat == null) return null;

        bool useGrow = step >= 0 && baseMat.HasProperty(GrowId);
        bool useCutoff = cutoffStep >= 0 && baseMat.HasProperty(CutoffId);
        if (!useGrow && !useCutoff) return baseMat;        // back to the prefab's own material

        var key = (baseMat, useGrow ? step : -1, useGrow ? growSteps : 0, useCutoff ? cutoffStep : -1);
        Material m;
        if (variants.TryGetValue(key, out m) && m != null) return m;

        m = new Material(baseMat);
        m.name = baseMat.name + (useGrow ? "_g" + step : "") + (useCutoff ? "_c" + cutoffStep : "");
        m.hideFlags = HideFlags.DontSave;                  // runtime-only, never written to assets
        if (useGrow) m.SetFloat(GrowId, step / (float)growSteps);
        if (useCutoff) m.SetFloat(CutoffId, cutoffStep * CutoffStepSize);
        variants[key] = m;
        return m;
    }

    // ---------- Edit-mode preview (property block, never saved) ----------

    private void PreviewWithBlock(float grow)
    {
        MaterialPropertyBlock block = new MaterialPropertyBlock();
        foreach (Renderer r in GetComponentsInChildren<Renderer>(true))
        {
            if (r == null) continue;
            if (grow >= 0.999f)
            {
                r.SetPropertyBlock(null);
                continue;
            }
            r.GetPropertyBlock(block);
            block.SetFloat(GrowId, grow);
            r.SetPropertyBlock(block);
        }
    }

    // Drag previewGrow in the Inspector to see every LOD grow together.
    // In edit mode, unticking the preview resets the tree to full grown.
    private void OnValidate()
    {
        if (previewInEditor)
            SetGrow(previewGrow);
        else if (!Application.isPlaying)
            SetGrow(1f);
    }
    
}
