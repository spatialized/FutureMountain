using System.Collections;
using System.Collections.Generic;
using UnityEngine.Assertions;
using UnityEngine;
using System;

/// <summary>
/// Fir controller.
/// </summary>
public class FirController : TreeController
{
    /* General */
    public bool destroyed = false;
    /* Death animation (Central Coast) — off by default so BigCreek firs keep their original behaviour */
    public bool enableFallAnimation = false;
    private Quaternion deathStartRotation;
    private Vector3 fallAxis = Vector3.right;

    /* Position */
    private float treeYOffset;
    private float aggregateTreeYOffset;
    private bool initialized = false;
    public int locationID = -1;
    public int speciesIdx = 0;      // Index into CubeController.treeList; identifies which patch grew this tree
    public LeafDensity leafDensity;   // CC-only; null for BigCreek prefabs -> no-op

    /* Layers */                                                                  // -- TO DO
    private bool showETLayer = true;                 
    private bool showRootsLayer = true;                  
    private bool showSoilsLayer = true;                  
    private bool showStory2Layer = true;                 
    private bool showStory1Layer = true;                 

    /* Graphics */
    ParticleSystem.MainModule mainModule;                                         // Main module
    ParticleSystem.EmissionModule emissionModule;                                 // Emission module
    //CC-only: TreeET CC enables theses; BigCreek does not use them. ApplyWind is a no-op there.
    ParticleSystem.NoiseModule noiseModule;
    ParticleSystem.ForceOverLifetimeModule forceOverLifetimeModule;
    /* Central Coast ET wind response — tune to taste. Unused on BigCreek (Noise disabled). */
    // private const float WindNoiseFactor = 0.5f;   // windSpeed -> Noise.strength
    // private const float MaxNoiseStrength = 2f;     // cap so strong wind doesn't shred the plume
    // private const float WindForceFactor = 0.3f;    // windSpeed -> horizontal drift force

    /* Physics */
    private Rigidbody rigidBody;

    /// <summary>
    /// Initializes the fir.
    /// </summary>
    /// <param name="cubeTerrain">Cube terrain.</param>
    /// <param name="isAggregate">If set to <c>true</c>, parent cube is aggregate.</param>
    /// <param name="newIsFrontTree">Front tree flag</param>
    /// <param name="newTreeCarbonFactor"></param>
    /// <param name="newRootsCarbonFactor"></param>
    /// <param name="newCubeNECorner"></param>
    /// <param name="newCubeSWCorner"></param>
    public void InitializeFir(Terrain cubeTerrain, bool isAggregate, bool newIsFrontTree, float newTreeCarbonFactor, float newRootsCarbonFactor, Vector3 newCubeNECorner, Vector3 newCubeSWCorner)
    {
        // Central Coast aggregate only: initially planted trees start at >= 80% of their full size.
        // BigCreek also has an aggregate cube, so gate on the CC profile to leave it unchanged.
        bool ccAggregate = isAggregate && settings != null && settings.apiProfile == ScenarioApiProfile.CentralCoastV3;
        minStartGrowthFraction = ccAggregate ? 0.8f : 0f;
        /* Initialize Objects */
        treeCarbonFactor = newTreeCarbonFactor;
        rootsCarbonFactor = newRootsCarbonFactor;

        cubeNECorner = newCubeNECorner;
        cubeSWCorner = newCubeSWCorner;

        treeYOffset = settings.TreeHeightOffset;
        isFrontTree = newIsFrontTree;
        leafDensity = GetComponentInChildren<LeafDensity>(true); // CC oak leaf prefab carries it; BigCreek doesn't -> null (no-op)
        rootClipReveal = GetComponentInChildren<RootClipReveal>(true);   // CC root prefab carries it; BigCreek null

        /* Initialize particle system */
        GameObject evapTrans = transform.Find("EvapTrans").gameObject;
        etParticles = evapTrans.GetComponent<ParticleSystem>();

        showParticles = true;
        particlesEnabled = false;

        mainModule = etParticles.main;
        emissionModule = etParticles.emission;
        noiseModule = etParticles.noise;                  // CC wind turbulence
        forceOverLifetimeModule = etParticles.forceOverLifetime;      // CC wind drift

        if (!showParticles)
        {
            etParticles.Stop();
            emissionModule.rateOverTime = 0;
            particlesEnabled = false;
        }

        /* Create Rigidbody */
        //rigidBody = gameObject.GetComponent<Rigidbody>();
        //Assert.IsNotNull(rigidBody);
        //rigidBody.isKinematic = true;

        // /* Position at terrain height */
        // var xPos = transform.localPosition.x;
        // var yPos = cubeTerrain.SampleHeight(transform.position) + settings.TreeHeightOffset;
        // if (isAggregate)
        //     yPos = cubeTerrain.SampleHeight(transform.position) + settings.TreeHeightOffset - 1f;       // -- TEMP.
        // var zPos = transform.localPosition.z;

        // transform.localPosition = new Vector3(xPos, yPos, zPos);
        /* Position at terrain height */
        if (settings != null && settings.apiProfile == ScenarioApiProfile.CentralCoastV3)
        {
            // CC: snap in world space. Terrain ignores its parents' scale, so a local-space offset
            // (and the fixed TreeHeightOffset) drifts on scaled cubes and reshaped terrain.
            Vector3 p = transform.position;
            p.y = cubeTerrain.SampleHeight(p) + cubeTerrain.GetPosition().y;
            transform.position = p;
        }
        else
        {
            var xPos = transform.localPosition.x;
            var yPos = cubeTerrain.SampleHeight(transform.position) + settings.TreeHeightOffset;
            if (isAggregate)
                yPos = cubeTerrain.SampleHeight(transform.position) + settings.TreeHeightOffset - 1f;       // --TEMP.
            var zPos = transform.localPosition.z;

            transform.localPosition = new Vector3(xPos, yPos, zPos);
        }

        //gameObject.SetActive(false);
        dying = false;
        alive = false;
        initialized = true;
    }

