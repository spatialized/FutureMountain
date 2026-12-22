using UnityEngine;

// CC-only: drives the baked growth shaders (_Grow) on every renderer of one tree size-stage prefab.
// Only prefabs that carry this component are affected; BigCreek prefabs don't have it.
// Uses a MaterialPropertyBlock while the tree is still growing; full-grown trees clear it so they
// stay in the SRP Batcher (the materials' own _Grow default must be 1).
[DisallowMultipleComponent]
public class TreeGrowDriver : MonoBehaviour
{
    private static readonly int GrowId = Shader.PropertyToID("_Grow");

    [Tooltip("Height (m) of a mature tree of this species; at or above it the tree counts as fully grown.")]
    public float matureHeightMeters = 10f;

    [Tooltip("x = current height / mature height (0..1), y = _Grow. Keep y(0) > 0 or a young tree is invisible.")]
    public AnimationCurve growByHeight = new AnimationCurve(new Keyframe(0f, 0.35f), new Keyframe(0.6f, 1f));

    [Tooltip("On: full-grown trees drop the MaterialPropertyBlock (back to the SRP Batcher). " +
             "Turn OFF when another component also writes this prefab's block (e.g. LeafDensity's _Cutoff), " +
             "or clearing would wipe its values; _Grow is then set to 1 instead.")]
    public bool clearBlockWhenFullGrown = true;

    [Header("Editor preview")]
    public bool previewInEditor = false;
    [Range(0f, 1f)] public float previewGrow = 1f;

    [Header("Debug (read only, Play mode)")]
    [SerializeField] private float currentHeightMeters;
    [SerializeField] private float currentGrow = 1f;

    private Renderer[] renderers;
    private MaterialPropertyBlock block;
    private float lastGrow = -1f;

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
        if (Mathf.Approximately(grow, lastGrow)) return;   // nothing changed, skip the GPU upload
        lastGrow = grow;

        if (renderers == null) renderers = GetComponentsInChildren<Renderer>(true);
        if (block == null) block = new MaterialPropertyBlock();

        // Material default _Grow is 1, so full trees need no override (unless the block is shared)
        bool fullGrown = grow >= 0.999f && clearBlockWhenFullGrown;
        foreach (Renderer r in renderers)
        {
            if (r == null) continue;
            if (fullGrown)
            {
                r.SetPropertyBlock(null);   // back to the SRP Batcher, same cost as before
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
        {
            lastGrow = -1f;
            SetGrow(previewGrow);
        }
        else if (!Application.isPlaying)
        {
            lastGrow = -1f;
            SetGrow(1f);
        }
    }
}
