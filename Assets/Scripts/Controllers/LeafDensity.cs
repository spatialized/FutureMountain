using UnityEngine;

public class LeafDensity : MonoBehaviour
{
    public Renderer[] leafRenderers;              // Leaf renderer(s) driven by leaf carbon (can span growth-stage models)
    public string cutoffProperty = "_Cutoff";     // Your custom shader's alpha-clip property
    public float cutoffAtFull  = 0.1f;            // Cutoff at FULL leaf carbon (dense)
    public float cutoffAtEmpty = 0.7f;            // Cutoff at ZERO leaf carbon (sparse)

    private int propId;
    private MaterialPropertyBlock mpb;
    private TreeGrowDriver[] drivers;             // per leaf renderer; null = no driver on that model

    /// f in [0,1]: 1 = full leaf carbon (dense), 0 = empty (sparse).
    public void SetDensity(float f)
    {
        if (leafRenderers == null || leafRenderers.Length == 0) return;
        if (propId == 0) propId = Shader.PropertyToID(cutoffProperty);
        float cutoff = Mathf.Lerp(cutoffAtEmpty, cutoffAtFull, Mathf.Clamp01(f));

        // Each growth-stage model has its own TreeGrowDriver; find it once per renderer
        if (drivers == null)
        {
            drivers = new TreeGrowDriver[leafRenderers.Length];
            for (int i = 0; i < leafRenderers.Length; i++)
                drivers[i] = leafRenderers[i] != null ? leafRenderers[i].GetComponentInParent<TreeGrowDriver>(true) : null;
        }

        for (int i = 0; i < leafRenderers.Length; i++)
        {
            Renderer r = leafRenderers[i];
            if (r == null) continue;

            // With a TreeGrowDriver: let it put the cutoff into a shared material (keeps the SRP Batcher)
            if (drivers[i] != null && cutoffProperty == "_Cutoff" && Application.isPlaying)
            {
                drivers[i].SetCutoff(r, cutoff);
                continue;
            }

            // Without a driver (old prefabs): original property-block behaviour
            if (mpb == null) mpb = new MaterialPropertyBlock();
            r.GetPropertyBlock(mpb);
            mpb.SetFloat(propId, cutoff);
            r.SetPropertyBlock(mpb);
        }
    }
}