    /// <summary>
    /// Update simulation state
    /// </summary>
    /// <param name="curTime">Current time.</param>
    /// <param name="curTimeStep">Current time step.</param>
    /// <param name="newTranspiration">New transpiration.</param>
    /// <param name="newLeafCarbon">New leaf carbon.</param>
    /// <param name="newStemCarbon">New stem carbon.</param>
    public void UpdateSimulation(int curTime, int curTimeStep, float newTranspiration, float newLeafCarbon, float newStemCarbon, float newRootCarbon)
    {
        if (!destroyed)
        {
            if (fireNodeChain && fireNodeChain.ToBeDestroyed())
            {
                if (debugTree)
                    Debug.Log(name + ".UpdateSimulation()... Fire node chain triggered fir to be destroyed at time:" + Time.time);

                Kill(true);
                fireNodeChain.ClearToBeDestroyed();
                return;
            }

            timeStep = curTimeStep;
            leafCarbon = newLeafCarbon;
            stemCarbon = newLeafCarbon;
            transpiration = newTranspiration;                   // -- Randomize between trees?

            //if (leafCarbon < maxLeafCarbon)                   // -- Unused
            //    alphaCutoff = 1f - MathUtil.MapValue(leafCarbon, 0f, maxLeafCarbon, 0f, 0.6f);
            //else
            //    alphaCutoff = 0.1f;

           //if (particlesEnabled)
                SetEmissionRate(ComputeEmissionRate(transpiration));

            if (showParticles && !particlesEnabled)           // Set particle system emission rate from transpiration amount
            {
                SetEmissionRate(ComputeEmissionRate(transpiration));
                etParticles.Play();
                particlesEnabled = true;
            }

            if (!showParticles && particlesEnabled)           // Stop particle system
            {
                etParticles.Stop();
                SetEmissionRate(0);
                particlesEnabled = false;
            }

            if (alive)                                        // If fir is alive, update growth
                UpdateGrowth();
            else if (dying)
                UpdateDeath();
        }
    }
    // Central Coast: drive ET vapor tubulence and drft from the cubes' wind speed and direction data.
    public void ApplyWindEffects(float windSpeed, float windDirection)
    {
          if (etParticles == null || !noiseModule.enabled) return;
          if (settings == null || settings.effectManager == null) return;
          var et = settings.effectManager.et;
          float strength = Mathf.Min(et.windNoiseFactor * Mathf.Abs(windSpeed), et.maxWindNoiseStrength);
          noiseModule.strength = strength;

        // Wind -> drift. World space (trees have random Y rotation at spawn).
        if (forceOverLifetimeModule.enabled)
        {
            forceOverLifetimeModule.space = ParticleSystemSimulationSpace.World;
            float rad = windDirection * Mathf.Deg2Rad;
            float f = windSpeed * et.windForceFactor;
            forceOverLifetimeModule.x = Mathf.Sin(rad) * f;
            forceOverLifetimeModule.z = Mathf.Cos(rad) * f;
        }
    }

    // Map transpiration -> emission rate. CC scales by the EffectManager factor (tunable); BigCreek keeps its
    // original per-controller particleEmissionFactor, so it is unaffected.
    private float ComputeEmissionRate(float trans)
    {
        if (settings == null || settings.effectManager == null)
            return trans * particleEmissionFactor;                    // BigCreek: unchanged
        return trans * settings.effectManager.et.treeEmissionFactor;  // CC: Path A, tunable
    }


    public void UpdateETSimulationSpeed(float newSpeed)
    {
        if (!initialized || destroyed || etParticles == null)
            return;

        ParticleSystem.MainModule main = etParticles.main;
        main.simulationSpeed = newSpeed;
    }

    /// <summary>
    /// Gets the vegetation amount for this tree.
    /// </summary>
    /// <returns>The vegetation amount.</returns>
    public float GetRootsCarbon()
    {
        float rootsAmount = 0f;

        if (!alive)
            return 0f;
        if (dying)
            return 0f;
        else
        {
            rootsAmount = rootsHeightScale * GetFullRootsDepth() * rootsCarbonFactor;
        }

        return rootsAmount;
    }

    /// <summary>
    /// Get emission module rate over time value
    /// </summary>
    /// <returns></returns>
    public float GetTranspirationVisualized()
    {
        float transAmount = 0f;

        if (!alive)
            return 0f;
        if (dying)
            return 0f;
        else
        {
            transAmount = emissionModule.rateOverTime.constant;
        }

        return transAmount;

    }

    /// <summary>
    /// Updates tree growth.
    /// </summary>
    protected void UpdateGrowth()
    {
        GrowTree();
        if (isFrontTree)
            GrowRoots();
            
    }

    /// <summary>
    /// Updates dying animation.              // -- Need to update so tree falls to ground
    /// </summary>
    protected void UpdateDeath()
    {
        float dist = (Time.time - deathStartTime) * settings.TreeDeathSpeed;

        // if (dist < 1.0f)
        // {
        //     // -- TO DO: FALL TO GROUND, ETC
        // }
        if (dist < 1.0f)
        {
            if (enableFallAnimation)
            {
                // Topple from upright to flat. t*t eases in, so the trunk hangs then accelerates like a real fall.
                float t = Mathf.Clamp01(dist);
                float angle = Mathf.Lerp(0f, 90f, t * t);
                transform.localRotation = deathStartRotation * Quaternion.AngleAxis(angle, fallAxis);
            }
        }
        else
        {
            //dead = true;
            SetTreeToDead(true);
        }
    }

    /// <summary>
    /// Finishes the death process.
    /// </summary>
    public void SetTreeToDead(bool turnToLitter)
    {
        SetTreeScale(0f, 0f, false);
        if (enableFallAnimation)
              transform.localRotation = deathStartRotation;   // Reset before the litter log is spawned at this transform
        SetRootsScale(0f, 0f, false);

        HideDeadTreeObjects();
        HideLODGroups();
        HideRootsObjects();
        dying = false;
        alive = false;

        if (turnToLitter)
            TurnToLitter();

        SetDestroy(true);
    }

    /// <summary>
    /// Kill tree.
    /// </summary>
    public void Kill(bool immediate)
    {
        //Debug.Log(name + ".Kill()... alive? " + alive + " immediate:" + immediate);
        if (IsAlive())
        {
            StopParticles();

            if (immediate)
            {
                //alive = false;
                //dying = false;

                //SetTreeScale(0f, 0f, false);
                //SetRootsScale(0f, 0f, false);

                //HideLODGroups();
                //HideRootsObjects();

                //Debug.Log(transform.parent.transform.parent.transform.name + ".Kill()... Killed Tree immediately, setting to destroy.. ");
                ////activeFirLocations.Remove(fir.locationID);

                //SetDestroy(true);                                       // Destroy fir object

                SetTreeToDead(false);

                return;
            }
            else
            {
                alive = false;
                dying = true;

                deathStartTime = Time.time;

                // Remember the upright pose and pick a random horizontal axis to topple around.
                  deathStartRotation = transform.localRotation;
                  float fallAngle = UnityEngine.Random.Range(0f, 360f) * Mathf.Deg2Rad;
                  fallAxis = new Vector3(Mathf.Cos(fallAngle), 0f, Mathf.Sin(fallAngle));

                // Capture the live size before the swap: if the dead model ends up larger than the tree
                // it replaces, a "dead tree" appears to pop up in what looked like empty ground.
                float liveHeight = GetTreeActualHeight();

                SetDeadPrefab();

                if (debugTree)
                    Debug.Log($"[TREEDEATH] {name} liveHeight:{liveHeight:F2} deadHeightAfter:{GetTreeActualHeight():F2} " +
                              $"localScale:{transform.localScale.y:F2} heightScale:{treeHeightScale:F2}");

                if (debugTree && debugDetailed)
                    Debug.Log(transform.parent.transform.parent.transform.name + "... " + transform.name + ".Kill() over time... immediate? "+ immediate);
            }
        }
        else
        {
            SetTreeToDead(false);

            //if (IsDying())
            //{
            //    SetTreeToDead(false);
            //}
            //else
            //{
            //    Debug.Log(name + ".Kill()... will set to destroy");
            //    SetDestroy(true);
            //}
        }
    }

    /// <summary>
    /// Adds fallen tree log at tree location.     -- TO DO
    /// </summary>
    private void TurnToLitter()
    {
        if (debugTree && debugDetailed) 
            Debug.Log(name + ".TurnToLitter()...");

        float y = UnityEngine.Random.Range(0f, 360f);                       // Choose rotation to avoid falling out of cube (0f faces East)

        if (Vector3.Distance(transform.position, cubeNECorner) < treefallPadding)
        {
            y = UnityEngine.Random.Range(90f, 180f);
        }
        else if (Vector3.Distance(transform.position, cubeSWCorner) < treefallPadding)
        {
            y = UnityEngine.Random.Range(270f, 360f);
        }
        else if (transform.position.x < cubeNECorner.x + treefallPadding)           // Close to N edge
        {
            y = UnityEngine.Random.Range(180f, 360f);
        }
        else if(transform.position.z > cubeNECorner.z - treefallPadding)            // Close to S edge
        {
            y = UnityEngine.Random.Range(90f, 270f);
        }
        else if (transform.position.x > cubeSWCorner.x - treefallPadding)           // Close to E edge
        {
            y = UnityEngine.Random.Range(0f, 180f);
        }
        else if (transform.position.z < cubeSWCorner.z + treefallPadding)           // Close to W edge
        {
            y = UnityEngine.Random.Range(270f, 450f);
        }

        Quaternion newRotation = Quaternion.Euler(90f, y, 0f);
        GameObject newDeadTree = Instantiate(deadTreePrefab, transform.position, newRotation, transform.parent.transform);
        newDeadTree.transform.localRotation = newRotation;

        float heightScale = GetTreeActualHeight() / deadTreePrefabHeight;
        float widthScale = GetTreeActualWidth() / deadTreePrefabWidth;
        // NaN/Infinity guard: a ~0 dead-prefab height/width (unmeasured prefab) makes the ratio NaN/Inf,
        // which assigns { NaN } to localScale and spams errors. Fall back to the prefab's natural scale.
        if (float.IsNaN(heightScale) || float.IsInfinity(heightScale)) heightScale = 1f;
        if (float.IsNaN(widthScale)  || float.IsInfinity(widthScale))  widthScale  = 1f;
          

        // Diagnostic + safety net for the giant "DeadTreeLog" flash: a live/dead prefab height
        // mismatch (or a ~0 dead prefab height) makes this ratio explode. Log the inputs and clamp
        // so the litter log can't fill the screen. Healthy trees stay well under the cap.
        const float maxLitterScale = 12f;
        if (heightScale > maxLitterScale || widthScale > maxLitterScale)
        {
            Debug.LogWarning(name + ".TurnToLitter()... oversized litter scale clamped (giant-tree guard). " +
                "actualHeight:" + GetTreeActualHeight() + " deadTreePrefabHeight:" + deadTreePrefabHeight +
                " actualWidth:" + GetTreeActualWidth() + " deadTreePrefabWidth:" + deadTreePrefabWidth +
                " heightScale:" + heightScale + " widthScale:" + widthScale);
            heightScale = Mathf.Min(heightScale, maxLitterScale);
            widthScale = Mathf.Min(widthScale, maxLitterScale);
        }

        newDeadTree.transform.localScale = new Vector3(widthScale, heightScale, widthScale);
        newDeadTree.transform.localScale *= 0.75f;

        newDeadTree.name = "DeadTreeLog";
        newDeadTree.tag = "Litter";

        //rigidBody.isKinematic = false;
        //Vector3 torque = Vector3.right * 1.9f;
        //rigidBody.AddTorque(torque, ForceMode.Impulse);
    }

    /// <summary>
    /// Sets the destroy flag.
    /// </summary>
    /// <param name="newState">If set to <c>true</c> new state.</param>
    private void SetDestroy(bool newState)
    {
        //Debug.Log(name+ ".SetDestroy()... "+newState+" gameObject.transform.childCount:" + gameObject.transform.childCount);
        destroyed = newState;
    }
}
