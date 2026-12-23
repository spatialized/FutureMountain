using UnityEngine;
using UnityEngine.Assertions;
using System;
using System.Collections.Generic;
using System.Collections;
using System.IO;
using UnityEngine.UI;
using static CubeController;
using Assets.Scripts.Models;
using Newtonsoft.Json;
using TMPro;

/// <summary>Top-level play modes chosen on the mode-select menu.</summary>
public enum GameMode { FreePlay, Quest }

/// <summary>
/// Game controller.
/// </summary>
public class GameController : MonoBehaviour
{
    #region Debug

    /* Debugging */
    //private bool debugGame = false;                 // Debug messages on / off
    //private bool debugModel = false;                // Debug model (graph) display
    private bool debugFire = false;                 // Debug fire
    //private bool debugWeb = false;                  // Debug web

    //private bool debugDetailed = false;             // Detailed debugging
    private bool debugFrame = false;                // Frame-by-frame debugging
    private bool debugMessages = false;             // Debug messages on / off

    private int lastDebugMessageFrame = -1;         // Last debug message printed frame (for delayed debug messages)
    private static string debugOutputPath = "/Users/davidgordon/Desktop/debug.txt";     // Debug output filepath
    private int debugMessageMinLength = 15;         // Debug message min. length in frames
    #endregion

    /* Game Controller */
    private static GameController _instance;
    public static GameController Instance { get { return _instance; } }

    #region Fields
    /* Data */
    private static bool fireCubes = true;           // Fire Cubes (default)     -- TO DO: Remove

    /* Game Settings */
    private SimulationSettings settings;            // Game / simulation settings
    public float loadingWaitInterval = 0.5f;        // Loading cube data wait interval per cube

    /* Game Objects */
    [Header("Prefabs")]
    public GameObject etPrefab;                     // Tree Evapotrans. prefab 
    public GameObject shrubETPrefab;                // Shrub Evapotrans. prefab 
    public GameObject firePrefab;                   // Fire prefab object
    public GameObject animationCubePrefab;          // Cube prefab for animation

    /* Snow Settings */
    public float maxSnowAmount = 1.0f;              // Max. snow amount

    /* SERI Data */
    private Vector3[] fireDates;                    // List of fire dates
    private List<int> fireFrames;                   // List of time indices of fires (CAW Installation Data)
    private HashSet<int> fireFrameSet;              // Fast membership check for fire frames
    private Dictionary<int, int> fireFrameIndexByTime; // Map timeIdx -> index in fireFrames
    private List<int> fireYears;                    // List of fire years
    private Dictionary<int, List<int>> ccFireFramesByScenario = new Dictionary<int, List<int>>(); // CC V3: data-driven fire onset frames, cached per scenarioIdx
    private Vector3[] messageDates;                 // List of message dates
    private List<int> messageFrames;                // List of message indices of fires (CAW Installation Data)
    private List<int> messageYears;                 // List of message years
    //private PrecipByYear[] precipByYears;            // List of precipitation totals by year -- Web Version

    private bool usePatchIDsForFire = false;        // Use cube patchIDs burned in landscape when determining to start fire    Note: OFF for unsynced simulation

    /* Game States */
    [Header("Game State")]
    private bool gameInitialized = false;           // Simulation initialized state
    private bool gameStarted = false;               // Simulation gameStarted state
    private bool gameStarting = false;              // Starting simulation
    private bool finishingStarting = false;         // Finishing starting simulation

    [SerializeField]
    private bool paused = false;                    // User-driven Paused state

    [SerializeField]
    private bool pausedAuto = false;                // Fire-driven Paused state
    private bool hideUI = false;                    // UI hidden state
    private bool landscapeIsSetup = false;          // Landscape data prepared state
    private bool endSimulation = false;             // End simulation flag
    private bool exitGame = false;                  // Exit game flag
    private bool showResumeButton = false;          // Show resume button when paused 

    [Header("Messages")]
    public TextAsset messagesFile;                  // UI Messages text file
    public TextAsset fireMessagesFile;              // UI Messages text file

    /* Camera */
    [Header("Camera")]
    public Camera sceneCamera;                      // Main scene camera
    public CameraController cameraController;       // Main camera controller

    /* Sun */
    [Header("Environment")]
    public Light sunLight;                          // Directional light
    private int sunTransitionDirection = 1;         // 1: Summer to Winter   -1: Winter to Summer
    private int sunTransitionStart = -1;            // Start day of year of sun transition
    private int sunTransitionEnd = -1;              // Start day of year of sun transition
    private int sunTransitionLength;                // Sun transition length

    private float summerLightIntensity = 1.525f;    // Summer light intensity
    private float winterLightIntensity = 1.3f;      // Winter light intensity

    private float summerAltitudeAngle = 71.35f;     // Altitude angle of sun during summer      (Data from http://www.suncalc.org/)
    private float summerAzimuthAngle = 132.65f;     // Azimuth angle of sun during summer
    private float winterAltitudeAngle = 29.48f;     // Altitude angle of sun during winter
    private float winterAzimuthAngle = 181.19f;     // Azimuth angle of sun during winter

    public Horizon.HorizonMaster horizonMaster;      // Horizon Master object

    /* Snow */
    [Header("Snow")]
    public float terrainSnowAmountFactor = 1.0f;    // Terrain snow amount factor
    private GameObject snowManagerObject;           // Snow manager object
    private SnowManager snowManagerTerrain;         // Snow manager
    private float snowAmount = 0.0f;                // Current snow amount on large landscape

    /* Timing */
    private int timeIdx = 0;                                                 // Index of current day
    private int cubeStartYear = 0, cubeStartMonth = 1, cubeStartDay = 1;     // Start month and day in cubes data
    private int endTimeIdx;                                                  // End of simulation in days
    private int cubeEndYear = 0, cubeEndMonth = 1, cubeEndDay = 1;           // Start month and day in cubes data

    private int timeStep;                           // Simulation time step (days per frame)
    private float timeSpeed = 0.125f;               // How often to invoke rapid timed events

    private float lastSimulationUpdate = 0f;        // Last simulation time when daily update was called

    IEnumerator landscapeInitializer;               // Landscape initializer enumerator
    private List<Coroutine> _activeCoroutines = new List<Coroutine>();

    /* Data */
    [Header("Data")]
    public LandscapeData landscapeDataList;         // Data for landscape
    public CubeDataList aggregateCubeDataList;      // Data for aggregate cube
    public CubeDataList cubeDataList;               // Data for cubes
    //private string[] dataDates;                     // Dates (taken from Cube 1) -- OBSOLETE
    public List<DateModel> dataDates;               // List of dates in model data
    public Dictionary<Vector3, int> dateLookup;      // Date idx reference

    /* Simulation */
    public bool sideBySideMode = false;                      // Side-by-Side mode flag
    public int sbsIdx = -1;                            // Cube target in Side-by-Side mode

    private bool displaySeasons = true;                       // Display seasons flag
    private int simulationStartYear, simulationEndYear;       // Start + end year
    private int simulationStartMonth, simulationEndMonth;     // Start + end month
    private int simulationStartDay, simulationEndDay;         // Start + end day

    //private string curDate = "";                              // Current date as string 
    private DateModel curDate = new DateModel();              // Current date  
    private int warmingIdx = 0;                               // Current warming index (0-4)
    private int warmingDegrees = 0;                           // Current warming degrees (0, 1, 2, 4, 6)

    /* Objects */
    [Header("Objects")]
    public GameObject landscapeObject;                        // Large Landscape Object
    public GameObject aggregateCubeObject;                    // Aggregate Cube
    public GameObject aggregateCubeObject_Side;               // Aggregate Side Cube

    public GameObject cube1Object;                            // Cube 1 Object
    public GameObject cube1Object_Side;                       // Side Cube 1 Object
    public GameObject cube2Object;                            // Cube 2 Object 
    public GameObject cube2Object_Side;                       // Side Cube 2 Object 
    public GameObject cube3Object;                            // Cube 3 Object 
    public GameObject cube3Object_Side;                       // Side Cube 3 Object 
    public GameObject cube4Object;                            // Cube 4 Object 
    public GameObject cube4Object_Side;                       // Side Cube 4 Object 
    public GameObject cube5Object;                            // Cube 5 Object 
    public GameObject cube5Object_Side;                       // Side Cube 5 Object 

    public GameObject cubeSBSModeStatsLeft;                   // Side-by-Side Mode Cube #1 statistics
    public GameObject cubeSBSModeStatsRight;                  // Side-by-Side Mode Cube #2 statistics
    public GameObject warmingLevelText;                       // Side-by-Side Mode Warming Level Text

    /* Controllers */
    public LandscapeController landscapeController;           // Large Landscape Controller
    private CubeController aggregateCubeController;           // Aggregate Cube Controller
    public CubeController AggregateCube => aggregateCubeController;   // read-only access (CC camera grass levels)
    private CubeController aggregateSideCubeController;       // Aggregat Side Cube Controllr
    public GameObject cubesObject;                           // Cubes Container Object
    private Vector3 cubesObjectOrigPosition;                 // Original position of cubes object       
    private CubeController[] cubes;                           // Cube Controllers
    private CubeController[] sideCubes;                       // Side-by-Side Cube Controllers
    private CubeController graphedCube;

    /* Layers Settings */
    private bool displayET = true;                            // Display evap./trans. flag
    private bool displayCubes = true;                         // Display cubes flag
    private bool cubesOutOfView = false;                      // Cubes out of view flag
    //private bool displaySoils = true;                         // Display soils flag
    //private bool displayStreams = true;                       // Display streams flag

    /* UI */
    [Header("UI")]
    public Canvas loadingDataCanvas;                          // Loading Data UI canvas
    public Canvas setupUICanvas;                              // Setup UI canvas
    public Canvas simulationUICanvas;                         // Simulation UI canvas 
    //public Canvas controlsUICanvas;                           // Show Controls Button UI canvas
    private List<GameObject> controlsList;                    // List of "control" buttons 
    public Canvas sideBySideCanvas;                           // Side-by-Side Mode UI Canvas
    public GameObject introPanel;                             // Intro Text Panel
    public GameObject freePlayCanvas;                         // Simulation_Canvas: shared sim UI, active in BOTH modes
    public GameObject questCanvas;                            // Quest_Canvas: Quest overlay panel, shown only in Quest mode
    public ZoneGraph zoneGraph;                               // Quest zone graph (Quest mode only; null in FreePlay/BigCreek -> notifies are no-ops)
    public ZoneGraph zoneGraphLeft;    // mode 2 (same cube, diff scenarios): left graph
    public ZoneGraph zoneGraphRight;   // mode 2: right graph

    [Header("Mode 1 (different cubes, same scenario)")]
    public Canvas differentCubesCanvas;   // holds mode-1's two graphs
    public ZoneGraph diffGraphLeft;       // mode 1: first picked cube's graph
    public ZoneGraph diffGraphRight;      // mode 1: second picked cube's graph

    // Chosen on the mode-select menu, read later by Quest logic. Static so other
    // scripts can read it globally without a reference to this instance.
    public static GameMode SelectedMode { get; private set; } = GameMode.FreePlay;
    public Canvas loadingCanvas;                              // Loading Simulation UI Canvas
    public GameObject loadingTextObject;                     // Loading Text Object
    public Text loadingTextField;                             // Loading Text 

    private GameObject uiObject;                              // UI Object containing canvases
    private Vector3 uiObjectDefaultPosition;
    private bool uiObjectHidden = false;

    /* UI Timeline */
    public GameObject uiTimelineObject;                      // UI Timeline Object
    private TimelineControl uiTimeline;                       // UI Timeline

    /* UI Messages */
    public UI_MessageManager messageManager;                 // Message manager

    public GameObject messagePanelObject;                   // Message panel object
    /* UI Buttons */
    private GameObject showControlsToggleObject;              // Toggle button for showing controls
    private GameObject showModelDataToggleObject;             // Toggle button for model data display
    private GameObject storyModeToggleObject;                 // Story mode toggle button
    private GameObject sideBySideModeToggleObject;            // Mode 2 toggle: same cube in different scenarios
    private GameObject differentCubesModeToggleObject;       // Mode 1 toggle: different cubes in the same scenario
    private bool cameraWantsModeToggles = false;    // camera state: true at the zone overview, false when zoomed into a cube
    private bool differentCubesModeAllowed = false; // current level allows the different-cubes mode
    private GameObject exitSideBySideButtonObject;            // Exit Side-by-Side Mode button object
    private GameObject startButtonObject;                     // Start button object
    private GameObject pauseButtonObject;                     // End button object
    public GameObject zoomOutButtonObject;                    // Zoom out button object
    public GameObject continueButtonObject;                   // Continue button object
    public GameObject endButtonObject;                        // End button object

    private GameObject cubesToggleObject;                     // Toggle button for cubes visibility     // -- UNUSED
    private GameObject seasonsToggleObject;                   // Toggle button for seasons              // -- UNUSED
    private GameObject flyCameraButtonObject;                 // Fly camera toggle object               // -- UNUSED

    /* UI Sliders */
    private GameObject warmingKnobObject;                     // Large warming knob
    private WarmingKnobSlider warmingKnobSlider;              // Large warming knob slider object
    public TMP_Dropdown scenarioDropdown;       // CC V3 scenario picker; index == scenarioIdx (0=WRF,1=Hadley,2=RSClim)
    public TMP_Dropdown sideScenarioDropdownLeft;    // CC V3 side-by-side: left cube scenario picker
    public TMP_Dropdown sideScenarioDropdownRight;   // CC V3 side-by-side: right (compare) cube scenario picker
    private GameObject warmingKnob1Object;                    // Side-by-Side warming knob 1
    private WarmingKnobSlider warmingKnob1Slider;             // Large warming knob slider object
    private GameObject warmingKnob2Object;                    // Side-by-Side warming knob 2
    private WarmingKnobSlider warmingKnob2Slider;             // Large warming knob slider object
    private GameObject timeKnobObject;                        // Time scale knob
    private TimeKnobSlider timeKnobSlider;                    // Time knob slider object
    

    /* UI Graphics */
    //private GameObject blankScreenObject;                     // Blank screen UI object

    /* UI Text */
    private bool showControls = true;                         // Show controls setting
    public bool displayModel = false;                        // Display model data setting
    private bool forceHideModel = false;                      // Force hide model data setting
    private bool storyMode = true;                            // Show "story" messages

    #endregion

    #region DataTypes
    /* UI Layers */
    private enum LayerType                                    // Simulation display layers 
    {
        Cube,
        Landscape,
        Soil,
        Streams,
        UI
    };
    #endregion

    #region Initialization
    private void Awake()
    {
        if (_instance != null && _instance != this)
        {
            Destroy(this.gameObject);
        }
        else
        {
            _instance = this;
        }
    }

    private Coroutine StartTrackedCoroutine(IEnumerator routine)
    {
        var c = StartCoroutine(routine);
        _activeCoroutines.Add(c);
        return c;
    }

    private void StopAllTrackedCoroutines()
    {
        if (_activeCoroutines == null)
            return;
        foreach (var c in _activeCoroutines)
        {
            if (c != null)
            {
                try { StopCoroutine(c); } catch { }
            }
        }
        _activeCoroutines.Clear();
    }

    /// <summary>
    /// Start this instance. 
    /// </summary>
    void Start()
    {
        gameStarted = false;
        paused = true;

        // Auto-run init exactly like the original: load terrain/data, then show
        // Setup_Canvas (with the mode buttons on it). The mode is chosen there,
        // after loading. Keeps BigCreek untouched (it has no questCanvas).
        if (questCanvas != null) questCanvas.SetActive(false);   // Quest overlay hidden until the sim starts
        StartTrackedCoroutine(InitializeGame());
    }

    // Wired to the two mode buttons on Setup_Canvas (shown after terrain loads).
    // Each records the mode, then starts the sim run just like the original
    // single Start button did. Init is already done by the time these are shown.
    public void OnSelectFreePlay() { SelectedMode = GameMode.FreePlay; StartSimulationRun(); }
    public void OnSelectQuest()    { SelectedMode = GameMode.Quest;    StartSimulationRun(); }

    /// <summary>
    /// Enables only the canvas matching SelectedMode. One active canvas avoids
    /// duplicate named controls that GameObject.Find() would pick ambiguously.
    /// </summary>
    private void ApplyGameModeCanvas()
    {
        // Simulation_Canvas stays active in both modes; only the Quest overlay toggles.
        if (questCanvas != null)
            questCanvas.SetActive(SelectedMode == GameMode.Quest);
    }

    /// <summary>
    /// Initializes main game objects.
    /// </summary>
    private IEnumerator InitializeGame()
    {
        //// Test Web API
        //WebManager.Instance.RequestData(-1, 1, 1, 10, this.test1);

        InitializeControls();
        yield return null;

        InitializeSnow();
        yield return null;

        InitializeCubeObjects();
        yield return null;

        InitializeSideBySideCubes();
        yield return null;

        if (debugMessages)
            HandleTextFile.ClearFile();

        HideCubes(true, -1, true);
        HideSideCubes();
        SetPaused(true);
        yield return null;

        PauseButton.pauseEvent += SetPaused;

        StartInitializingLandscape();
    }

    private void FinishInitialization()
    {
        loadingDataCanvas.enabled = false;
        setupUICanvas.enabled = true;

        StopCoroutine(landscapeInitializer);
        gameInitialized = true;

        if (landscapeController.LandscapeWebSimulationIsOn())
        {
            if (DebugLevel(2))
                Debug.Log(name + ".FinishInitialization()...  landscapeController.gameInitialized:" +
                        landscapeController.initialized + "  Stopping coroutine landscapeInitializer...");// landscapeController.landscapeData null? " + (landscapeController.GetCurrentSimulationData() == null));
        }
        else
        {
            if (DebugLevel(2))
                Debug.Log(name + ".FinishInitialization()...  landscapeController.gameInitialized:" + landscapeController.initialized + "  Stopping coroutine landscapeInitializer... landscapeController.patchesData null? " + (landscapeController.GetPatchesData() == null) + " landscapeController.extentsData null? " + (landscapeController.GetExtentsData() == null) + " landscapeController.landscapeData null? " + (landscapeController.GetCurrentSimulationData() == null));
        }
    }

    private bool DebugLevel(int level)
    {
        if (settings == null)
            return true;

        switch (level)
        {
            case 1:
                return settings.DebugGame;
            case 2:
                return settings.DebugGame && settings.DebugDetailed;
            default:
                return false;
        }
    }

    /// <summary>
    /// Setups the landscape.
    /// </summary>
    private void StartInitializingLandscape()
    {
        if (!landscapeIsSetup)
            SetupLandscape();

        if (landscapeController.LandscapeSimulationIsOn())
        {
            if (DebugLevel(1))
                Debug.Log("StartInitializingLandscape()... All data...");
            landscapeInitializer = landscapeController.InitializeData();    // Begin initializing landscape if landscapeSimulationOn
            StartTrackedCoroutine(landscapeInitializer);
        }
        else
        {
            if (DebugLevel(1))
                Debug.Log("StartInitializingLandscape()... Cube data only...");
            landscapeController.InitSplatmaps();
            landscapeController.ResetTerrainSplatmap();                // Assign default splatmap
            gameInitialized = true;
        }
    }

    /// <summary>
    /// Prepares the extents data to be loaded and formatted.
    /// </summary>
    public void SetupLandscape()
    {
        landscapeController.SetupController(landscapeDataList, !settings.CubeDataOnly);
        landscapeIsSetup = true;
    }

    /// <summary>
    /// Starts Next Simulation Run
    /// </summary>
    public void StartSimulationRun()
    {
        gameStarting = true;
        StartTrackedCoroutine(RunStartSimulation());
    }

    // CC V3: player changed the scenario dropdown mid-sim. Reload the 6 main cubes for the new
    // scenario (dropdown index == scenarioIdx) at the current day.
    public void OnScenarioChanged(int index)
    {
        // Quick runtime check of which scenario a dropdown option actually loads (index == scenarioIdx).
        string[] scnNames = { "WRF", "HadGEM", "RSClim" };
        string scnName = (index >= 0 && index < scnNames.Length) ? scnNames[index] : "?";
        Debug.Log($"OnScenarioChanged index={index} -> scenario {scnName} (data = scenarioIdx {index})");
        if (settings == null || settings.apiProfile != ScenarioApiProfile.CentralCoastV3)
            return;

        var swClick = System.Diagnostics.Stopwatch.StartNew();   // TEMP load-timing diagnostic
        warmingIdx = index;

        if (zoneGraph != null) zoneGraph.SetScenario(index);   // graph switches to this scenario's selection set

        if (aggregateCubeController != null)
        {
            aggregateCubeController.SetWarmingIdx(warmingIdx);
            aggregateCubeController.UpdateDataFromWeb(timeIdx, false, true);
        }
        // Data-driven fires: rebuild this scenario's fire frames + timeline red ticks once its data reloads.
        StartCoroutine(RebuildCentralCoastFiresWhenLoaded(index));

        if (ZoneCubesInView())
        {
            ReloadZoneAndSideCubes();
        }
        else
        {
            // Only the aggregate is on screen: each zone cube's data is ~2 x 7.7 MB of JSON, and parsing all of
            // it froze the game for ~1.8 s. Remember the new scenario and load them when the camera shows them.
            for (int i = 0; i < cubes.Length; i++)
                if (cubes[i] != null) cubes[i].SetWarmingIdx(warmingIdx);
            zoneCubesStale = true;
            if (aggregateCubeController != null && graphedCube == aggregateCubeController && zoneGraph != null)
                StartCoroutine(RefreshGraphWhenLoaded(graphedCube));
            if (CubeController.logLoadTiming)
                Debug.Log($"[LoadTiming] frame {Time.frameCount} zone + side cubes deferred (only the aggregate is in view)");
        }

        if (CubeController.logLoadTiming)
            Debug.Log($"[LoadTiming] frame {Time.frameCount} OnScenarioChanged (click frame) = {swClick.Elapsed.TotalMilliseconds:F1}ms");
    }

    // ----- CC V3: deferred zone-cube loading -----
    // True after a scenario change made while only the aggregate was on screen: the zone and side cubes still
    // hold the previous scenario's data and reload the next time the camera shows them.
    private bool zoneCubesStale = false;

    // Are zone cubes (or their side cubes / graphs) visible right now? Only "zoomed into the aggregate" says no;
    // anything unknown counts as visible, so we never show a zone cube with the wrong scenario's data.
    private bool ZoneCubesInView()
    {
        CameraController_CCV3 cam = cameraController as CameraController_CCV3;
        return cam == null || !cam.AggregateOnlyView;
    }

    // Called by CameraController_CCV3 whenever a move is about to show zone cubes.
    public void EnsureZoneCubesLoaded()
    {
        if (!zoneCubesStale) return;
        if (settings == null || settings.apiProfile != ScenarioApiProfile.CentralCoastV3) return;
        if (CubeController.logLoadTiming)
            Debug.Log($"[LoadTiming] frame {Time.frameCount} loading deferred zone + side cubes (scenario {warmingIdx})");
        ReloadZoneAndSideCubes();
    }

    // Reload the 5 zone cubes for the current scenario, refresh any graph showing them, and re-warm side cubes.
    private void ReloadZoneAndSideCubes()
    {
        zoneCubesStale = false;
        for (int i = 0; i < cubes.Length; i++)
        {
            if (cubes[i] != null)
            {
                cubes[i].SetWarmingIdx(warmingIdx);
                cubes[i].UpdateDataFromWeb(timeIdx, false, true);
            }
        }
        if (zoneGraph != null)
            StartCoroutine(RefreshGraphAfterReload());

        // Mode 1 active: both cubes use this (new) scenario -> refresh both graphs once their data reloads.
        if (differentCubesActive)
        {
            if (diffGraphLeft  != null && diffFirstZone  >= 0) StartCoroutine(RefreshSideGraphWhenLoaded(diffGraphLeft,  cubes[diffFirstZone]));
            if (diffGraphRight != null && diffSecondZone >= 0) StartCoroutine(RefreshSideGraphWhenLoaded(diffGraphRight, cubes[diffSecondZone]));
        }

        PreloadSideCubes();   // scenario changed -> re-warm side cubes with the new compare scenario
    }

    // Wait one frame so a zoom that triggered the reload has set graphedCube, then refresh it once its data lands.
    private System.Collections.IEnumerator RefreshGraphAfterReload()
    {
        yield return null;
        if (graphedCube != null)
            yield return RefreshGraphWhenLoaded(graphedCube);
    }

    // CC V3: after the opening data is in, download + parse the aggregate's other scenarios one at a time,
    // so switching scenarios while viewing the aggregate is a cache hit. One file at a time keeps each
    // parse (~150 ms) in its own frame instead of stacking them.
    private System.Collections.IEnumerator PrefetchAggregateScenarios()
    {
        if (aggregateCubeController == null || WebManager.Instance == null) yield break;

        float timeout = 60f;
        while (!aggregateCubeController.IsDataReloaded() && timeout > 0f)
        {
            timeout -= Time.deltaTime;
            yield return null;
        }

        const int scenarioCount = 3;   // WRF, HadGEM, RSClim (same list as OnScenarioChanged)
        int patch = aggregateCubeController.patchID;
        for (int s = 0; s < scenarioCount; s++)
        {
            bool done = false;
            WebManager.Instance.PrefetchCubeRows(patch, s, () => done = true);   // cached -> done next frame
            float wait = 30f;
            while (!done && wait > 0f)
            {
                wait -= Time.deltaTime;
                yield return null;
            }
            if (CubeController.logLoadTiming)
                Debug.Log($"[LoadTiming] frame {Time.frameCount} prefetch aggregate scenario {s} " + (done ? "cached" : "timed out"));
        }
    }

    public void OnSideScenarioLeft(int scenarioIdx)  { SetSideScenario(false, scenarioIdx); }
    public void OnSideScenarioRight(int scenarioIdx) { SetSideScenario(true,  scenarioIdx); }
    private void SetSideScenario(bool rightCube, int scenarioIdx)
    {
        if (!sideBySideMode) return;
        CubeController cube = rightCube
            ? ((sbsIdx == -1) ? aggregateSideCubeController : sideCubes[sbsIdx])
            : ((sbsIdx == -1) ? aggregateCubeController     : cubes[sbsIdx]);
        if (cube == null) return;
        cube.SetWarmingIdx(scenarioIdx);
        cube.UpdateDataFromWeb(timeIdx, true, true);   // reload this scenario; the load callback regrows the cube
        ZoneGraph graph = rightCube ? zoneGraphRight : zoneGraphLeft;
          if (graph != null) StartCoroutine(RefreshSideGraphWhenLoaded(graph, cube));
    }

     private System.Collections.IEnumerator RefreshGraphWhenLoaded(CubeController cube)
      {
          float timeout = 5f;
          while (cube != null && !cube.IsDataReloaded() && timeout > 0f)
          {
              timeout -= Time.deltaTime;
              yield return null;
          }
          if (zoneGraph != null && cube != null)
              zoneGraph.ShowCube(cube);   // re-read GetYearlySeries with the new scenario's data
      }

    // CC V3 data-driven fires: wait for the zone cubes to finish loading, then derive this scenario's fire
    // frames from their data. Called on initial load and on every scenario change.
    // private System.Collections.IEnumerator RebuildCentralCoastFiresWhenLoaded(int scenarioIdx)
    // {
    //     float timeout = 30f;   // the app's data load can be slow; wait generously
    //     while (timeout > 0f)
    //     {
    //         bool allLoaded = cubes != null;
    //         if (cubes != null)
    //             for (int i = 0; i < cubes.Length; i++)
    //                 if (cubes[i] != null && !cubes[i].IsDataReloaded()) { allLoaded = false; break; }
    //         if (allLoaded) break;
    //         timeout -= Time.deltaTime;
    //         yield return null;
    //     }
    //     RebuildCentralCoastFires(scenarioIdx);
    // }

    private System.Collections.IEnumerator RebuildCentralCoastFiresWhenLoaded(int scenarioIdx)
    {
        float timeout = 30f;   // the app's data load can be slow; wait generously
        while (timeout > 0f)
        {
            //Firesnow come from the agg cube; only it needs to be loaded for L1Q1 to be ready
            if(aggregateCubeController != null && aggregateCubeController.IsDataReloaded())
                break;
            timeout -= Time.deltaTime;   // keep the 30s timeout fallback
            yield return null;
        }
        var sw = System.Diagnostics.Stopwatch.StartNew();   // TEMP load-timing diagnostic
        RebuildCentralCoastFires(scenarioIdx);
        if (CubeController.logLoadTiming)
            Debug.Log($"[LoadTiming] frame {Time.frameCount} RebuildCentralCoastFires scenario {scenarioIdx} = {sw.Elapsed.TotalMilliseconds:F1}ms");
    }

    // Build the fire bookkeeping (fireFrames/fireDates/fireYears) for a CC V3 scenario from the UNION of the
    // zone cubes' fire-column onsets. Per-scenario (so the timeline only shows this scenario's fires), cached,
    // and gated to CC V3 so BigCreek's hardcoded SetupFires path is never touched.
    private void RebuildCentralCoastFires(int scenarioIdx)
    {
        if (settings == null || settings.apiProfile != ScenarioApiProfile.CentralCoastV3) return;

        List<int> frames;
        if (!ccFireFramesByScenario.TryGetValue(scenarioIdx, out frames))
        {
            var set = new HashSet<int>();
            // if (cubes != null)
            //     for (int i = 0; i < cubes.Length; i++)
            //         if (cubes[i] != null)
            //             foreach (int fr in cubes[i].GetFireOnsetFrames()) set.Add(fr);
            if (aggregateCubeController != null)
                foreach (int fr in aggregateCubeController.GetFireOnsetFrames()) set.Add(fr);
            frames = new List<int>(set);
            frames.Sort();
            ccFireFramesByScenario[scenarioIdx] = frames;
        }

        fireFrames = new List<int>();
        fireFrameSet = new HashSet<int>();
        fireFrameIndexByTime = new Dictionary<int, int>();
        fireYears = new List<int>();
        var dates = new List<Vector3>();
        foreach (int frame in frames)
        {
            if (!IsValidTimeIdx(frame)) continue;
            fireFrameIndexByTime[frame] = fireFrames.Count;
            fireFrames.Add(frame);
            fireFrameSet.Add(frame);
            DateModel dm = (dataDates != null && frame >= 0 && frame < dataDates.Count) ? dataDates[frame] : null;
            dates.Add(dm != null ? new Vector3(dm.month, dm.day, dm.year) : Vector3.zero);
            if (dm != null) fireYears.Add(dm.year);
        }
        fireDates = dates.ToArray();

        if (uiTimeline != null) { uiTimeline.highlightFireYears = true; uiTimeline.SetFireYears(fireYears); }
        Debug.Log($"[CCFIRE] scenarioIdx={scenarioIdx} fireYears=[{string.Join(",", fireYears)}]");
    }

      private System.Collections.IEnumerator RefreshSideGraphWhenLoaded(ZoneGraph graph, CubeController cube)
      {
          float timeout = 5f;
          while (cube != null && !cube.IsDataReloaded() && timeout > 0f) { timeout -= Time.deltaTime; yield return null;
  }
          if (graph != null && cube != null) graph.ShowCube(cube);
      }

    /// <summary>
    /// Starts the simulation.
    /// </summary>
    private IEnumerator RunStartSimulation()
    {
        if (DebugLevel(1))
            Debug.Log(name + ".RunStartSimulation()... ");

        if (!gameStarted)
        {
            if (landscapeController.LandscapeSimulationIsOn())
            {
                if (landscapeController.LandscapeWebSimulationIsOn())
                {
                    //if (!landscapeController.PatchExtentDataExists())
                    //{
                    //    landscapeController.initialized = false;
                    //    gameInitialized = false;

                    //    Debug.Log(
                    //        "StartSimulationRun()... ERROR landscapeController.patchExtents == null!... Quitting...");
                    //    Debug.Log("  StartSimulationRun()... landscapeData == null?" +
                    //              (landscapeController.GetCurrentSimulationData() == null));

                    //    exitGame = true;

                    //    yield break;
                    //}
                }
                else
                {
                    if (!landscapeController.PatchDataExists())
                    {
                        landscapeController.initialized = false;
                        gameInitialized = false;

                        Debug.Log(
                            "StartSimulationRun()... ERROR landscapeController.patchesData == null!... Quitting...");
                        Debug.Log("  StartSimulationRun()... extentsData == null?" +
                                  (landscapeController.GetExtentsData() == null));
                        Debug.Log("  StartSimulationRun()... landscapeData == null?" +
                                  (landscapeController.GetCurrentSimulationData() == null));

                        exitGame = true;

                        yield break;
                    }
                }
            }

            yield return null;

            if (timeKnobSlider != null)                      // BigCreek: initial speed from the knob
              {
                  int initTimeStep = (int)timeKnobSlider.timeScale;
                  UpdateTimeStep(initTimeStep, true);          // Update time step and speed slider
              }
              else
              {
                  UpdateTimeStep(1, false);                     // CC V3: default to daily so the run auto-plays like BigCreek
              }

            if (DebugLevel(1))
                Debug.Log(name + ".StartSimulationRun()...");
            if (debugMessages)
                DebugMessage(name + ".StartSimulationRun()...", true);

            SetPaused(false);
            pauseButtonObject.SetActive(true);

            sceneCamera.enabled = true;
            sunLight.enabled = true;

            EnableControls(false);
            //controlsUICanvas.enabled = false;
            setupUICanvas.enabled = false;
            simulationUICanvas.enabled = false;
            sideBySideCanvas.enabled = false;
            if (differentCubesCanvas != null) differentCubesCanvas.enabled = false;
            ShowLoadingCanvas(true);
            loadingTextObject.gameObject.SetActive(true);

            introPanel.SetActive(false);

            //int idx = fireCubes ? 5 : 0;
            //int warmingRange = cubeDataList.data[idx].list.Count;           // Find warming range
            if (settings.apiProfile == ScenarioApiProfile.CentralCoastV3)
            {
                // CC V3: dropdown reordered to WRF/HADGEM/CNRM so its index == scenarioIdx.
                // warmingIdx is the shared field that carries scenarioIdx into the API URL.
                if (scenarioDropdown != null)
                    warmingIdx = scenarioDropdown.value;
            }
            else if (warmingKnobSlider != null)                             // BigCreek path unchanged
            {
                warmingIdx = warmingKnobSlider.GetWarmingIndex();
                warmingDegrees = warmingKnobSlider.GetWarmingDegrees();
                warmingKnobSlider.respondToUser = false;
            }

            yield return null;

            if (settings.BuildForWeb)
            {
                landscapeController.LoadLandscapeDataForWarmingIdx(warmingIdx);
                WebManager.Instance.GetDataDates(this.FinishSettingDates);
            }
            else
            {
                StartTrackedCoroutine(FinishStarting());
            }
        }
        else
        {
            if (DebugLevel(1))
                Debug.Log("Called StartSimulationRun() while already running!");
        }
    }

    public IEnumerator FinishStarting()
    {
        finishingStarting = true;

        if (DebugLevel(1))
            Debug.Log(name + ".FinishStarting()...");

        int offset = (settings != null && settings.FireEnabled && fireCubes) ? 5 : 0;                                  // Use fire or non-fire data
        int idx = offset;
        int warmingRange = 5;//cubeDataList.data[idx].list.Count;           // Find warming range

        endTimeIdx = GetLastTimeIdx();

        if (cube1Object != null)
        {
            cubes[0].SetWarmingRange(warmingRange);
            yield return null;

            cubes[0].SetWarmingIdx(warmingIdx);   // set scenario BEFORE the single load so it fetches the right scenario

            if (settings.BuildForWeb)
            {
                cubes[0].UpdateDataFromWeb(timeIdx, true, true);
                yield return null;
            }
            else
            {
                cubes[0].InitializeDataFile(cubeDataList.data[idx].list[0]);
                int count = 0;
                foreach (TextAsset cubeDataText in cubeDataList.data[idx].list)
                {
                    cubes[0].ProcessDataTextAsset(cubeDataText, count);
                    count++;
                }
            }

            cubes[0].Initialize(etPrefab, shrubETPrefab, firePrefab);
            yield return null;
            cubes[0].SetWarmingIdx(warmingIdx);
            //cubes[0].SetWarmingDegrees(warmingDegrees);
            yield return null;

            if (!settings.BuildForWeb)
                cubes[0].FindParameterRanges();

            cubes[0].SetModelDebugMode(settings.DebugModel);

            cubeStartYear = dataDates[0].year;
            cubeStartMonth = dataDates[0].month;
            cubeStartDay = dataDates[0].day;

            cubeEndYear = dataDates[dataDates.Count - 2].year;
            cubeEndMonth = dataDates[dataDates.Count - 2].month;
            cubeEndDay = dataDates[dataDates.Count - 2].day;

            yield return null;

            // Setup side-by-side comparison cube
            sideCubes[0].SetWarmingRange(warmingRange);

            yield return null;

            if (settings.BuildForWeb)
            {
                sideCubes[0].UpdateDataFromWeb(timeIdx, true, true);
                yield return null;
            }
            else
            {
                sideCubes[0].InitializeDataFile(cubeDataList.data[idx].list[0]);
                int count = 0;
                foreach (TextAsset cubeDataText in cubeDataList.data[idx].list)
                {
                    sideCubes[0].ProcessDataTextAsset(cubeDataText, count);
                    count++;
                    yield return null;
                }
            }

            sideCubes[0].Initialize(etPrefab, shrubETPrefab, firePrefab);
            yield return null;
            sideCubes[0].SetWarmingIdx(warmingIdx);
            //sideCubes[0].SetWarmingDegrees(warmingDegrees);
            if (!settings.BuildForWeb)
                sideCubes[0].FindParameterRanges();
            sideCubes[0].SetModelDebugMode(settings.DebugModel);
            yield return null;

            sideCubes[0].gameObject.SetActive(false);
        }
        else
        {
            Debug.Log(name + ".FinishStarting()... No Cube1!");
        }

        yield return new WaitForSeconds(loadingWaitInterval);

        idx = 1 + offset;
        if (cube2Object != null)
        {
            cubes[1].SetWarmingRange(warmingRange);
            yield return null;

            cubes[1].SetWarmingIdx(warmingIdx);   // set scenario BEFORE the single load so it fetches the right scenario

            if (settings.BuildForWeb)
            {
                cubes[1].UpdateDataFromWeb(timeIdx, true, true);
                yield return null;
            }
            else
            {
                cubes[1].InitializeDataFile(cubeDataList.data[idx].list[0]);
                int count = 0;
                foreach (TextAsset cubeDataText in cubeDataList.data[idx].list)
                {
                    cubes[1].ProcessDataTextAsset(cubeDataText, count);
                    count++;
                    yield return null;
                }
            }

            cubes[1].Initialize(etPrefab, shrubETPrefab, firePrefab);
            yield return null;
            cubes[1].SetWarmingIdx(warmingIdx);
            //cubes[1].SetWarmingDegrees(warmingDegrees);
            if (!settings.BuildForWeb)
                cubes[1].FindParameterRanges();
            cubes[1].SetModelDebugMode(settings.DebugModel);
            yield return null;

            // Setup side-by-side comparison cube
            sideCubes[1].SetWarmingRange(warmingRange);
            yield return null;

            if (settings.BuildForWeb)
            {
                sideCubes[1].UpdateDataFromWeb(timeIdx, true, true);
                yield return null;
            }
            else
            {
                sideCubes[1].InitializeDataFile(cubeDataList.data[idx].list[0]);
                int count = 0;
                foreach (TextAsset cubeDataText in cubeDataList.data[idx].list)
                {
                    sideCubes[1].ProcessDataTextAsset(cubeDataText, count);
                    count++;
                    yield return null;
                }
            }

            sideCubes[1].Initialize(etPrefab, shrubETPrefab, firePrefab);
            yield return null;
            sideCubes[1].SetWarmingIdx(warmingIdx);
            //sideCubes[1].SetWarmingDegrees(warmingDegrees);
            if (!settings.BuildForWeb)
                sideCubes[1].FindParameterRanges();
            sideCubes[1].SetModelDebugMode(settings.DebugModel);
            yield return null;

            sideCubes[1].gameObject.SetActive(false);
        }
        else
        {
            Debug.Log(name + ".FinishStarting()... No Cube2!");
        }

        yield return new WaitForSeconds(loadingWaitInterval);

        idx = 2 + offset;
        if (cube3Object != null)
        {
            cubes[2].SetWarmingRange(warmingRange);
            yield return null;

            cubes[2].SetWarmingIdx(warmingIdx);   // set scenario BEFORE the single load so it fetches the right scenario

            if (settings.BuildForWeb)
            {
                cubes[2].UpdateDataFromWeb(timeIdx, true, true);
                yield return null;
            }
            else
            {
                cubes[2].InitializeDataFile(cubeDataList.data[idx].list[0]);
                int count = 0;
                foreach (TextAsset cubeDataText in cubeDataList.data[idx].list)
                {
                    cubes[2].ProcessDataTextAsset(cubeDataText, count);
                    count++;
                    yield return null;
                }
            }
            cubes[2].Initialize(etPrefab, shrubETPrefab, firePrefab);
            yield return null;
            cubes[2].SetWarmingIdx(warmingIdx);
            //cubes[2].SetWarmingDegrees(warmingDegrees);
            if (!settings.BuildForWeb)
                cubes[2].FindParameterRanges();
            cubes[2].SetModelDebugMode(settings.DebugModel);
            yield return null;

            // Setup side-by-side comparison cube
            sideCubes[2].SetWarmingRange(warmingRange);
            yield return null;

            if (settings.BuildForWeb)
            {
                sideCubes[2].UpdateDataFromWeb(timeIdx, true, true);
            }
            else
            {
                sideCubes[2].InitializeDataFile(cubeDataList.data[idx].list[0]);
                int count = 0;
                foreach (TextAsset cubeDataText in cubeDataList.data[idx].list)
                {
                    sideCubes[2].ProcessDataTextAsset(cubeDataText, count);
                    count++;
                    yield return null;
                }
            }

            sideCubes[2].Initialize(etPrefab, shrubETPrefab, firePrefab);
            yield return null;
            sideCubes[2].SetWarmingIdx(warmingIdx);
            //sideCubes[2].SetWarmingDegrees(warmingDegrees);
            if (!settings.BuildForWeb)
                sideCubes[2].FindParameterRanges();
            sideCubes[2].SetModelDebugMode(settings.DebugModel);
            yield return null;

            sideCubes[2].gameObject.SetActive(false);
        }
        else
        {
            Debug.Log(name + ".FinishStarting()... No Cube3!");
        }

        yield return new WaitForSeconds(loadingWaitInterval);

        idx = 3 + offset;
        if (cube4Object != null)
        {
            cubes[3].SetWarmingRange(warmingRange);
            yield return null;

            cubes[3].SetWarmingIdx(warmingIdx);   // set scenario BEFORE the single load so it fetches the right scenario

            if (settings.BuildForWeb)
            {
                cubes[3].UpdateDataFromWeb(timeIdx, true, true);
                yield return null;
            }
            else
            {
                cubes[3].InitializeDataFile(cubeDataList.data[idx].list[0]);
                int count = 0;
                foreach (TextAsset cubeDataText in cubeDataList.data[idx].list)
                {
                    cubes[3].ProcessDataTextAsset(cubeDataText, count);
                    count++;
                    yield return null;
                }
            }
            cubes[3].Initialize(etPrefab, shrubETPrefab, firePrefab);
            yield return null;
            cubes[3].SetWarmingIdx(warmingIdx);
            //cubes[3].SetWarmingDegrees(warmingDegrees);
            if (!settings.BuildForWeb)
                cubes[3].FindParameterRanges();
            cubes[3].SetModelDebugMode(settings.DebugModel);
            yield return null;

            // Setup side-by-side comparison cube
            sideCubes[3].SetWarmingRange(warmingRange);
            yield return null;

            if (settings.BuildForWeb)
            {
                sideCubes[3].UpdateDataFromWeb(timeIdx, true, true);
            }
            else
            {
                sideCubes[3].InitializeDataFile(cubeDataList.data[idx].list[0]);
                int count = 0;
                foreach (TextAsset cubeDataText in cubeDataList.data[idx].list)
                {
                    sideCubes[3].ProcessDataTextAsset(cubeDataText, count);
                    count++;
                    yield return null;
                }
            }

            sideCubes[3].Initialize(etPrefab, shrubETPrefab, firePrefab);
            yield return null;
            sideCubes[3].SetWarmingIdx(warmingIdx);
            //sideCubes[3].SetWarmingDegrees(warmingDegrees);
            if (!settings.BuildForWeb)
                sideCubes[3].FindParameterRanges();
            sideCubes[3].SetModelDebugMode(settings.DebugModel);
            yield return null;

            sideCubes[3].gameObject.SetActive(false);
        }
        else
        {
            Debug.Log(name + ".FinishStarting()... No Cube4!");
        }

        yield return new WaitForSeconds(loadingWaitInterval);

        idx = 4 + offset;
        if (cube5Object != null)
        {
            cubes[4].SetWarmingRange(warmingRange);
            yield return null;

            cubes[4].SetWarmingIdx(warmingIdx);   // set scenario BEFORE the single load so it fetches the right scenario

            if (settings.BuildForWeb)
            {
                cubes[4].UpdateDataFromWeb(timeIdx, true, true);
                yield return null;
            }
            else
            {
                cubes[4].InitializeDataFile(cubeDataList.data[idx].list[0]);
                int count = 0;
                foreach (TextAsset cubeDataText in cubeDataList.data[idx].list)
                {
                    sideCubes[4].ProcessDataTextAsset(cubeDataText, count);
                    count++;
                    yield return null;
                }
            }
            cubes[4].Initialize(etPrefab, shrubETPrefab, firePrefab);
            yield return null;
            cubes[4].SetWarmingIdx(warmingIdx);
            //cubes[4].SetWarmingDegrees(warmingDegrees);
            if (!settings.BuildForWeb)
                cubes[4].FindParameterRanges();
            cubes[4].SetModelDebugMode(settings.DebugModel);
            yield return null;

            // Setup side-by-side comparison cube
            sideCubes[4].SetWarmingRange(warmingRange);
            yield return null;

            if (settings.BuildForWeb)
            {
                sideCubes[4].UpdateDataFromWeb(timeIdx, true, true);
            }
            else
            {
                sideCubes[4].InitializeDataFile(cubeDataList.data[idx].list[0]);
                int count = 0;
                foreach (TextAsset cubeDataText in cubeDataList.data[idx].list)
                {
                    sideCubes[4].ProcessDataTextAsset(cubeDataText, count);
                    count++;
                    yield return null;
                }
            }

            sideCubes[4].Initialize(etPrefab, shrubETPrefab, firePrefab);
            yield return null;
            sideCubes[4].SetWarmingIdx(warmingIdx);
            //sideCubes[4].SetWarmingDegrees(warmingDegrees);
            if (!settings.BuildForWeb)
                sideCubes[4].FindParameterRanges();
            sideCubes[4].SetModelDebugMode(settings.DebugModel);
            yield return null;

            sideCubes[4].gameObject.SetActive(false);
        }
        else
        {
            Debug.Log(name + ".FinishStarting()... No Cube5!");
        }

        yield return new WaitForSeconds(loadingWaitInterval);

        offset = (settings != null && settings.FireEnabled && fireCubes) ? 1 : 0;
        idx = offset;
        if (aggregateCubeObject != null)
        {
            aggregateCubeController.SetWarmingRange(warmingRange);
            yield return null;

            aggregateCubeController.SetWarmingIdx(warmingIdx);   // set scenario BEFORE loading so the early fetch uses the right scenario

            if (settings.BuildForWeb)
            {
                aggregateCubeController.UpdateDataFromWeb(timeIdx, true, true);
                yield return null;
            }
            else
            {
                aggregateCubeController.InitializeDataFile(aggregateCubeDataList.data[idx].list[0]);
                int counter = 0;
                foreach (TextAsset cubeDataText in aggregateCubeDataList.data[idx].list)
                {
                    aggregateCubeController.ProcessDataTextAsset(cubeDataText, counter);
                    counter++;
                    yield return null;
                }
            }

            aggregateCubeController.Initialize(etPrefab, shrubETPrefab, firePrefab);
            yield return null;
            // aggregateCubeController.SetWarmingIdx(warmingIdx); // moved up before the data load
            //aggregateCubeController.SetWarmingDegrees(warmingDegrees);
            if (!settings.BuildForWeb)
                aggregateCubeController.FindParameterRanges();
            aggregateCubeController.SetModelDebugMode(settings.DebugModel);
            yield return null;

            aggregateSideCubeController.SetWarmingRange(warmingRange);
            yield return null;

            if (settings.BuildForWeb)
            {
                aggregateSideCubeController.UpdateDataFromWeb(timeIdx, true, true);
            }
            else
            {
                aggregateSideCubeController.InitializeDataFile(aggregateCubeDataList.data[idx].list[0]);
                int counter = 0;
                foreach (TextAsset cubeDataText in aggregateCubeDataList.data[idx].list)
                {
                    aggregateSideCubeController.ProcessDataTextAsset(cubeDataText, counter);
                    counter++;
                    yield return null;
                }
            }

            aggregateSideCubeController.Initialize(etPrefab, shrubETPrefab, firePrefab);
            yield return null;
            aggregateSideCubeController.SetWarmingIdx(warmingIdx);
            //aggregateSideCubeController.SetWarmingDegrees(warmingDegrees);
            if (!settings.BuildForWeb)
                aggregateSideCubeController.FindParameterRanges();
            aggregateSideCubeController.SetModelDebugMode(settings.DebugModel);
            yield return null;
        }
        else
        {
            Debug.Log(name + ".StartSimulationRun()... No Aggregate Cube!");
        }

        yield return null;

        /* Initialize UI Messages */
        TextAsset resolvedMessagesFile = ResolveScenarioMessagesFile(false);
        TextAsset resolvedFireMessagesFile = ResolveScenarioMessagesFile(true);
        List<UI_Message> messages = LoadMessagesFile(resolvedMessagesFile, false);                 // Load messages
        List<UI_Message> fireMessages = LoadMessagesFile(resolvedFireMessagesFile, true);          // Load fire messages 
        List<UI_Message> currentMessages = new List<UI_Message>();                         // List of messages currently displayed
        yield return null;

        GameObject[] cubeLabels = new GameObject[6];
        cubeLabels[0] = aggregateCubeController.cubeLabel;
        for (int i = 0; i < 5; i++)
            cubeLabels[i + 1] = cubes[i].cubeLabel;

        messageManager.Initialize(messages, fireMessages, cubeLabels);                      // Create MessageManager
        messageManager.ClearMessages();
        messageManager.messagePanel.SetActive(true);
        yield return null;

        Debug.Log(name + ".FinishStarting()... Initialized messageManager...");

        if (landscapeController.updateDate)
        {
            int startIdx = 0;
            startIdx = GetTimeIdxForDay(landscapeController.simulationStartDay, landscapeController.simulationStartMonth, landscapeController.simulationStartYear);

            Debug.Log("Setting start time index from streamflow file: startIdx:" + startIdx + " landscapeController.startYear:" + landscapeController.simulationStartYear + " month:" + landscapeController.simulationStartMonth);
            if (debugMessages)
                DebugMessage("Setting start time index from streamflow file: startIdx:" + startIdx + " landscapeController.startYear:" + landscapeController.simulationStartYear + " month:" + landscapeController.simulationStartMonth, true);

            simulationStartYear = landscapeController.simulationStartYear;
            simulationEndYear = GetLastDateYear();

            simulationStartMonth = landscapeController.simulationStartMonth;
            simulationStartDay = landscapeController.simulationStartDay;

            timeIdx = startIdx;                                             // Set timeIdx to beginning frame of streamflow data 
        }
        else
        {
            simulationStartYear = cubeStartYear;
            simulationStartMonth = cubeStartMonth;
            simulationStartDay = cubeStartDay;

            simulationEndYear = cubeEndYear;
            simulationEndMonth = cubeEndMonth;
            simulationEndDay = cubeEndDay;

            timeIdx = 0;                                                    // Set timeIdx to beginning frame of extents data 
        }

        Debug.Log(name + ".FinishStarting()...");

        yield return null;

        int ct = 0;

        SetupFires();

        yield return null;

        //ShowCubes(false);                 Moved to later

        landscapeController.SetSnowVisibility(landscapeController.LandscapeSimulationIsOn());
        landscapeController.ResetSnow(false);

        /* Set Message Dates for CAW Installation */

        yield return null;

        messageDates = new Vector3[messages.Count];
        for (int i = 0; i < messages.Count; i++)
        {
            UI_Message message = messages[i];
            if (message.AppliesToWarmingDegrees(warmingDegrees))
                messageDates[i] = message.GetDate();

            //Debug.Log("Added message #"+i+" at:" + message.GetDate()+ " :" + message.GetMessage());
        }

        yield return null;
        messageYears = new List<int>();

        foreach (Vector3 date in messageDates)
        {
            //messageFrames.Add(GetTimeIdxForDay((int)date.y, (int)date.x, (int)date.z));
            messageYears.Add((int)date.z);
            ct++;
        }

        yield return null;

        /* Create Timeline */
        if (landscapeController.LandscapeSimulationIsOn())
        {
            if (landscapeController.LandscapeWebSimulationIsOn())
            {
                GetTimelineWaterDataFromWeb();
                //precipByYears
                yield return null;

                //uiTimeline.CreateTimelineWeb(waterDataWeb, warmingIdx, warmingDegrees, fireYears,
                //    messageYears);
            }
            else
                uiTimeline.CreateTimeline(landscapeController.GetWaterData(), warmingIdx, warmingDegrees, fireYears,
                    messageYears);
        }
        else
            uiTimeline.CreateTestTimeline(simulationStartYear, simulationEndYear, warmingIdx, warmingDegrees, fireYears, messageYears);

        if (DebugLevel(1))
            Debug.Log(name + ".FinishStarting()... Created timeline... ");

        yield return null;

        /* Set Initial Sun Position */
        InitSunTransition();

        /* Show / Hide Data Display */
        if (displayModel)
            ShowStatistics();
        else
            HideStatistics();

        // Side cubes are no longer preloaded at startup: they are only needed when the user enters
        // side-by-side mode, which happens much later. EnterSideBySide loads a side cube on demand when
        // it isn't preloaded (CubeController's preloaded-check -> UpdateDataFromWeb fallback), and
        // ExitSideBySideMode re-preloads so repeat entries stay instant. This removes the ~12 compare-
        // scenario requests from the opening critical path. (Was: PreloadSideCubes();)
        // PreloadSideCubes();

        yield return new WaitForSeconds(5f);            // Testing fix for Continue button unclickable bug

        // Wait for continue button to be pressed
        ShowContinueButton(true);
        ShowLoadingText(false);

        //gameStarting = false;
        //finishingStarting = false;

        //loadingCanvas.enabled = false;
        //loadingCanvas.gameObject.SetActive(false);

        //EnableControls(true);
        //Assert.IsNotNull(zoomOutButtonObject);
        //zoomOutButtonObject.SetActive(false);

        //Assert.IsNotNull(continueButtonObject);
        //continueButtonObject.SetActive(false);

        ////controlsUICanvas.enabled = true;
        //simulationUICanvas.enabled = true;

        //StartTrackedCoroutine(ActivateCubes(false, true, 0f));  
    }

    private void ShowContinueButton(bool state)
    {
        if (state)
        {
            continueButtonObject.SetActive(true);
        }
        else
        {
            continueButtonObject.SetActive(false);
        }
    }

    private void ShowLoadingCanvas(bool state)
    {
        if (state)
        {
            loadingCanvas.enabled = true;
            loadingCanvas.gameObject.SetActive(true);
        }
        else
        {
            loadingCanvas.enabled = false;
            loadingCanvas.gameObject.SetActive(false);
        }
    }

    private void ShowLoadingText(bool state)
    {
        if (state)
        {
            loadingTextObject.SetActive(true);
        }
        else
        {
            loadingTextObject.SetActive(false);
        }
    }

    public void HandleContinueButtonPressed()
    {
        StartTrackedCoroutine(WaitToContinueToSimulation(0.5f));

        StartTrackedCoroutine(ActivateCubes(false, true, 0.5f));
    }

    private IEnumerator WaitToContinueToSimulation(float waitTime)
    {
        yield return new WaitForSeconds(waitTime);

        gameStarting = false;
        finishingStarting = false;

        ShowLoadingCanvas(false);

        yield return null;

        EnableControls(true);
        Assert.IsNotNull(zoomOutButtonObject);
        zoomOutButtonObject.SetActive(false);

        Assert.IsNotNull(continueButtonObject);
        continueButtonObject.SetActive(false);

        //controlsUICanvas.enabled = true;
        simulationUICanvas.enabled = true;
        ApplyGameModeCanvas();   // Reveal the Quest overlay now (only in Quest mode)

        if (SelectedMode == GameMode.Quest && cameraController != null)
            cameraController.SnapZoomIntoCube(-1);   // Quest opens already zoomed into the aggregate cube, no fly-in

        ShowContinueButton(false);
    }

    public void GetTimelineWaterDataFromWeb()       
    {
        //Each Year's Total Precip as list	(Number of water data years)
        //(First year of water data)
        //https://data.futuremtn.org/api/WaterData/Total

        WebManager.Instance.GetTimelineWaterData(this.SetTimelineWaterData);

    }

    public void SetTimelineWaterData(string jsonString)
    {
        if (string.IsNullOrWhiteSpace(jsonString))
        {
            Debug.LogWarning("SetTimelineWaterData()... Empty timeline water data response.");
            return;
        }

        TimelineWaterData timelineWaterData = JsonConvert.DeserializeObject<TimelineWaterData>("{\"years\":" + jsonString + "}");
        if (timelineWaterData == null || timelineWaterData.years == null || timelineWaterData.years.Length == 0)
        {
            Debug.LogWarning("SetTimelineWaterData()... No yearly precipitation records found.");
            return;
        }

        PrecipByYear[] precipByYears = timelineWaterData.years;

        // CC V3: paint fire-year bars red on the timeline (Quest 2). BigCreek leaves this off.
        if (uiTimeline != null)
            uiTimeline.highlightFireYears = (settings != null && settings.apiProfile == ScenarioApiProfile.CentralCoastV3);

        uiTimeline.CreateTimelineWeb(precipByYears, warmingIdx, warmingDegrees, fireYears,
            messageYears);
    }


    private void SetupFires()
    {
        if (settings != null && !settings.FireEnabled)
            return;

        landscapeController.ResetFire();

        // fireDates = new Vector3[2];                         // -- TO DO: Get from web!
        // fireDates[0] = new Vector3(7, 15, 1969);
        // fireDates[1] = new Vector3(11, 20, 1988);

        if (settings != null && (settings.apiProfile == ScenarioApiProfile.CentralCoast
                        || settings.apiProfile == ScenarioApiProfile.CentralCoastV3))
        {
            // Central Coast V3 fires are DATA-DRIVEN: RebuildCentralCoastFires() derives fireDates/fireFrames
            // from the loaded fire column, per scenario, once the cubes load (see RebuildCentralCoastFiresWhenLoaded).
            // Start empty here; the rebuild fills it. (BigCreek's hardcoded branch below is unchanged.)
            fireDates = new Vector3[0];
        }
        else
        {
            // BigCreek
            fireDates = new Vector3[2];
            fireDates[0] = new Vector3(7, 15, 1969);
            fireDates[1] = new Vector3(11, 20, 1988);
        }


        fireFrames = new List<int>();
        fireFrameSet = new HashSet<int>();
        fireFrameIndexByTime = new Dictionary<int, int>();
        fireYears = new List<int>();

        List<Vector3> validFireDates = new List<Vector3>();
        foreach (Vector3 date in fireDates)
        {
            int frame = GetTimeIdxForDay((int)date.y, (int)date.x, (int)date.z);
            Debug.Log($"[V3FIRE] date:{date} -> frame:{frame} valid:{IsValidTimeIdx(frame)} dataDates.Count:{(dataDates==null?-1:dataDates.Count)}");
            if (!IsValidTimeIdx(frame))
            {
                Debug.LogWarning(name + ".SetupFires()... Skipping fire outside simulation dates. date:" + date + " frame:" + frame + " endTimeIdx:" + endTimeIdx);
                continue;
            }

            int ct = fireFrames.Count;
            validFireDates.Add(date);
            fireFrames.Add(frame);
            fireFrameSet.Add(frame);
            fireFrameIndexByTime[frame] = ct;
            fireYears.Add((int)date.z);
        }
        fireDates = validFireDates.ToArray();

        if (landscapeController.LandscapeSimulationIsOn() && landscapeController.LandscapeWebSimulationIsOn())
            Assert.IsNotNull(landscapeDataList);

        landscapeController.SetupFires(fireDates, warmingIdx);
    }

    public void FinishSettingDates(string jsonString)
    {
        if (DebugLevel(1))
            Debug.Log(name+ ".FinishSettingDates()...");

        DateList datesObj = JsonUtility.FromJson<DateList>("{\"dates\":" + jsonString + "}");
        DateModel[] dates = datesObj.dates;
        dataDates = new List<DateModel>(dates);

        dateLookup = new Dictionary<Vector3, int>();
        foreach(DateModel date in dataDates)
        {
            Vector3 vec = new Vector3(date.year, date.month, date.day);
            int id = date.id;

            dateLookup.Add(vec, id);
        }

        if (DebugLevel(1))
            Debug.Log(name + ".FinishSettingDates()... ");

        if(!landscapeController.IsBackgroundSnowOn())  // FinishStarting() will be triggered by FinishUpdateTerrainDataFromWeb() if snow is on
            StartTrackedCoroutine(FinishStarting());         
    }

    /// <summary>
    /// Load messages file
    /// </summary>
    /// <param name="file">File to load</param>
    /// <param name="fire">Fire message flag</param>
    /// <returns></returns>
    private List<UI_Message> LoadMessagesFile(TextAsset file, bool fire)
    {
        //  Debug.Log(name + ".LoadMessagesFile()... name:" + file.name+" fire? "+fire);

        if (file == null)
        {
            Debug.LogWarning(name + ".LoadMessagesFile()... No " + (fire ? "fire" : "general") + " messages file configured.");
            return new List<UI_Message>();
        }

        List<string> rawData = TextAssetToList(file);

        List<UI_Message> result = new List<UI_Message>();

        int dataLength = rawData.Count - 1;                    // Set data length (raw data length - 1 for blank space at end)
                                                               //dataDates = new string[dataLength];
                                                               // 1969-07-15 0C 2
                                                               // The 1969 fire is a smaller low severity fire.  (Fire severity determines how much plant material or biomass is removed from the landscape).The 1969 fire does remove some shrub biomass in c). Even under extreme warming scenarios, the 1969 fire is restricted to understory vegetation -and does not spread to the overstory or "crown."

        // 1969-07-15 6C 2
        //  Notice that under an extreme warming scenario(+6C) a threshold is reached and fire severity dramatically increases and substantial biomass is lost in c)

        for (int row = 0; row < dataLength;)                      // Store data in 'data' 2D array
        {
            string tempData = rawData[row];
            string[] parts = tempData.Split(' ');
            string[] dateParts = parts[0].Split('-');
            int year = int.Parse(dateParts[0]);
            int month = int.Parse(dateParts[1]);
            int day = int.Parse(dateParts[2]);
            int idx = GetTimeIdxForDay(day, month, year);

            string[] warmingParts = parts[1].Split(',');
            List<int> warmingIdxList = new List<int>();
            foreach (string s in warmingParts)
            {
                char[] trim = { 'C' };
                string str = s.TrimEnd(trim);
                int warm = int.Parse(str);
                warmingIdxList.Add(warm);
            }

            string[] cubeParts = parts[2].Split(',');
            List<int> cubeIdxList = new List<int>();
            foreach (string s in cubeParts)
            {
                int cube = int.Parse(s);
                cubeIdxList.Add(cube);
            }

            row++;

            string messageString = rawData[row];

            row += 2;

            UI_Message.UI_MessageType fireMessageType = (fire ? UI_Message.UI_MessageType.fire : UI_Message.UI_MessageType.general);
            UI_Message message = new UI_Message(messageString, new Vector3(month, day, year), idx, warmingIdxList, settings.MessageFramesLength,
                                                 settings.MessageMinLength, cubeIdxList,
                                                 fireMessageType);

            //Debug.Log("message... messageString: " + messageString + " date:" + (new Vector3(month, day, year)) + " cubeIdxList[0]:" + cubeIdxList[0]);
            result.Add(message);
        }

        return result;
    }

    private TextAsset ResolveScenarioMessagesFile(bool fire)
    {
        TextAsset fallback = fire ? fireMessagesFile : messagesFile;

        if (settings == null)
            return fallback;

        string resourcePath = fire ? settings.FireMessagesResourcePath : settings.GeneralMessagesResourcePath;
        TextAsset scenarioFile = Resources.Load<TextAsset>(resourcePath);

        if (scenarioFile == null)
        {
            Debug.LogWarning(name + ".ResolveScenarioMessagesFile()... Could not load Resources/" + resourcePath + ". Falling back to scene-assigned messages file.");
            return fallback;
        }

        return scenarioFile;
    }

    #endregion

    #region GameModes
    /// <summary>
    /// Enter Side-by-Side Mode
    /// </summary>
    /// <param name="idx">Cube index to show in Side-by-Side Mode</param>

    public void EnterSideBySideMode(int idx)
    {
        //if(idx == -1)
        //{
        //    // TO DO: Aggregate Cube
        //}

        if (idx < -1 || idx > 4)
            return;

        sbsIdx = idx;
        sideBySideMode = true;

        HideCubes(false, idx, idx != -1);

        CubeController cube;
        CubeController sideCube;

        if (idx == -1)
        {
            cube = aggregateCubeController;
            sideCube = aggregateSideCubeController;
        }
        else
        {
            cube = cubes[idx];
            sideCube = sideCubes[idx];
        }

        //cube.EnterSideBySide(timeIdx, cubeLStats, warmingIdx);
        if (warmingKnob1Slider != null) warmingKnob1Slider.enabled = true;
        if (warmingKnob1Object != null) warmingKnob1Object.SetActive(true);
        //warmingKnob1Slider.SetToWarmingIdx(warmingIdx);
        StartTrackedCoroutine(FinishEnteringSideBySideMode(cube, cubeSBSModeStatsLeft, warmingKnob1Slider, warmingIdx, false, zoneGraphLeft));

        //sideCube.gameObject.SetActive(true);
        //sideCube.StartSimulation(timeIdx, timeStep);
        //sideCube.messageManager = messageManager;
        //sideCube.EnterSideBySide(timeIdx, cubeRStats, warmingIdx == 0 ? 1 : 0);

        if (warmingKnob2Slider != null) warmingKnob2Slider.enabled = true;
        if (warmingKnob2Object != null) warmingKnob2Object.SetActive(true);
        StartTrackedCoroutine(FinishEnteringSideBySideMode(sideCube, cubeSBSModeStatsRight, warmingKnob2Slider, warmingIdx == 0 ? 1 : 0, true, zoneGraphRight));
        //warmingKnob2Slider.SetToWarmingIdx(warmingIdx == 0 ? 1 : 0);
        if (warmingKnobObject != null) warmingKnobObject.SetActive(false);   // CC V3 has no single WarmingKnob (uses scenario dropdown)

        exitSideBySideButtonObject.SetActive(true);
        zoomOutButtonObject.SetActive(false);

        UpdateModelDisplayFromToggle();
        //if (displayModel)
        //{
        //    cubeLStats.SetActive(true);
        //    cubeRStats.SetActive(true);
        //}
        //else
        //{
        //    cubeLStats.SetActive(false);
        //    cubeRStats.SetActive(false);
        //}
        if (sideScenarioDropdownLeft  != null) sideScenarioDropdownLeft.gameObject.SetActive(true);    // re-show (ExitSideBySideMode hid them)
        if (sideScenarioDropdownRight != null) sideScenarioDropdownRight.gameObject.SetActive(true);
        if (sideScenarioDropdownLeft  != null) sideScenarioDropdownLeft.SetValueWithoutNotify(warmingIdx);
        if (sideScenarioDropdownRight != null) sideScenarioDropdownRight.SetValueWithoutNotify(warmingIdx == 0 ? 1 : 0);
        if (zoneGraph != null) zoneGraph.HideGraph();   // hide the single Quest graph in side-by-side
        if (scenarioDropdown != null) scenarioDropdown.gameObject.SetActive(false);   // left cube's dropdown replaces the single scenario picker
        // if (zoneGraphLeft  != null) StartCoroutine(RefreshSideGraphWhenLoaded(zoneGraphLeft,  cube));
        // if (zoneGraphRight != null) StartCoroutine(RefreshSideGraphWhenLoaded(zoneGraphRight, sideCube));
        sideBySideCanvas.enabled = true;
        sideBySideModeToggleObject.GetComponent<Toggle>().isOn = false;
    }

    private IEnumerator FinishEnteringSideBySideMode(CubeController cube, GameObject statsObj, WarmingKnobSlider slider, int warmIdx, bool initVegetation, ZoneGraph graph)
    {
        yield return null;
        if (slider != null) slider.SetToWarmingIdx(warmIdx);

        yield return null;
        cube.gameObject.SetActive(true);
        cube.StartSimulation(timeIdx, timeStep);
        cube.messageManager = messageManager;
        cube.EnterSideBySide(timeIdx, statsObj, warmIdx);
        if (graph != null)
          {
              float timeout = 5f;
              while (cube != null && !cube.IsDataReloaded() && timeout > 0f) { timeout -= Time.deltaTime; yield return null; }
              graph.ShowCube(cube);
          }

        if (displayModel)
            statsObj.SetActive(true);
        else
            statsObj.SetActive(false);

        yield return null;

        if (initVegetation)
        {
            cube.StartSimulation(timeIdx, timeStep);
            cube.UpdateVegetationFromData();            // Initialize vegetation
            Debug.Log(name + ".FinishEnteringSideBySideMode()... cube.name:" + cube.name + "... UpdateVegetationFromData: TRUE... warmIdx:" + warmIdx);
        }
        else if (DebugLevel(2))
            Debug.Log(name+".FinishEnteringSideBySideMode()... cube.name:"+ cube.name+ "... UpdateVegetationFromData: FALSE... warmIdx:" + warmIdx);
    }


    /// <summary>
    /// Exit Side-by-Side Mode
    /// </summary>
    /// <param name="idx">Cube index to show in Side-by-Side Mode</param>
    public void ExitSideBySideMode(bool immediate)
    {
        if (DebugLevel(1))
            Debug.Log("ExitSideBySideMode()");

        sideBySideMode = false;

        CubeController sideCube;
        if (sbsIdx == -1)
            sideCube = aggregateSideCubeController;
        else
            sideCube = sideCubes[sbsIdx];

        sideCube.gameObject.SetActive(true);
        sideCube.StopSimulation();

        HideSideCubes();
        
        if (zoneGraphLeft  != null) zoneGraphLeft.HideGraph();
        if (zoneGraphRight != null) zoneGraphRight.HideGraph();
        if (sideScenarioDropdownLeft  != null) sideScenarioDropdownLeft.gameObject.SetActive(false);
        if (sideScenarioDropdownRight != null) sideScenarioDropdownRight.gameObject.SetActive(false);

        if (warmingKnob1Object != null) warmingKnob1Object.SetActive(false);
        if (warmingKnob1Slider != null) warmingKnob1Slider.enabled = false;
        if (warmingKnob2Object != null) warmingKnob2Object.SetActive(false);
        if (warmingKnob2Slider != null) warmingKnob2Slider.enabled = false;
        if (warmingKnobObject != null) warmingKnobObject.SetActive(true);   // CC V3 has no single WarmingKnob (uses scenario dropdown)

        foreach (var cube in cubes)
        {
            cube.SetWarmingIdx(warmingIdx);
        }
        // Re-warm side cubes with the compare scenario (data only) so the NEXT entry is instant.
        // (Was: SetWarmingIdx(0) on each, which left them on scenario 0 and broke the next preload.)
        PreloadSideCubes();

        // The left dropdown changed cubes[sbsIdx]'s scenario in side-by-side; reload it so single view
        // shows the global scenario again (SetWarmingIdx above only reset the field, not the data).
        if (sbsIdx >= 0 && sbsIdx < cubes.Length && cubes[sbsIdx] != null)
            cubes[sbsIdx].UpdateDataFromWeb(timeIdx, true, true);
        
        //warmingKnobSlider.enabled = false;

        cubeSBSModeStatsLeft.SetActive(false);
        cubeSBSModeStatsRight.SetActive(false);
        // warmingLevelText.SetActive(false);
        if (warmingLevelText != null) warmingLevelText.SetActive(false);
        if (scenarioDropdown != null) scenarioDropdown.gameObject.SetActive(true);   // restore the single scenariopicker

        foreach (CubeController cube in cubes)
        {
            if(displayModel)
                cube.ShowStatistics();

            cube.ResetStatsPanel();
        }

        if (immediate)
        {
            //ShowCubes(true);
        }
        else
        {
            ShowCubes(false);
            cameraController.StartResetZoom();
        }

        exitSideBySideButtonObject.SetActive(false);
        zoomOutButtonObject.SetActive(false);
        endButtonObject.SetActive(false);

        if(!immediate)                  // During simulation, show end button once zoomed back out
            StartTrackedCoroutine(ShowEndButtonInSeconds(3f));

        sideBySideCanvas.enabled = true;

        SetSideByToggleActive(true);
        sideBySideModeToggleObject.GetComponent<Toggle>().isOn = false;

        if (DebugLevel(1))
            Debug.Log("ExitSideBySideMode()... Finished");

    }

    #endregion

    #region UpdateMethods
    /// <summary>
    /// Update this instance.
    /// </summary>
    void Update()
    {
        if (gameStarting)
        {
            if(ShouldFinishStarting()) // Triggered by FinishUpdateTerrainDataFromWeb()
                StartTrackedCoroutine(FinishStarting());    
            return;
        }

        if (timeIdx - lastDebugMessageFrame >= 30)
        {
            lastDebugMessageFrame = timeIdx;
        }

        if (exitGame)
        {
            Application.Quit();
        }

        if (gameInitialized)
        {
            bool animating = RunAnimations();

            if (!animating)
            {
                if (gameStarted)                                                               /* Update Game */
                {
                    RunGame();
                }
                else if (!paused)                                               /* Call StartSimulation() for cubes */
                {
                    ResumeGame();
                }
            }
        }
        else                                               // Check if landscapeController is gameInitialized yet
        {
            if (landscapeController.initialized)
            {
                FinishInitialization();
            }
        }
    }

    private bool ShouldFinishStarting()
    {
        if(landscapeController.IsBackgroundSnowOn() && dataDates != null && dataDates.Count > 0)
            return !finishingStarting && landscapeController.IsLandscapeDataLoaded();
        else
            return !finishingStarting && landscapeController.IsLandscapeDataLoaded();
    }

    private bool RunAnimations()
    {
        bool animating = false;
        foreach (CubeController cube in cubes)                                      /* Update cube animation */
        {
            if (cube.animating)
            {
                cube.UpdateAnimation();
                animating = true;
            }
        }
        foreach (CubeController cube in sideCubes)                                  /* Update side cube animation */
        {
            if (cube.animating)
            {
                cube.UpdateAnimation();
                animating = true;
            }
        }

        if (aggregateCubeController.animating)
        {
            aggregateCubeController.UpdateAnimation();
            animating = true;
        }

        if (aggregateSideCubeController.animating)
        {
            aggregateSideCubeController.UpdateAnimation();
            animating = true;
        }
        return animating;
    }

    void RunGame()
    {
        CameraController.GamePauseState cState = cameraController.pauseState;

        if (cState == CameraController.GamePauseState.pause)                    /* Update Pausing based on Camera */
        {
            if (!paused)
                SetPaused(true);
            cameraController.pauseState = CameraController.GamePauseState.idle;
        }
        if (cState == CameraController.GamePauseState.unpause)
        {
            if (paused)
                SetPaused(false);
            cameraController.pauseState = CameraController.GamePauseState.idle;
        }

        if (Time.time - lastSimulationUpdate > timeSpeed)                         /* Update Simulation */
        {
            if (!paused && !pausedAuto)
            {
                int maxTimeIdx = GetMaxValidTimeIdx();
                int nextTimeIdx = timeIdx + timeStep;
                if (nextTimeIdx >= maxTimeIdx)
                {
                    timeIdx = maxTimeIdx;
                    ClampTimeIdxToSimulationBounds(false);
                    if (timeIdx >= 0 && dataDates != null && timeIdx < dataDates.Count)
                        curDate = dataDates[timeIdx];

                    if (gameStarted)
                    {
                        EndSimulationRun();
                        return;
                    }
                }

                timeIdx = nextTimeIdx;
                ClampTimeIdxToSimulationBounds(false);
            }

            UpdateSimulation();

            if (!paused && !pausedAuto)
            {
                UpdateLighting();

                if (displayModel || sideBySideMode)
                {
                    aggregateCubeController.UpdateStatistics();
                    aggregateSideCubeController.UpdateStatistics();

                    foreach (CubeController cube in cubes)
                    {
                        cube.UpdateStatistics();
                    }

                    if (sideBySideMode)
                    {
                        foreach (CubeController cube in sideCubes)
                        {
                            cube.UpdateStatistics();
                        }
                    }
                }

                UpdateUIText();

                uiTimeline.UpdateSimulation(GetCurrentYear());                  // Update timeline 

                HandleTimelineClick();
            }
        }
        else if (displaySeasons)                                                /* Update lighting between simulation frames */
        {
            if (!paused && !pausedAuto)
            {
                uiTimeline.UpdateSimulation(GetCurrentYear());                  // Update timeline 
                HandleTimelineClick();

                UpdateLighting();                                               /* Update lighting between simulation frames */
            }
        }

        HandleTimelineClick();

        /* Handle Keyboard Input */
        if (Input.GetKeyDown(KeyCode.H))
        {
            SetHideUI(!uiObjectHidden);
        }
        if (Input.GetKeyDown(KeyCode.P))
        {
            SetPaused(!paused);
        }
        if (Input.GetKeyDown(KeyCode.E))
        {
            SetDisplayET(!displayET);
        }
    }

    void ResumeGame()
    {
        if (DebugLevel(2))
            Debug.Log("Update()... Calling StartSimulation() for Game Objects... warmingIdx:" + warmingIdx + " warmingDegrees:" + warmingDegrees);

        if (settings != null && !settings.SnowEnabled)
            ResetCubeSnow();

        landscapeController.StartSimulation(timeIdx, simulationStartYear, simulationStartMonth, simulationStartDay, timeStep, warmingIdx, settings.MinFireFrameLength, settings.ImmediateFireTimeThreshold);
        cubes[0].StartSimulation(timeIdx, timeStep);
        cubes[1].StartSimulation(timeIdx, timeStep);
        cubes[2].StartSimulation(timeIdx, timeStep);
        cubes[3].StartSimulation(timeIdx, timeStep);
        cubes[4].StartSimulation(timeIdx, timeStep);
        cubes[0].messageManager = messageManager;
        cubes[1].messageManager = messageManager;
        cubes[2].messageManager = messageManager;
        cubes[3].messageManager = messageManager;
        cubes[4].messageManager = messageManager;

        aggregateCubeController.StartSimulation(timeIdx, timeStep);
        aggregateCubeController.messageManager = messageManager;

        // CC V3: once the zone cubes load, derive the initial scenario's fires from data (per-scenario red ticks).
        if (settings != null && settings.apiProfile == ScenarioApiProfile.CentralCoastV3)
        {
            StartCoroutine(RebuildCentralCoastFiresWhenLoaded(warmingIdx));
            StartCoroutine(PrefetchAggregateScenarios());   // later aggregate-view scenario switches hit the cache
        }

        gameStarted = true;
    }

    /// <summary>
    /// Updates the simulation at timeStep.
    /// </summary>
    void UpdateSimulation()
    {
        if (timeIdx > endTimeIdx || endSimulation)
        {
            ClampTimeIdxToSimulationBounds(false);
            if (DebugLevel(1))
                Debug.Log("UpdateSimulation().. Ended... timeIdx:" + timeIdx + " curDate:" + curDate.ToString() + " endTimeIdx:" + endTimeIdx);
            if (DebugLevel(1) && debugMessages)
                DebugMessage("UpdateSimulation().. Ended... timeIdx:" + timeIdx + " curDate:" + curDate.ToString() + " endTimeIdx:" + endTimeIdx, true);

            EndSimulationRun();
            return;
        }
        else
        {
            ClampTimeIdxToSimulationBounds(false);
            if (timeIdx >= 0 && timeIdx < dataDates.Count)
            {
                curDate = dataDates[timeIdx];
            }
            else
            {
                Debug.Log(name + ".UpdateSimulation()... ERROR... curDate: " + curDate.ToString() + "... timeIdx:" + timeIdx + " out of dataDates range, Count:" + dataDates.Count);
                if (debugMessages)
                    DebugMessage(name + ".UpdateSimulation()... ERROR... curDate: " + curDate.ToString() + "... timeIdx:" + timeIdx + " out of dataDates range, Count:" + dataDates.Count, false);
            }

            if (!FireBurningOnAnyTerrain() && !pausedAuto)
            {
                UpdateFireIgnition();
            }
        }

        int year = GetCurrentYear();
        int month = GetCurrentMonth();
        int day = GetCurrentDayInMonth();

        if (month == -1)
        {
            endSimulation = true;
            Debug.Log("Update()... ERROR month set to -1... Ending simulation");
            if (debugMessages)
                DebugMessage("Update()... ERROR month set to -1... Ending simulation", true);
            return;
        }

        bool burningOnCubes = FireBurningOnCubes();

        /* Update Landscape */
        if (!paused)
        {
            landscapeController.UpdateLandscape(timeIdx, year, month, day, timeStep, pausedAuto);
            if (FireBurningOnLandscape())
            {
                bool ended = landscapeController.UpdateFire(timeStep);
                if (ended)
                    EndFire();
            }
        }

        /* Update Cubes */
        foreach (CubeController cube in cubes)                                      /* Update cube simulation */
        {
            if (cube.simulationOn)
            {
                if (!paused && !pausedAuto)
                    cube.UpdateVegetationBehavior(timeIdx, timeStep);
                if (burningOnCubes)
                    cube.UpdateFire(timeStep);
            }
        }

        foreach (CubeController cube in sideCubes)                                  /* Update side cube simulation */
        {
            if (cube.simulationOn)
            {
                if (!paused && !pausedAuto)
                    cube.UpdateVegetationBehavior(timeIdx, timeStep);
                if (burningOnCubes)
                    cube.UpdateFire(timeStep);
            }
        }

        if(timeStep > 7)
        {
            UpdateETSpeed();
        }
        else if(timeStep % 2 == 1)
        {
            if(timeIdx % 3 == 0)
                UpdateETSpeed();
        }
        else
        {
            if (timeIdx % 4 == 0)
                UpdateETSpeed();
        }

        bool fireBurning = FireBurningOnAnyTerrain();
        if (!fireBurning && pausedAuto)
            pausedAuto = false;

        /* Update Screen Messages */
        if (storyMode)
            messageManager.UpdateSimulation(timeIdx, year, month, day, timeStep, paused, warmingDegrees);

        /* Update Aggregate Cube */
        if (!paused && !pausedAuto)
            aggregateCubeController.UpdateVegetationBehavior(timeIdx, timeStep);
        if (fireBurning)
            aggregateCubeController.UpdateFire(timeStep);

        /* Update Side Aggregate Cube */
        if (!paused && !pausedAuto)
            aggregateSideCubeController.UpdateVegetationBehavior(timeIdx, timeStep);
        if (fireBurning)
            aggregateSideCubeController.UpdateFire(timeStep);

        lastSimulationUpdate = Time.time;                                 // Set last simulation update time
    }

    private void EndFire()
    {
        try
        {
            foreach (CubeController cube in cubes)
            {
                if (cube.IsBurning())
                    cube.SetToBurnt();
            }
            foreach (CubeController cube in sideCubes)
            {
                if (cube.IsBurning())
                    cube.SetToBurnt();
            }

            landscapeController.SetToBurnt();
            //ResetFireManagers();           // Added 12-29-24      // TESTING: Removed 1-30-25
        }
        catch (Exception e)
        {
            Debug.Log("EndFire()... ERROR... " + e.Message);
        }
    }

    /// <summary>
    /// Checks whether fire should be ignited on current date and ignites fire if needed
    /// </summary>
    private void UpdateFireIgnition()
    {
        if (settings != null && !settings.FireEnabled)
            return;

        bool igniteFire = false;
        int fireFrameIdx = 0;

        if (fireFrameSet != null && fireFrameSet.Contains(timeIdx))                               // Check if fire on current day
        {
            if (fireFrameIndexByTime != null && fireFrameIndexByTime.TryGetValue(timeIdx, out var idx0))
                fireFrameIdx = idx0;
            if (settings.DebugFire)
                Debug.Log(name + ".UpdateSimulation()... Will ignite fire at index:" + fireFrameIdx + " ==> timeIdx:" + timeIdx);

            igniteFire = true;
        }
        else if (timeStep > 1)                                           // Check if fire between current day and previous day (current day - timeStep)
        {
            for (int i = timeIdx; i >= timeIdx - timeStep; i--)
            {
                if (fireFrameIndexByTime != null && fireFrameIndexByTime.TryGetValue(i, out var idx1))
                {
                    fireFrameIdx = idx1;
                    if (settings.DebugFire)
                        Debug.Log(name + ".UpdateSimulation()... Will ignite fire at index:" + fireFrameIdx + " FireBurningOnAnyTerrain():" + FireBurningOnAnyTerrain() + " ==> timeIdx:" + timeIdx + " Time.time:" + Time.time);

                    igniteFire = true;
                    break;
                }
            }
        }

        if (igniteFire)
        {
            if (fireDates == null || fireFrames == null || fireFrameIdx < 0 || fireFrameIdx >= fireDates.Length || fireFrameIdx >= fireFrames.Count)
            {
                Debug.LogWarning(name + ".UpdateFireIgnition()... Skipping fire with invalid fireFrameIdx:" + fireFrameIdx);
                return;
            }

            Vector3 date = fireDates[fireFrameIdx];
            int fireTimeIdx = fireFrames[fireFrameIdx];

            if (settings.AutoPauseOnFire)                                    // Auto Pause on fire
                pausedAuto = true;

            bool isCentralCoastFire = settings != null && (settings.apiProfile == ScenarioApiProfile.CentralCoast
                                              || settings.apiProfile == ScenarioApiProfile.CentralCoastV3);
            if (!isCentralCoastFire)
            landscapeController.IgniteTerrain(date, timeStep, settings.AutoPauseOnFire, settings.MaxFireLengthInSec, fireFrameIdx);        // Start fire in large landscape only big creek

            if (landscapeController.LandscapeSimulationIsOn())
            {
                for (int i=0; i<cubes.Length; i++)
                {
                    CubeController cube = cubes[i];
                    CubeController sideCube = sideCubes[i];

                    if (cube.simulationOn)
                    {
                        if (usePatchIDsForFire)                                  // Currently OFF since using unsynced simulation data
                        {
                            //if(landscapeController.LandscapeWebSimulationIsOn())    // Added 12-4-24
                            //    landscapeController.LoadPatchesToBurn();             
                            //else
                                landscapeController.CalculatePatchesToBurn();        

                            List<int> patchIDsToBurn = landscapeController.GetPatchesToBurnForDate(date);
                            if (patchIDsToBurn.Contains(cube.patchID))
                            {
                                if (settings.DebugFire)
                                    Debug.Log(name + ".Igniting fire at patchID:" + cube.patchID + " name:" + cube.name + " patchIDsToBurn.Count:" + patchIDsToBurn.Count);

                                cube.IgniteTerrain(fireTimeIdx, false);
                                sideCube.IgniteTerrain(fireTimeIdx, false);
                            }
                            else
                            {
                                if (settings.DebugFire)
                                    Debug.Log("Won't ignite fire at patchID:" + cube.patchID + " name:" + cube.name + " patchIDsToBurn.Count:" + patchIDsToBurn.Count);
                            }
                        }
                        else
                        {
                            if (settings.DebugFire)
                                Debug.Log(cube.name + ".ShouldBurnFireAtDate()? " + cube.ShouldBurnFireOnDate(date) + " date:" + date);
                            //if (cube.ShouldBurnFireOnDate(date))                // Only burn cube if in (manual) list of cubes to burn for fire
                            if (CubeShouldBurn(cube, date, fireTimeIdx))
                            {
                                IgniteCubeFire(cube, fireTimeIdx);

                                if (sideCube.simulationOn)
                                    // sideCube.IgniteTerrain(fireTimeIdx, false);
                                    IgniteCubeFire(sideCube, fireTimeIdx);
                            }
                        }
                    }
                }
            }
            else
            {
                for (int i = 0; i < cubes.Length; i++)
                {
                    CubeController cube = cubes[i];
                    CubeController sideCube = sideCubes[i];

                    if (cube.simulationOn)
                    {
                        if (usePatchIDsForFire)
                        {
                            cube.IgniteTerrain(fireTimeIdx, false);
                        }
                        else
                        {
                            if (DebugLevel(1))
                                Debug.Log(cube.name + ".ShouldBurnFireAtDate()? " + cube.ShouldBurnFireOnDate(date) + " date:" + date);
                            //if (cube.ShouldBurnFireOnDate(date))                // Only burn cube if in (manual) list of cubes to burn for fire
                            if (CubeShouldBurn(cube, date, fireTimeIdx))
                            {
                                // cube.IgniteTerrain(fireTimeIdx, false);
                                IgniteCubeFire(cube, fireTimeIdx);

                                if (sideCube.simulationOn)
                                    // sideCube.IgniteTerrain(fireTimeIdx, false);
                                    IgniteCubeFire(sideCube, fireTimeIdx);
                            }
                        }
                    }
                }
            }

            //if (aggregateCubeController.ShouldBurnFireOnDate(date))
            if (CubeShouldBurn(aggregateCubeController, date, fireTimeIdx))
            {
                // aggregateCubeController.IgniteTerrain(fireTimeIdx, false);                         // Start fire in aggregate cube
                IgniteCubeFire(aggregateCubeController, fireTimeIdx);
                if(aggregateSideCubeController.simulationOn)
                    // aggregateSideCubeController.IgniteTerrain(fireTimeIdx, false);                     // Start fire in aggregate side cube
                    IgniteCubeFire(aggregateSideCubeController, fireTimeIdx);
            }
        }

        foreach (CubeController cube in cubes)          // Check if cube data exists
        {
            if (!cube.DataExists())
            {
                Debug.Log("No data exists for cube: " + cube.name);
                endSimulation = true;
            }
        }

        foreach (CubeController cube in sideCubes)
        {
            if (!cube.DataExists())
            {
                Debug.Log("No data exists for side cube: " + cube.name);
                endSimulation = true;
            }
        }

        if (DebugLevel(1) && debugFrame)
            Debug.Log("UpdateSimulation()... Current Date:" + curDate.ToString() + " timeIdx:" + timeIdx + " endTimeIdx:" + endTimeIdx);
    }

    /// <summary>
    /// Updates the time step increment and adjusts ET particle systems to correspond.
    /// </summary>
    /// <param name="newTimeStep">New time step.</param>
    private void UpdateTimeStep(int newTimeStep, bool updateSlider)
    {
        timeStep = newTimeStep;

        UpdateETSpeed();

        if (updateSlider && timeKnobSlider != null)
        {
            timeKnobSlider.SetValue(timeStep);
        }
    }

    private void UpdateETSpeed()
    {
        if (cubes == null) return;   // cubes not built yet (SpeedSliderCCV3 sets speed before the run starts)
        foreach (CubeController cube in cubes)
        {
            if (cube.simulationOn)
            {
                cube.UpdateETSpeed(timeStep);
            }
        }

        foreach (CubeController cube in sideCubes)
        {
            if (cube.simulationOn)
            {
                cube.UpdateETSpeed(timeStep);
            }
        }

        if (aggregateCubeController.simulationOn)
            aggregateCubeController.UpdateETSpeed(timeStep);
        if (aggregateSideCubeController.simulationOn)
            aggregateSideCubeController.UpdateETSpeed(timeStep);
    }

    /// <summary>
    /// Simulates sunlight changes over the year
    /// </summary>
    private void UpdateLighting()
    {
        UpdateSunTransition();
    }

    #endregion

    #region GUI
    /// <summary>
    /// Draw GUI Layer
    /// </summary>
    private void OnGUI()
    {
        if (paused)
        {
            if (gameStarted)
            {
                if (showResumeButton)
                {
                    if (GUI.Button(new Rect(Screen.width / 2 - 60, Screen.height / 2, 150, 100), "Resume..."))
                    {
                        SetPaused(false);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Updates the UIT ext.
    /// </summary>
    private void UpdateUIText()
    {
        int date = 0;
        try
        {
            string strDate = curDate.ToString().Split('-')[0];
            if (!strDate.Equals(""))
                date = int.Parse(strDate);
            else
            {
                Debug.Log("UpdateUIText()... Incorrect Date... curDate:" + curDate.ToString() + " timeIdx:" + timeIdx);
            }
        }
        catch (Exception e)
        {
            Debug.Log("UpdateUIText()... exception:" + e + " >> curDate:" + curDate.ToString());
            if (debugMessages)
            {
                DebugMessage("UpdateUIText()... exception:" + e, true);
            }
        }

        uiTimeline.SetTimelineText(curDate.ToString());
    }

    /// <summary>
    /// Sets the UI hidden state.
    /// </summary>
    /// <param name="newState">If set to <c>true</c> new state.</param>
    public void SetHideUI(bool newState)
    {
        if (DebugLevel(2))
            Debug.Log("SetHideUI()... " + newState);

        hideUI = newState;

        if (hideUI)
        {
            uiObject.SetActive(false);
            uiObjectHidden = true;
        }
        else
        {
            uiObject.SetActive(true);
            uiObjectHidden = false;
        }
    }

    /// <summary>
    /// Shows/hides the UI controls.
    /// </summary>
    public void ShowControls(bool value)
    {
        simulationUICanvas.enabled = value;
        simulationUICanvas.gameObject.SetActive(value);
    }

    private IEnumerator ShowEndButtonInSeconds(float sec)
    {
        yield return new WaitForSeconds(sec);
        endButtonObject.SetActive(true);
    }

    /// <summary>
    /// Shows the data panel.
    /// </summary>
    private void ShowStatistics()
    {
        if (sideBySideMode)
        {
            cubeSBSModeStatsLeft.SetActive(true);
            cubeSBSModeStatsRight.SetActive(true);
            return;
        }

        aggregateCubeController.ShowStatistics();
        foreach (CubeController cube in cubes)
        {
            if (cube.simulationOn)
            {
                cube.ShowStatistics();
            }
        }

        foreach (CubeController cube in sideCubes)
        {
            if (cube.simulationOn)
            {
                cube.ShowStatistics();
            }
        }
    }

    /// <summary>
    /// Hides the data panel.
    /// </summary>
    private void HideStatistics()
    {
        if (sideBySideMode)
        {
            cubeSBSModeStatsLeft.SetActive(false);
            cubeSBSModeStatsRight.SetActive(false);
        }

        aggregateCubeController.HideStatistics();
        foreach (CubeController cube in cubes)
        {
            cube.HideStatistics();
        }
    }

    /// <summary>
    /// Shows the messages panel.
    /// </summary>
    private void ShowMessages()
    {
        uiTimeline.ShowMessages();
        if (messageManager == null)
            return;
        if (messageManager.messagePanel == null)
            return;
        messageManager.messagePanel.SetActive(true);
    }

    /// <summary>
    /// Hides the data panel.
    /// </summary>
    private void HideMessages()
    {
        uiTimeline.HideMessages();
        if (messageManager == null)
            return;
        if (messageManager.messagePanel == null)
            return;
        messageManager.messagePanel.SetActive(false);
    }

    #endregion

    #region Timeline
    /// <summary>
    /// Sets the time position from selected timeline year.
    /// </summary>
    /// <param name="selectedYearIdx">Selected year index.</param>
    private void SetTimePosition(int selectedYearIdx)
    {
        timeIdx = GetTimeIdxForDay(1, 1, selectedYearIdx + simulationStartYear);        // Go to selected year 
        if (timeIdx < 0)
            timeIdx = GetMaxValidTimeIdx();
        ClampTimeIdxToSimulationBounds(false);

        if (DebugLevel(1))
            Debug.Log(name+".SetTimePosition()... selectedYearIdx:" + selectedYearIdx + " new timeIdx:" + timeIdx);
        
        foreach (CubeController cube in cubes)
        {
            if (cube.simulationOn)
            {
                cube.RebuildVegetationAtTime(timeIdx);
            }
        }

        aggregateCubeController.RebuildVegetationAtTime(timeIdx);
        aggregateSideCubeController.RebuildVegetationAtTime(timeIdx);
        landscapeController.ResetBurntState();
        landscapeController.UpdateLandscape(timeIdx, GetCurrentYear(), GetCurrentMonth(), GetCurrentDayInMonth(), timeStep, pausedAuto);
    }

    private void HandleTimelineClick()
    {
        if (uiTimeline == null || uiTimeline.clickedID < 0)
            return;

        if (uiTimeline.clickedID <= simulationEndYear - simulationStartYear)
            SetTimePosition(uiTimeline.clickedID);

        uiTimeline.clickedID = -1;
    }
    
    public int GetTimeIdx()
    {
        return timeIdx;
    }

    /// <summary>
    /// Gets time index associated with given day, month and year.
    /// </summary>
    /// <returns>The time index for day.</returns>
    /// <param name="day">Day.</param>
    /// <param name="month">Month.</param>
    /// <param name="year">Year.</param>
    private int GetTimeIdxForDay(int day, int month, int year)      // TO DO: Use API
    {
        int idx = 0;

        if (dataDates == null || dataDates.Count == 0)
        {
            Debug.LogWarning("GetTimeIdxForDay()... No dates are loaded.");
            return 0;
        }

        DateModel check = dataDates[0];
        int curYear = check.year;
        int curMonth = check.month;
        int curDay = check.day;

        while (day != curDay || month != curMonth || year != curYear)
        {
            idx++;

            if (idx >= dataDates.Count)
            {
                Debug.Log("GetTimeIdxForDay()... Couldn't find time index for day:" + day + " month:" + month + " year:" + year);
                return -1;
            }

            check = dataDates[idx];

            curYear = check.year;
            curMonth = check.month;
            curDay = check.day;
        }

        //string[] curDateFields = dataDates[idx].Split('-');            // Save data file headings
        //int curYear = int.Parse(curDateFields[0]);
        //int curMonth = int.Parse(curDateFields[1]);
        //int curDay = int.Parse(curDateFields[2]);

        //while (day != curDay || month != curMonth || year != curYear)
        //{
        //    idx++;

        //    if (idx >= dataDates.Length)
        //    {
        //        Debug.Log("GetTimeIdxForDay()... Couldn't find time index for day:" + day + " month:" + month + " year:" + year);
        //        break;
        //    }

        //    curDateFields = dataDates[idx].Split('-');        // Save data file headings
        //    curYear = int.Parse(curDateFields[0]);
        //    curMonth = int.Parse(curDateFields[1]);
        //    curDay = int.Parse(curDateFields[2]);
        //}



        return idx;
    }

    /// <summary>
    /// Gets day of year for given month, day pair.
    /// </summary>
    /// <param name="month">Month.</param>
    /// <param name="day">Day.</param>
    private int GetDayOfYear(int month, int day, int year)
    {
        return new DateTime(year, month, day).DayOfYear;
    }

    /// <summary>
    /// Handles time slider input.
    /// </summary>
    /// <param name="newValue">New value.</param>
    public void HandleTimeSliderInput(int newValue)
    {
        UpdateTimeStep(newValue, false);
    }

    /// <summary>
    /// Gets the current day of year.                                       // -- CHECK FOR VALID INDEX
    /// </summary>
    /// <returns>The current day of year.</returns>
    private int GetCurrentDayOfYear()
    {
        int safeTimeIdx = GetClampedTimeIdx();
        if (safeTimeIdx >= 0 && safeTimeIdx < dataDates.Count)
        {
            //string[] curDateFields = dataDates[timeIdx].Split('-');            // Save data file headings
            //int curYear = int.Parse(curDateFields[0]);
            //int curMonth = int.Parse(curDateFields[1]);
            //int curDay = int.Parse(curDateFields[2]);

            int curYear = dataDates[safeTimeIdx].year;
            int curMonth = dataDates[safeTimeIdx].month;
            int curDay = dataDates[safeTimeIdx].day;

            return GetDayOfYear(curMonth, curDay, curYear);
        }

        Debug.Log(name + "GetCurrentDayOfYear()... Failed!  timeIdx: " + timeIdx + " dataDatesCube1.Length:" + dataDates.Count + " endTimeIdx:" + endTimeIdx);
        if (debugMessages)
            DebugMessage(name + "GetCurrentDayOfYear()... Failed!  timeIdx: " + timeIdx + " dataDatesCube1.Length:" + dataDates.Count + " endTimeIdx:" + endTimeIdx, true);

        return 1;
    }

    /// <summary>
    /// Gets the current day in current month.
    /// </summary>
    /// <returns>The current day in month.</returns>
    private int GetCurrentDayInMonth()
    {
        int safeTimeIdx = GetClampedTimeIdx();
        if (safeTimeIdx < 0 || safeTimeIdx >= dataDates.Count)
        {
            Debug.Log("GetCurrentDayInMonth()... ERROR... no valid date for timeIdx:" + timeIdx);
            return -1;
        }

        return dataDates[safeTimeIdx].day;
    }

    /// <summary>
    /// Gets the current month.
    /// </summary>
    /// <returns>The current month.</returns>
    private int GetCurrentMonth()
    {
        int safeTimeIdx = GetClampedTimeIdx();
        if (safeTimeIdx < 0 || safeTimeIdx >= dataDates.Count)
        {
            Debug.Log("GetCurrentMonth()... ERROR... no valid date for timeIdx:" + timeIdx);
            return -1;
        }

        return dataDates[safeTimeIdx].month;
    }

    /// <summary>
    /// Gets the current year.
    /// </summary>
    /// <returns>The current year.</returns>
    private int GetCurrentYear()
    {
        int safeTimeIdx = GetClampedTimeIdx();
        if (safeTimeIdx < 0 || safeTimeIdx >= dataDates.Count)
        {
            Debug.Log("GetCurrentYear()... ERROR... no valid date for timeIdx:" + timeIdx);
            return -1;
        }

        return dataDates[safeTimeIdx].year;
    }

    public int GetEndTimeIdx()
    {
        return endTimeIdx;
    }

    private int GetMaxValidTimeIdx()
    {
        if (dataDates == null || dataDates.Count == 0)
            return 0;

        return Mathf.Clamp(endTimeIdx, 0, dataDates.Count - 1);
    }

    private int GetClampedTimeIdx()
    {
        if (dataDates == null || dataDates.Count == 0)
            return 0;

        return Mathf.Clamp(timeIdx, 0, GetMaxValidTimeIdx());
    }

    private bool IsValidTimeIdx(int idx)
    {
        return dataDates != null && dataDates.Count > 0 && idx >= 0 && idx <= GetMaxValidTimeIdx();
    }

    private bool ClampTimeIdxToSimulationBounds(bool pauseAtEnd)
    {
        if (dataDates == null || dataDates.Count == 0)
            return false;

        int clampedTimeIdx = Mathf.Clamp(timeIdx, 0, GetMaxValidTimeIdx());
        bool changed = clampedTimeIdx != timeIdx;
        timeIdx = clampedTimeIdx;

        if (pauseAtEnd && timeIdx >= GetMaxValidTimeIdx() && !paused)
        {
            SetPaused(true);
            pausedAuto = false;
        }

        return changed;
    }

    #endregion

    #region Controls
    /// <summary>
    /// Sets the paused state.
    /// </summary>
    /// <param name="newState">If set to <c>true</c> new state.</param>
    public void SetPaused(bool newState)
    {
        paused = newState;

        endButtonObject.SetActive(!newState);
        seasonsToggleObject.SetActive(!newState);
        flyCameraButtonObject.SetActive(!newState);
        if(cubesToggleObject)
            cubesToggleObject.SetActive(!newState);

        foreach (CubeController cube in cubes)
        {
            if (cube.simulationOn)
            {
                if (paused)
                    cube.UpdateETSpeed(0);
                else
                    cube.UpdateETSpeed(timeStep);
            }
        }

        if (aggregateCubeController.simulationOn)
        {
            if (paused)
                aggregateCubeController.UpdateETSpeed(0);
            else
                aggregateCubeController.UpdateETSpeed(timeStep);
        }

        foreach (CubeController cube in sideCubes)
        {
            if (cube.simulationOn)
            {
                if (paused)
                    cube.UpdateETSpeed(0);
                else
                    cube.UpdateETSpeed(timeStep);
            }
        }

        if (aggregateSideCubeController.simulationOn)
        {
            if (paused)
                aggregateCubeController.UpdateETSpeed(0);
            else
                aggregateCubeController.UpdateETSpeed(timeStep);
        }

        uiTimelineObject.SetActive(!newState);
    }

    /// <summary>
    /// Sets the display ET state.
    /// </summary>
    /// <param name="newState">If set to <c>true</c> new state.</param>
    public void SetDisplayET(bool newState)
    {
        displayET = newState;
        foreach(CubeController cube in cubes)
        {
            cube.SetDisplayET(newState);
        }
        foreach (CubeController cube in sideCubes)
        {
            cube.SetDisplayET(newState);
        }
        
        aggregateCubeController.SetDisplayET(newState);
        aggregateSideCubeController.SetDisplayET(newState);
    }

    /// <summary>
    /// Toggles the data display.
    /// </summary>
    public void ToggleShowControls(GameObject toggleObject)
    {
        Toggle toggle = toggleObject.GetComponent<Toggle>();
        bool state = toggle.isOn;
        showControls = state;
        ShowControls(showControls);
    }

    /// <summary>
    /// Updates the data display based on the "Show Model" toggle state.
    /// </summary>
    public void UpdateModelDisplayFromToggle()
    {
        if (showModelDataToggleObject == null) return;   // hidden in CC V3 (no model-data display)

        Toggle toggle = showModelDataToggleObject.GetComponent<Toggle>();
        bool state = toggle.isOn;
        displayModel = state;

        if (forceHideModel)
            return;

        if (displayModel)
            ShowStatistics();
        else
            HideStatistics();
    }

    public List<DateModel> GetDates()
    {
        return dataDates;
    }

    public int GetDateIdxForDate(int year, int month, int day)
    {
        if(year > 0 && month > 0 && day > 0)
        {
            int idx;
            if (dateLookup != null && dateLookup.TryGetValue(new Vector3(year, month, day), out idx))
                return idx;

            Debug.LogWarning("GetDateIdxForDate()... No date index found for year:" + year + " month:" + month + " day:" + day);
            return -1;
        }
        else
        {
            Debug.Log("GetDateIdxForDate()... ERROR: year / month / day cannot be zero!");
            return -1;
        }
    }

    public int GetLastDateYear()
    {
        return dataDates[dataDates.Count - 1].year;
    }

    public int GetLastTimeIdx()
    {
        return dataDates[dataDates.Count - 1].id;
    }

    /// <summary>
    /// Returns whether model (graphs) is currently displayed
    /// </summary>
    /// <returns></returns>
    public bool DisplayModel()
    {
        return displayModel;
    }

    /// <summary>
    /// Toggles the data display.
    /// </summary>
    public void ToggleStoryMode(GameObject toggleObject)
    {
        Toggle toggle = toggleObject.GetComponent<Toggle>();
        bool state = toggle.isOn;

        storyMode = state;

        if (storyMode)
            ShowMessages();
        else
            HideMessages();
    }

    /// <summary>
    /// Toggles the cube display.
    /// </summary>
    /// <param name="toggleObject">Toggle object.</param>
    public void ToggleCubeDisplay(GameObject toggleObject)
    {
        if (!CubesAreAnimating())
        {
            Toggle toggle = toggleObject.GetComponent<Toggle>();
            bool state = toggle.isOn;

            Debug.Log("ToggleCubeDisplay()... No cubes are animating... new state:" + state);

            displayCubes = state;

            if (displayCubes)
                ShowCubes(false);
            else
                HideCubes(false, -1, true);
        }
    }

    private void ShowCubes(bool immediate)
    {
        StartTrackedCoroutine(ActivateCubes(false, true, 0f));
    }

    /// <summary>
    /// Activates the cube objects
    /// </summary>
    /// <param name="immediate">Whether to activate the cubes immediately</param>
    /// <param name="show">Whether to show cubes (true) or activate out of view (false)</param>
    /// <param name="afterSeconds">Seconds to wait before activating cubes</param>
    private IEnumerator ActivateCubes(bool immediate, bool show, float afterSeconds)
    {
        yield return new WaitForSeconds(afterSeconds);

        if (immediate)
        {
            if(!show)
                MoveCubesOutOfView();
            else
                MoveCubesIntoView();

            aggregateCubeController.cubeObject.SetActive(true);
            cubes[0].cubeObject.SetActive(true);
            cubes[1].cubeObject.SetActive(true);
            cubes[2].cubeObject.SetActive(true);
            cubes[3].cubeObject.SetActive(true);
            cubes[4].cubeObject.SetActive(true);
        }
        else
        {
            foreach (CubeController cube in cubes)
            {
                if (landscapeController.LandscapeSimulationIsOn())
                {
                    if (cube.patchID != -1)
                    {
                        cube.StartAnimation(new Vector3(0, 0, 0), cube.defaultPosition, CubeController.CubeAnimationType.grow);
                    }
                }
                else
                {
                    cube.StartAnimation(new Vector3(0, 0, 0), cube.defaultPosition, CubeController.CubeAnimationType.grow);
                }
            }

            aggregateCubeController.StartAnimation(aggregateCubeController.defaultPosition, aggregateCubeController.defaultPosition, CubeController.CubeAnimationType.grow);

            MoveCubesIntoView();
        }
    }

    private void MoveCubesOutOfView()
    {
        cubesObject.transform.position = new Vector3(10000f, 10000f, 10000f);
        cubesOutOfView = true;
    }

    private void MoveCubesIntoView()
    {
        cubesObject.transform.position = cubesObjectOrigPosition;
        cubesOutOfView = false;
    }

    /// <summary>
    /// Hides the cubes.
    /// </summary>
    private void HideCubes(bool immediate, int exceptCube, bool hideAggregate)
    {
        if(hideAggregate)
            aggregateCubeController.cubeObject.SetActive(false);

        for(int i=0; i<5; i++)
        {
            if(i != exceptCube)
            {
                cubes[i].cubeObject.SetActive(false);
            }
        }

        if (!immediate && gameInitialized)   
        {
            for (int i = 0; i < 5; i++)              
            {
                if (i == exceptCube)
                    continue;

                CubeController cube = cubes[i];

                if (landscapeController.LandscapeSimulationIsOn())
                {
                    if (cube.patchID != -1)
                    {
                        cube.StartAnimation(cube.defaultPosition, new Vector3(0, 0, 0), CubeController.CubeAnimationType.shrink);
                    }
                }
                else
                {
                    cube.StartAnimation(cube.defaultPosition, new Vector3(0, 0, 0), CubeController.CubeAnimationType.shrink);
                }
            }

            // FIX?
            //if(hideAggregate)
            //    aggregateCubeController.StartAnimation(aggregateCubeController.defaultPosition, aggregateCubeController.defaultPosition, CubeController.CubeAnimationType.shrink);
        }
    }

    /// <summary>
    /// Hides the cubes.
    /// </summary>
    private void HideSideCubes()
    {
        for (int i = 0; i < 5; i++)
          {
              sideCubes[i].cubeObject.SetActive(false);
              sideCubes[i].gameObject.SetActive(false);   // also hide the side cube's outer object
          }

          aggregateSideCubeController.cubeObject.SetActive(false);
          aggregateSideCubeController.gameObject.SetActive(false);
    }

    private void EnableControls(bool state)
    {
        //controlsUICanvas.enabled = state;

        if (controlsList == null)
            Debug.Log("EnableControls()... ERROR controlsList NULL!");
        else foreach (GameObject obj in controlsList)
        {
            if (obj == null)
                Debug.Log("EnableControls()... ERROR obj NULL!");
            else
                obj.SetActive(state);
        }
    }

    #endregion

    #region Resetting
    /// <summary>
    /// Reset camera zoom
    /// </summary>
    public void ResetCameraZoom()
    {
        sideBySideModeToggleObject.SetActive(true);
        zoomOutButtonObject.SetActive(false);
        CameraController camControl = sceneCamera.GetComponent<CameraController>() as CameraController;
        camControl.StartResetZoom();

        UpdateModelDisplayFromToggle();
    }

    public void SetSideByToggleActive(bool state)
    {
        cameraWantsModeToggles = state;
        sideBySideModeToggleObject.SetActive(state);
        // The different-cubes toggle follows the SAME camera states as side-by-side, but only appears on levels that use it.
        if (differentCubesModeToggleObject != null)
            differentCubesModeToggleObject.SetActive(state && differentCubesModeAllowed);
    }

    public void SetSideBySideAllowed(bool allowed)
    {
        if (sideBySideModeToggleObject == null) return;
        if (!IsCentralCoastV3()) return;   // BigCreek: never touch the toggle
        var tgl = sideBySideModeToggleObject.GetComponent<UnityEngine.UI.Toggle>();
        if (tgl != null) tgl.interactable = allowed;   // grey (Disabled Color) when the level forbids side-by-side
    }

    public void SetDifferentCubesAllowed(bool allowed)
    {
        differentCubesModeAllowed = allowed;
        if (differentCubesModeToggleObject == null) return;
        if (!IsCentralCoastV3()) return;   // BigCreek: never touch the toggle
        // Show only at the zone overview (camera) AND when this level uses the mode; hidden otherwise.
        differentCubesModeToggleObject.SetActive(cameraWantsModeToggles && allowed);
    }

    // The two mode toggles are mutually exclusive (no ToggleGroup object): turning one on turns the other
    // off. Both off = normal single-cube zoom. Wire each toggle's On Value Changed (dynamic bool) here.
    private bool suppressToggleCallback = false;   // guard so turning one off in code doesn't re-fire this

    public void OnSideBySideToggle(bool isOn)
    {
        if (suppressToggleCallback) return;
        if (isOn && differentCubesModeToggleObject != null)
        {
            var other = differentCubesModeToggleObject.GetComponent<UnityEngine.UI.Toggle>();
            if (other != null && other.isOn) { suppressToggleCallback = true; other.isOn = false; suppressToggleCallback = false; }
        }
    }

    public void OnDifferentCubesToggle(bool isOn)
    {
        if (suppressToggleCallback) return;
        if (isOn && sideBySideModeToggleObject != null)
        {
            var other = sideBySideModeToggleObject.GetComponent<UnityEngine.UI.Toggle>();
            if (other != null && other.isOn) { suppressToggleCallback = true; other.isOn = false; suppressToggleCallback = false; }
        }
        if (!isOn) ResetDifferentCubesSelection();   // turning the mode off clears any pending pick
    }

    // ---- Mode 1: different cubes in the same scenario ----
    // True while the "different cubes" toggle is on (CC V3 only).
    public bool DifferentCubesModeOn()
    {
        if (differentCubesModeToggleObject == null) return false;
        var tgl = differentCubesModeToggleObject.GetComponent<UnityEngine.UI.Toggle>();
        return tgl != null && tgl.isOn;
    }

    private int diffFirstZone = -1;    // first picked cube idx (-2 = none)
    private const int NoPick = -2;
    public float differentCubesOffset = 80f;   // X spacing: second cube sits this far to the -X of the first
    public Color diffSelectedColor = Color.yellow;   // mode 1: picked cube's name color (adjust in Inspector)
    public Color diffNormalColor   = Color.white;    // mode 1: unpicked cube's name color
    private bool differentCubesActive = false; // true once two cubes are being compared
    private int diffSecondZone = NoPick;        // second picked cube (the moved one)
    private Vector3 diffSecondOrigPos;          // second cube's original position (restored on exit)

    // Called by CameraController_CCV3 when a cube is clicked while mode 1 is on.
    public void HandleDifferentCubesClick(int cubeIdx)
    {
        if (cubeIdx < 0 || cubeIdx >= cubes.Length || cubes[cubeIdx] == null) return;   // zones only (skip aggregate)
        if (differentCubesActive) return;   // already comparing; ignore extra clicks until exit

        if (diffFirstZone == cubeIdx)       // clicking the same cube again cancels it
        {
            cubes[cubeIdx].SetLabelHighlight(false, diffSelectedColor, diffNormalColor);   // un-highlight
            diffFirstZone = NoPick;
            return;
        }

        if (diffFirstZone < 0)
        {
            diffFirstZone = cubeIdx;         // first pick; camera moves via CameraController_CCV3
            cubes[cubeIdx].SetLabelHighlight(true, diffSelectedColor, diffNormalColor);    // highlight the first pick
        }
        else
        {
            cubes[cubeIdx].SetLabelHighlight(true, diffSelectedColor, diffNormalColor);    // highlight the second pick too
            EnterDifferentCubesCompare(diffFirstZone, cubeIdx);
        }
    }

    private void EnterDifferentCubesCompare(int firstIdx, int secondIdx)
    {
        differentCubesActive = true;
        diffSecondZone = secondIdx;

        // Move the second cube next to the first (to its -X, same as mode-2 side cube placement).
        diffSecondOrigPos = cubes[secondIdx].transform.position;
        Vector3 pos = cubes[firstIdx].transform.position;
        pos.x -= differentCubesOffset;
        cubes[secondIdx].transform.position = pos;

        // Mode 1 has its own canvas + graphs (independent from mode 2). One scenario for both cubes,
        // so the global scenario dropdown drives both graphs (refreshed in OnScenarioChanged).
        if (differentCubesCanvas != null) differentCubesCanvas.enabled = true;
        if (zoneGraph != null) zoneGraph.HideGraph();

        if (cameraController != null) cameraController.zoomOutLocked = false;   // allow exit
        SetZoomOutButtonActive(true);   // enable the zoom-out button so the player can leave the comparison

        HideAllCubeLabels();   // comparing two cubes now -> hide the name labels (like a normal zoom-in)

        // Both cubes are real, current-scenario, already grown -> graphs are instant.
        if (diffGraphLeft  != null) diffGraphLeft.ShowCube(cubes[firstIdx]);
        if (diffGraphRight != null) diffGraphRight.ShowCube(cubes[secondIdx]);
    }

    // Exit mode 1: move the second cube back, hide graphs.
    public void ExitDifferentCubesCompare()
    {
        if (!differentCubesActive) return;
        if (diffSecondZone >= 0 && diffSecondZone < cubes.Length && cubes[diffSecondZone] != null)
            cubes[diffSecondZone].transform.position = diffSecondOrigPos;

        // Clear both cubes' name highlights.
        if (diffFirstZone  >= 0 && diffFirstZone  < cubes.Length && cubes[diffFirstZone]  != null)
            cubes[diffFirstZone].SetLabelHighlight(false, diffSelectedColor, diffNormalColor);
        if (diffSecondZone >= 0 && diffSecondZone < cubes.Length && cubes[diffSecondZone] != null)
            cubes[diffSecondZone].SetLabelHighlight(false, diffSelectedColor, diffNormalColor);

        if (diffGraphLeft  != null) diffGraphLeft.HideGraph();
        if (diffGraphRight != null) diffGraphRight.HideGraph();
        if (differentCubesCanvas != null) differentCubesCanvas.enabled = false;

        differentCubesActive = false;
        diffFirstZone = NoPick;
        diffSecondZone = NoPick;
    }

    public bool DifferentCubesActive() { return differentCubesActive; }
    public int DifferentCubesFirst()  { return diffFirstZone; }

    public void ResetDifferentCubesSelection()
    {
        if (differentCubesActive) ExitDifferentCubesCompare();
        diffFirstZone = NoPick;
    }


    public bool IsCentralCoastV3()
    {
        return settings != null && settings.apiProfile == ScenarioApiProfile.CentralCoastV3;
    }

    [Header("CC V3 immersive view")]
    [SerializeField] private GameObject immersiveButtonObject;   // shown only at a single-cube view; enters eye-level immersive

    // Immersive button stays visible; it's greyed (interactable=false) unless we're at a single-cube view.
    public void SetImmersiveButtonActive(bool state)
    {
        if (immersiveButtonObject == null) return;
        immersiveButtonObject.SetActive(true);
        var btn = immersiveButtonObject.GetComponent<UnityEngine.UI.Button>();
        if (btn != null) btn.interactable = state;
    }

    // Wire this to the Immersive button's OnClick.
    public void OnImmersiveButton()
    {
        var cc = (cameraController != null) ? cameraController as CameraController_CCV3 : null;
        if (cc != null) cc.EnterImmersive();
    }

    public void SetZoomOutButtonActive(bool state)
    {
        if (zoomOutButtonObject == null) return;

        if (!IsCentralCoastV3())
        {
            zoomOutButtonObject.SetActive(state);   // BigCreek: original show/hide, unchanged
            return;
        }

        // CC V3 only: always visible; grey (interactable) when not usable, respecting the level's zoom-out lock.
        zoomOutButtonObject.SetActive(true);
        var btn = zoomOutButtonObject.GetComponent<UnityEngine.UI.Button>();
        if (btn != null)
            btn.interactable = state && !(cameraController != null && cameraController.zoomOutLocked);
    }

    // Called by CameraController when the camera zooms into a cube. In Quest mode
    // this points the zone graph at that cube; a no-op when there is no zone graph
    public void OnZoomedIntoCube(int cubeIdx)
    {
        if (zoneGraph == null) return;
        if (cubeIdx >= 0 && cubes != null && cubeIdx < cubes.Length && cubes[cubeIdx] != null)
            graphedCube = cubes[cubeIdx];
        else if (aggregateCubeController != null)
            graphedCube = aggregateCubeController;
        else
            graphedCube = null;

        Debug.Log("[GRAPHCUBE] OnZoomedIntoCube cubeIdx=" + cubeIdx + " -> graphedCube=" + (graphedCube != null ? graphedCube.name : "null"));
        if (graphedCube != null) zoneGraph.ShowCube(graphedCube);
        else                     zoneGraph.HideGraph();
    }

    // Called by CameraController on zoom-out; hides the Quest zone graph.
    public void OnZoomedOut()
    {
        if (zoneGraph != null) zoneGraph.HideGraph();
    }

    // Moves the camera to the ZoneCube overview state (Quest Level 3 opening view).
    public void ShowZoneCubeView()
    {
        if (zoneGraph != null) zoneGraph.HideGraph();
        CameraController cc = (sceneCamera != null) ? sceneCamera.GetComponent<CameraController>() : null;
        if (cc != null) cc.GoToZoneCubeView();
        SetSideByToggleActive(true);   // show the side-by-side toggle at the zone overview (L3)
        ShowAllCubeLabels();           // zone overview: show cube names (so the player can pick zones)
        SetImmersiveButtonActive(false);   // grey the immersive button at the overview (no single cube selected)
    }

    // Cube name labels: shown at the zone overview, hidden when zoomed into a single cube.
    public void ShowAllCubeLabels()
    {
        if (cubes != null) foreach (var c in cubes) if (c != null) c.ShowLabel();
    }

    public void HideAllCubeLabels()
    {
        if (cubes != null) foreach (var c in cubes) if (c != null) c.HideLabel();
    }

    public void ForceHideModel(bool state)
    {
        forceHideModel = state;

        if (forceHideModel)
            HideStatistics();
        else if(displayModel)
            ShowStatistics();
    }

    /// <summary>
    /// Reset fire managers
    /// </summary>
    public void ResetFireManagers()
    {
        if (settings != null && !settings.FireEnabled)
            return;

        aggregateCubeController.GetFireManager().Reset();
        foreach (CubeController cube in cubes)
        {
            cube.ResetFireManager();
        }
        foreach (CubeController cube in sideCubes)
        {
            cube.ResetFireManager();
        }

        SetupFires();
    }

    /// <summary>
    /// Resets the simulation.
    /// </summary>
    public void EndSimulationRun()
    {
        if (DebugLevel(1))
            Debug.Log("EndSimulationRun()...  dailyTimeIdx: " + timeIdx + " endTimeIdx:" + endTimeIdx);

        timeIdx = 0;
        gameStarted = false;
        hideUI = false;                    // UI hidden state
        SetPaused(true);

        landscapeController.ResetSnow(false);
        landscapeController.SetSnowVisibility(false);

        CameraController camControl = sceneCamera.GetComponent<CameraController>() as CameraController;
        camControl.ResetPosition();             // Reset camera position immediately
        zoomOutButtonObject.SetActive(false);

        showControlsToggleObject.GetComponent<Toggle>().isOn = true;
        if (showModelDataToggleObject != null) showModelDataToggleObject.GetComponent<Toggle>().isOn = false;   // hidden in CC V3
        sideBySideModeToggleObject.GetComponent<Toggle>().isOn = false;
        flyCameraButtonObject.GetComponent<Toggle>().isOn = false;
        if(cubesToggleObject)
            cubesToggleObject.GetComponent<Toggle>().isOn = true;
        camControl.SetCameraFlyMode(false);

        UpdateModelDisplayFromToggle();

        uiTimeline.ClearTimeline();
        uiTimeline.ResetTimeline();

        messageManager.ClearMessages();
        messageManager.ClearLabels();

        ResetCubes();
        HideCubes(true, -1, true);
        HideSideCubes();
        if (!settings.BuildForWeb && Application.platform != RuntimePlatform.WebGLPlayer)
            ResetFireManagers();

        pauseButtonObject.SetActive(false);
        if (warmingKnobSlider != null) warmingKnobSlider.respondToUser = true;

        setupUICanvas.enabled = true;
        simulationUICanvas.enabled = true;
        EnableControls(false);
        //controlsUICanvas.enabled = false;
        sideBySideCanvas.enabled = false;
        ShowLoadingCanvas(false);
        ShowLoadingText(false);

        introPanel.SetActive(true);

        endSimulation = false;
    }

    /// <summary>
    /// Resets the cubes.
    /// </summary>
    private void ResetCubes()
    {
        if (sideBySideMode)
            ExitSideBySideMode(true);

        aggregateCubeController.ResetCube();
        aggregateSideCubeController.ResetCube();
        foreach (CubeController cube in cubes)
        {
            cube.ResetCube();
        }
        foreach (CubeController cube in sideCubes)
        {
            cube.ResetCube();
        }
    }

    private void ResetCubeSnow()
    {
        aggregateCubeController.ResetSnow();
        aggregateSideCubeController.ResetSnow();

        foreach (CubeController cube in cubes)
        {
            cube.ResetSnow();
        }

        foreach (CubeController cube in sideCubes)
        {
            cube.ResetSnow();
        }
    }

    /// <summary>
    /// Sets Side-By-Side Warming Level for Original (Left) or Compared (Right) Cube
    /// </summary>
    /// <param name="newIdx"></param>
    /// <param name="newDegrees"></param>
    /// <param name="isComparedCube"></param>
    public void SetSBSWarmingLevel(int newIdx, int newDegrees, bool isComparedCube)
    {
        if(DebugLevel(1))
            Debug.Log("SetSBSWarmingLevel()... newIdx: " + newIdx + " newDegrees:" + newDegrees);

        CubeController cube;
        if (sbsIdx == -1)
            cube = aggregateCubeController;
        else
            cube = cubes[sbsIdx];

        CubeController sideCube;
        if (sbsIdx == -1)
            sideCube = aggregateSideCubeController;
        else
            sideCube = sideCubes[sbsIdx];

        if (isComparedCube)
        {
            if (newIdx == sideCube.GetWarmingIdx())
                return;

            sideCube.ResetCube();
            sideCube.SetWarmingIdx(newIdx);
            sideCube.StartSimulation(timeIdx, timeStep);
        }
        else
        {
            if (newIdx == cube.GetWarmingIdx())
                return;

            cube.ResetCube();
            cube.SetWarmingIdx(newIdx);
            cube.StartSimulation(timeIdx, timeStep);
        }
    }

    #endregion

    #region Data
    /// <summary>
    /// Gets combined vegetation amount.
    /// </summary>
    /// <returns>The vegetation amount.</returns>
    private float GetVegetationAmount()
    {
        float vegetationAmount = 0f;

        vegetationAmount += cubes[0].GetTreeCarbonAmountVisualized();
        vegetationAmount += cubes[1].GetTreeCarbonAmountVisualized();
        vegetationAmount += cubes[2].GetTreeCarbonAmountVisualized();
        vegetationAmount += cubes[3].GetTreeCarbonAmountVisualized();
        vegetationAmount += cubes[4].GetTreeCarbonAmountVisualized();

        return vegetationAmount;
    }

    /// <summary>
    /// Gets combined carbon amount represented by root heights for trees in all cubes.
    /// </summary>
    /// <returns>The roots carbon amount.</returns>
    private float GetCombinedRootsYCarbon()
    {
        float rootsAmount = 0f;

        rootsAmount += cubes[0].GetRootsCarbonVisualized();
        rootsAmount += cubes[1].GetRootsCarbonVisualized();
        rootsAmount += cubes[2].GetRootsCarbonVisualized();
        rootsAmount += cubes[3].GetRootsCarbonVisualized();
        rootsAmount += cubes[4].GetRootsCarbonVisualized();

        return rootsAmount;
    }
    #endregion

    #region Fire
    /// <summary>
    /// Checks whether a fire is burning on cubes or large landscape.
    /// </summary>
    /// <returns><c>true</c>, if fire is burning, <c>false</c> otherwise.</returns>
    private bool FireBurningOnAnyTerrain()
    {
        foreach (CubeController cube in cubes)              // Check if cube(s) are still burning
        {
            if (cube.IsBurning())
                return true;
        }

        foreach (CubeController cube in sideCubes)
        {
            if (cube.IsBurning())
                return true;
        }

        if (aggregateCubeController.IsBurning())
            return true;
        if (aggregateSideCubeController.IsBurning())
            return true;

        if (landscapeController.IsBurning())
            return true;

        return false;
    }

    /// <summary>
    /// Checks whether a fire is burning on cubes or large landscape.
    /// </summary>
    /// <returns><c>true</c>, if fire is burning, <c>false</c> otherwise.</returns>
    private bool FireBurningOnCubes()
    {
        foreach (CubeController cube in cubes)              // Check if cube(s) are still burning
        {
            if (cube.IsBurning())
                return true;
        }

        foreach (CubeController cube in sideCubes)
        {
            if (cube.IsBurning())
                return true;
        }

        if (aggregateCubeController.IsBurning())
            return true;
        if (aggregateSideCubeController.IsBurning())
            return true;
        
        return false;
    }

    /// <summary>
    /// Checks whether a fire is burning on large landscape.
    /// </summary>
    /// <returns><c>true</c>, if fire is burning, <c>false</c> otherwise.</returns>
    private bool FireBurningOnLandscape()
    {
        if (landscapeController.IsBurning())
            return true;

        return false;
    }
    #endregion

    #region Animation
    /// <summary>
    /// Cubeses the are animating.
    /// </summary>
    /// <returns><c>true</c>, if are animating was cubesed, <c>false</c> otherwise.</returns>
    private bool CubesAreAnimating()
    {
        foreach (CubeController cube in cubes)
        {
            if (cube.animating)
            {
                return true;
            }
        }
        foreach (CubeController cube in sideCubes)
        {
            if (cube.animating)
            {
                return true;
            }
        }

        if (aggregateCubeController.animating || aggregateSideCubeController.animating)
            return true;
        else
            return false;
    }

    public int GetTimeStep()
    {
        return timeStep;
    }

    #endregion

    #region Environment
    /// <summary>
    /// Updates the sun angle based on current day in year.
    /// </summary>
    private void InitSunTransition()
    {
        /* Set gameStarting sun transition direction */
        if (simulationStartMonth == 6)
        {
            if (simulationStartDay <= 21)
                sunTransitionDirection = -1;
            else
                sunTransitionDirection = 1;
        }
        else if (simulationStartMonth == 12)
        {
            if (simulationStartDay <= 21)
                sunTransitionDirection = 1;
            else
                sunTransitionDirection = -1;
        }
        else if (simulationStartMonth > 6)
        {
            sunTransitionDirection = 1;
        }
        else if (simulationStartMonth < 6)
        {
            sunTransitionDirection = -1;
        }

        UpdateSunTransition();
    }

    /// <summary>
    /// Updates the sun transition.
    /// </summary>
    private void UpdateSunTransition()
    {
        int curDayOfYear = GetCurrentDayOfYear();
        float newAltitudeAngle = 0f, newAzimuthAngle = 0f;
        float newSunIntensity = 0f;

        int month = GetCurrentMonth();
        int day = GetCurrentDayInMonth();
        int year = GetCurrentYear();

        if (month == -1)
            return;

        if (sunTransitionDirection == 1)                    // Summer to Winter Transition
        {
            int pos;
            if (month < 6)
                pos = curDayOfYear + sunTransitionEnd + 10;
            else
                pos = curDayOfYear - sunTransitionStart;

            float dist = (float)pos / (float)sunTransitionLength;
            float intensityDist = (float)pos * 2f / (float)sunTransitionLength;

            if (pos < sunTransitionLength)
            {
                newAltitudeAngle = Mathf.Lerp(summerAltitudeAngle, winterAltitudeAngle, dist);
                newAzimuthAngle = Mathf.Lerp(summerAzimuthAngle, winterAzimuthAngle, dist) + 180f;   // Adjust orientation
                if (intensityDist < 1f)
                    newSunIntensity = Mathf.Lerp(summerLightIntensity, winterLightIntensity, intensityDist);
                else
                    newSunIntensity = winterLightIntensity;
            }
            else if (pos == sunTransitionLength)                            // Finished transition to winter
            {
                newAltitudeAngle = winterAltitudeAngle;
                newAzimuthAngle = winterAzimuthAngle + 180f;
                newSunIntensity = winterLightIntensity;

                sunTransitionStart = GetDayOfYear(12, 21, simulationStartYear - 1);       // Last Winter Solstice
                sunTransitionEnd = GetDayOfYear(6, 21, simulationStartYear);              // Next Summer Solstice
                sunTransitionLength = 10 + sunTransitionEnd;

                sunTransitionDirection = -1;
            }
            else if (pos > sunTransitionLength)             // Already gameStarted transition back to summer
            {
                sunTransitionStart = GetDayOfYear(12, 21, simulationStartYear - 1);       // Last Winter Solstice
                sunTransitionEnd = GetDayOfYear(6, 21, simulationStartYear);              // Next Summer Solstice
                sunTransitionLength = 10 + sunTransitionEnd;

                if (month == 12)
                    pos = curDayOfYear - sunTransitionStart;
                else
                    pos = curDayOfYear + 10;

                dist = (float)pos / (float)sunTransitionLength;

                newAltitudeAngle = Mathf.Lerp(winterAltitudeAngle, summerAltitudeAngle, dist);
                newAzimuthAngle = Mathf.Lerp(winterAzimuthAngle, summerAzimuthAngle, dist) + 180f;   // Adjust orientation
                newSunIntensity = Mathf.Lerp(winterLightIntensity, summerLightIntensity, dist);

                sunTransitionDirection = -1;
            }
        }
        else                                                    // Winter to Summer Transition
        {
            int pos;
            if (month == 12)
                pos = curDayOfYear - sunTransitionStart;
            else
                pos = curDayOfYear + 10;

            float dist = (float)pos / (float)sunTransitionLength;
            float intensityDist = (float)pos * 2f / (float)sunTransitionLength;

            if (pos < sunTransitionLength)
            {
                newAltitudeAngle = Mathf.Lerp(winterAltitudeAngle, summerAltitudeAngle, dist);
                newAzimuthAngle = Mathf.Lerp(winterAzimuthAngle, summerAzimuthAngle, dist) + 180f;   // Adjust orientation
                if (intensityDist < 1f)
                    newSunIntensity = Mathf.Lerp(winterLightIntensity, summerLightIntensity, intensityDist);
                else
                    newSunIntensity = summerLightIntensity;
            }
            else if (pos == sunTransitionLength)                // Finished transition to summer
            {
                newAltitudeAngle = summerAltitudeAngle;
                newAzimuthAngle = summerAzimuthAngle + 180f;
                newSunIntensity = summerLightIntensity;

                sunTransitionStart = GetDayOfYear(6, 21, simulationStartYear);            // Last Summer Solstice
                sunTransitionEnd = GetDayOfYear(12, 21, simulationStartYear);             // Next Winter Solstice
                sunTransitionLength = sunTransitionEnd - sunTransitionStart;

                sunTransitionDirection = 1;
            }
            else if (pos > sunTransitionLength)                 // Already gameStarted transition back to winter
            {
                sunTransitionStart = GetDayOfYear(6, 21, simulationStartYear);            // Last Summer Solstice
                sunTransitionEnd = GetDayOfYear(12, 21, simulationStartYear);             // Next Winter Solstice
                sunTransitionLength = sunTransitionEnd - sunTransitionStart;

                pos = curDayOfYear - sunTransitionStart;
                dist = (float)pos / (float)sunTransitionLength;

                newAltitudeAngle = Mathf.Lerp(summerAltitudeAngle, winterAltitudeAngle, dist);
                newAzimuthAngle = Mathf.Lerp(summerAzimuthAngle, winterAzimuthAngle, dist) + 180f;   // Adjust orientation
                newSunIntensity = Mathf.Lerp(summerLightIntensity, winterLightIntensity, dist);

                sunTransitionDirection = 1;
            }
        }

        if (newAzimuthAngle > 360f)
            newAzimuthAngle -= 360f;
        else if (newAzimuthAngle < -360f)
            newAzimuthAngle += 360f;

        sunLight.transform.localEulerAngles = new Vector3(newAltitudeAngle, newAzimuthAngle, sunLight.transform.localEulerAngles.z);
        sunLight.intensity = newSunIntensity;
    }

    ///// <summary>
    ///// Toggles the data display.
    ///// </summary>
    //private void ToggleSeasons(GameObject toggleObject)
    //{
    //    Toggle toggle = toggleObject.GetComponent<Toggle>();
    //    bool state = toggle.isOn;

    //    displaySeasons = state;
    //}

    #endregion

    #region Utilities

    /// <summary>
    /// Text asset to list.
    /// </summary>
    /// <returns>The asset to list.</returns>
    /// <param name="ta">Ta.</param>
    private List<string> TextAssetToList(TextAsset ta)
    {
        return new List<string>(ta.text.Split('\n'));   // Convert TextAsset to list
    }
    #endregion

    #region Classes
    /// <summary>
    /// Date class.
    /// </summary>
    public class Date
    {
        public static int day { get; set; }
        public static int month { get; set; }
        public static int year { get; set; }
        Date(int newMonth, int newDay, int newYear)
        {
            day = newDay;
            month = newMonth;
            year = newYear;
        }
    }

    /// <summary>
    /// Class representing vegetation species type, containing prefabs at different growth stages.
    /// </summary>
    [System.Serializable]
    public class CubeData
    {
        public string name = "Cube";
        public List<TextAsset> list;               // Prefabs at different growth stages (i.e. idx 0: small to idx n: large)
    }

    /// <summary>
    /// Vegetation species list for this cube.
    /// </summary>
    [System.Serializable]
    public class CubeDataList
    {
        public List<CubeData> data;
    }

    /// <summary>
    /// List of model data for multiple RHESSys simulation runs.
    /// </summary>
    [System.Serializable]
    public class LandscapeData
    {
        public TextAsset patches;                   // Patch location info file
        public TextAsset[] extents;                 // Data files showing snowfall and carbon per patch
        public TextAsset streamflowAnnual;
        public TextAsset streamflowDaily;
    }

    /// <summary>
    /// Class for text file handling
    /// </summary>
    public class HandleTextFile
    {
        public HandleTextFile() { }

        static public void WriteString(string str)
        {
            string path = debugOutputPath;

            StreamWriter writer = new StreamWriter(path, true);
            writer.WriteLine(str);
            writer.Close();
        }

        static public void ClearFile()
        {
            string path = debugOutputPath;

            File.WriteAllText(path, String.Empty);
        }
    }

    #endregion

    #region Initialization

    private void InitializeControls()
    {
        /* Set Main Game Objects */
        Assert.IsNotNull(cameraController);
        Assert.IsNotNull(landscapeController);

        /* Load Settings early so IsCentralCoastV3() is valid for the toggle setup below */
        settings = GameObject.Find("Settings").GetComponent<SimulationSettings>() as SimulationSettings;
        Assert.IsNotNull(settings);

        /* Initialize UI objects */
        Assert.IsNotNull(loadingDataCanvas);
        loadingDataCanvas.enabled = true;

        Assert.IsNotNull(setupUICanvas);
        setupUICanvas.enabled = false;

        Assert.IsNotNull(simulationUICanvas);
        Assert.IsNotNull(introPanel);
        introPanel.SetActive(true);

        //startButtonObject = GameObject.Find("StartButton");
        //pauseButtonObject = GameObject.Find("PauseButton");
        //zoomOutButtonObject = GameObject.Find("ZoomOutButton");           X
        //exitSideBySideButtonObject = GameObject.Find("ExitSideBySideButton");
        //zoomOutButtonObject.SetActive(false);

        //endButtonObject = GameObject.Find("EndButton");
        //showControlsToggleObject = GameObject.Find("ShowControlsToggle");
        //showModelDataToggleObject = GameObject.Find("ShowModelDataToggle");
        //storyModeToggleObject = GameObject.Find("StoryModeToggle");
        //sideBySideModeToggleObject = GameObject.Find("SideBySideToggle");
        //seasonsToggleObject = GameObject.Find("ShowSeasonsToggle");
        //flyCameraButtonObject = GameObject.Find("FlyCameraToggle");
        cubesToggleObject = GameObject.Find("ShowCubesToggle");        //GameObject zoBtn = loadingCanvas.transform.Find("LoadingPanel").transform.Find("LoadingText").gameObject;

        //Assert.IsNotNull(controlsUICanvas);
        //EnableControls(false);
        //controlsUICanvas.enabled = false;

        Assert.IsNotNull(sideBySideCanvas);
        Assert.IsNotNull(loadingCanvas);

        Assert.IsNotNull(loadingTextObject);
        Assert.IsNotNull(loadingTextField);
        //loadingTextObject = loadingCanvas.transform.Find("LoadingPanel").transform.Find("LoadingText").gameObject;
        //loadingTextField = loadingTextObject.GetComponent<Text>() as Text;
        ShowLoadingCanvas(false);
        loadingTextObject.gameObject.SetActive(false);

        uiObject = GameObject.FindWithTag("UI");
        Assert.IsNotNull(uiObject);
        uiObjectDefaultPosition = uiObject.transform.localPosition;
        uiObjectHidden = false;

        Assert.IsNotNull(uiTimelineObject);
        uiTimeline = uiTimelineObject.GetComponent<TimelineControl>() as TimelineControl;
        Assert.IsNotNull(uiTimeline);
        uiTimeline.Initialize(this);

        startButtonObject = GameObject.Find("StartButton");
        pauseButtonObject = GameObject.Find("PauseButton");
        //zoomOutButtonObject = GameObject.Find("ZoomOutButton");
        exitSideBySideButtonObject = GameObject.Find("ExitSideBySideButton");
        zoomOutButtonObject.SetActive(false);

        //endButtonObject = GameObject.Find("EndButton");
        showControlsToggleObject = GameObject.Find("ShowControlsToggle");
        showModelDataToggleObject = GameObject.Find("ShowModelDataToggle");
        storyModeToggleObject = GameObject.Find("StoryModeToggle");
        sideBySideModeToggleObject = GameObject.Find("SideBySideToggle");
        differentCubesModeToggleObject = GameObject.Find("DifferentCubesToggle");   // may be null in scenes without mode 1
        seasonsToggleObject = GameObject.Find("ShowSeasonsToggle");
        flyCameraButtonObject = GameObject.Find("FlyCameraToggle");
        cubesToggleObject = GameObject.Find("ShowCubesToggle");

        //messageManager = new UI_MessageManager(messagePanelObject);      // Create MessageManager

        if (IsCentralCoastV3()) storyMode = false;   // CC V3 has no story messages (toggle hidden)

        seasonsToggleObject.GetComponent<Toggle>().isOn = displaySeasons;
        showControlsToggleObject.GetComponent<Toggle>().isOn = showControls;
        if (showModelDataToggleObject != null) showModelDataToggleObject.GetComponent<Toggle>().isOn = displayModel;   // hidden in CC V3
        if (storyModeToggleObject != null) storyModeToggleObject.GetComponent<Toggle>().isOn = storyMode;              // hidden in CC V3
        sideBySideModeToggleObject.GetComponent<Toggle>().isOn = sideBySideMode;

        flyCameraButtonObject.GetComponent<Toggle>().isOn = false;
        if(cubesToggleObject)
            cubesToggleObject.GetComponent<Toggle>().isOn = true;

        Assert.IsNotNull(messageManager);

        Assert.IsNotNull(endButtonObject);
        Assert.IsNotNull(seasonsToggleObject);
        if (!IsCentralCoastV3()) Assert.IsNotNull(showModelDataToggleObject);   // hidden in CC V3
        //Assert.IsNotNull(showControlsToggleObject);
        Assert.IsNotNull(sideBySideModeToggleObject);
        if (!IsCentralCoastV3()) Assert.IsNotNull(storyModeToggleObject);       // hidden in CC V3
        Assert.IsNotNull(flyCameraButtonObject);
        Assert.IsNotNull(zoomOutButtonObject);
        Assert.IsNotNull(pauseButtonObject);
        Assert.IsNotNull(exitSideBySideButtonObject);

        controlsList = new List<GameObject>();
        controlsList.Add(zoomOutButtonObject);
        controlsList.Add(endButtonObject);
        controlsList.Add(sideBySideModeToggleObject);
        if (showControlsToggleObject)
            controlsList.Add(showControlsToggleObject);
        //if (showTimelineToggleObject)
        //    controlsList.Add(showTimelineToggleObject);
        GameObject compass = GameObject.Find("Compass");
        if (compass)
            controlsList.Add(compass);
        controlsList.Add(endButtonObject);

        pauseButtonObject.SetActive(false);
        exitSideBySideButtonObject.SetActive(false);

        warmingKnobObject = GameObject.Find("WarmingKnob");
        if (warmingKnobObject != null)                                  // Knob is optional now (replaced by scenario dropdown)
        {
            warmingKnobSlider = warmingKnobObject.GetComponent<WarmingKnobSlider>() as WarmingKnobSlider;
            warmingKnobSlider.respondToUser = true;
        }

        warmingKnob1Object = GameObject.Find("WarmingKnob1");
        if (warmingKnob1Object != null)
        {
            warmingKnob1Slider = warmingKnob1Object.GetComponent<WarmingKnobSlider>() as WarmingKnobSlider;
            warmingKnob1Slider.respondToUser = true;
            warmingKnob1Object.SetActive(false); 
        }


        warmingKnob2Object = GameObject.Find("WarmingKnob2");
        if (warmingKnob2Object != null)
        {
            warmingKnob2Slider = warmingKnob2Object.GetComponent<WarmingKnobSlider>() as WarmingKnobSlider;
            warmingKnob2Slider.respondToUser = true;
            warmingKnob2Object.SetActive(false);
        }

        timeKnobObject = GameObject.Find("TimeKnob");
        if (timeKnobObject != null)                              // CC V3 has no TimeKnob; skip safely
        {
            timeKnobObject.SetActive(true);
            timeKnobSlider = timeKnobObject.GetComponent<TimeKnobSlider>() as TimeKnobSlider;
        }

        /* Settings already loaded at the top of InitializeControls (needed for IsCentralCoastV3 earlier). */

        //debugGame = settings.DebugGame;
        //debugFire = settings.DebugFire;
        //debugModel = settings.DebugModel;
        //debugDetailed = settings.DebugDetailed;

        EnableControls(false);
    }

    private void InitializeSnow()
    {
        /* Initialize Snow Managers */
        snowManagerObject = GameObject.Find("SnowManager_Landscape");
        snowManagerTerrain = snowManagerObject.GetComponent<SnowManager>() as SnowManager;
        Assert.IsNotNull(snowManagerObject);
        Assert.IsNotNull(snowManagerTerrain);
        Assert.IsNotNull(horizonMaster);
    }

    private void InitializeCubeObjects()
    {

        /* Initialize Cube Objects */
        Assert.IsNotNull(cube1Object);
        Assert.IsNotNull(cube2Object);
        Assert.IsNotNull(cube3Object);
        Assert.IsNotNull(cube4Object);
        Assert.IsNotNull(cube5Object);
        Assert.IsNotNull(cube1Object_Side);
        Assert.IsNotNull(cube2Object_Side);
        Assert.IsNotNull(cube3Object_Side);
        Assert.IsNotNull(cube4Object_Side);
        Assert.IsNotNull(cube5Object_Side);
        Assert.IsNotNull(aggregateCubeObject);
        Assert.IsNotNull(aggregateCubeObject_Side);

        Assert.IsNotNull(cubeSBSModeStatsLeft);
        Assert.IsNotNull(cubeSBSModeStatsRight);
        cubeSBSModeStatsLeft.SetActive(false);
        cubeSBSModeStatsRight.SetActive(false);

        // Assert.IsNotNull(warmingLevelText);

        // warmingLevelText.SetActive(false);
        if (warmingLevelText != null) warmingLevelText.SetActive(false);   // CC V3 has no warming-level text (uses scenario dropdown)

        //cubesObject = GameObject.Find("Cubes");
        Assert.IsNotNull(cubesObject);
        cubesObjectOrigPosition = cubesObject.transform.position;

        cubes = new CubeController[5];
        sideCubes = new CubeController[5];
        cubes[0] = cube1Object.GetComponent<CubeController>() as CubeController;
        cubes[1] = cube2Object.GetComponent<CubeController>() as CubeController;
        cubes[2] = cube3Object.GetComponent<CubeController>() as CubeController;
        cubes[3] = cube4Object.GetComponent<CubeController>() as CubeController;
        cubes[4] = cube5Object.GetComponent<CubeController>() as CubeController;
        sideCubes[0] = cube1Object_Side.GetComponent<CubeController>() as CubeController;
        sideCubes[1] = cube2Object_Side.GetComponent<CubeController>() as CubeController;
        sideCubes[2] = cube3Object_Side.GetComponent<CubeController>() as CubeController;
        sideCubes[3] = cube4Object_Side.GetComponent<CubeController>() as CubeController;
        sideCubes[4] = cube5Object_Side.GetComponent<CubeController>() as CubeController;
        aggregateCubeController = aggregateCubeObject.GetComponent<CubeController>() as CubeController;
        aggregateSideCubeController = aggregateCubeObject_Side.GetComponent<CubeController>() as CubeController;

        //foreach (var cube in cubes)
        //{
        //    cube.gameObject.SetActive(false);
        //}
        
        //foreach (var cube in sideCubes)
        //{
        //    cube.gameObject.SetActive(false);
        //}

        //aggregateCubeController.gameObject.SetActive(false);
        //aggregateSideCubeController.gameObject.SetActive(false);
}

    private void InitializeSideBySideCubes()
    {
        /* Initialize Side-by-Side Cubes */
        for (int i = 0; i < cubes.Length; i++)
        {
            CubeController cube = cubes[i];
            CubeController sideCube = sideCubes[i];

            Assert.IsNotNull(cube);
            Assert.IsNotNull(sideCube);

            cube.simulationOn = true;

            cube.SetupObjects();
            sideCube.SetupObjects();

            Vector3 newPos = sideCube.transform.position;   // Offset side cube from original
            newPos.x -= settings.SideBySideModeXOffset;
            sideCube.transform.position = newPos;

            sideCube.gameObject.SetActive(false);
        }

        Assert.IsNotNull(aggregateCubeController);
        aggregateCubeController.SetupObjects();
        aggregateCubeController.simulationOn = true;

        Assert.IsNotNull(aggregateSideCubeController);
        aggregateSideCubeController.SetupObjects();
        Vector3 newPosition = aggregateSideCubeController.transform.position;   // Offset agg. side cube from original
        newPosition.x -= settings.SideBySideModeXOffsetAggregate;
        aggregateSideCubeController.transform.position = newPosition;

        aggregateSideCubeController.gameObject.SetActive(false);
    }


    #endregion
    #region Debugging
    /// <summary>
    /// Prints debug message on screen.
    /// </summary>
    /// <param name="str">String.</param>
    public void DebugMessage(string str, bool ignoreDate)
    {
        int month = 0;
        int day = 0;
        int year = 0;

        str += " " + Time.time;

        if (!ignoreDate)
        {
            try
            {
                month = GetCurrentMonth();
                day = GetCurrentDayInMonth();
                year = GetCurrentYear();

                if (month == -1)
                    return;
            }
            catch (System.Exception e)
            {
                Debug.Log("DebugMessage()... ERROR e:" + e);
                month = 0;
                day = 0;
                year = 0;
            }
        }

        UI_Message message = new UI_Message(str, new Vector3(month, day, year), timeIdx,
                                             new List<int>(), settings.MessageFramesLength, debugMessageMinLength,
                                             new List<int>(), UI_Message.UI_MessageType.debug);

        if (messageManager != null)
            messageManager.DisplayDebugMessage(message, timeIdx);

        HandleTextFile.WriteString(message.GetMessage());
    }
    #endregion

    #region Termination
    private void OnDisable()
    {
        PauseButton.pauseEvent -= SetPaused;
        StopAllTrackedCoroutines();
    }

    private void OnDestroy()
    {
        StopAllTrackedCoroutines();
    }

    void OnApplicationQuit()
    {
        landscapeController.ResetSnow(false);
        landscapeController.SetSnowVisibility(false);
    }
    #endregion
    
    // Ignite one cube from data. Central Coast V3 splits fires into big (full fire) and small (small flames
    // only); every other profile keeps the original full IgniteTerrain.
    private void IgniteCubeFire(CubeController cube, int fireTimeIdx)
    {
        if (!IsCentralCoastV3())
        {
            cube.IgniteTerrain(fireTimeIdx, false);
            return;
        }

        CubeController.FireSeverity severity = cube.GetFireSeverity(fireTimeIdx);
        if (severity == CubeController.FireSeverity.Big)
            cube.IgniteTerrain(fireTimeIdx, false);
        else if (severity == CubeController.FireSeverity.Small)
            cube.IgniteTerrain(fireTimeIdx, false, true);
        // None: the data's burn is below the fire threshold, so nothing visible
    }

    // profile-based burn. CentralCoast - real data, Big Creek as it is.
    private bool CubeShouldBurn(CubeController cube, Vector3 date, int fireTimeIdx)
  {
      if (settings != null && (settings.apiProfile == ScenarioApiProfile.CentralCoast
                            || settings.apiProfile == ScenarioApiProfile.CentralCoastV3))
          return cube.ShouldBurnFireFromData(fireTimeIdx);
      return cube.ShouldBurnFireOnDate(date);
  }

  // Warm side cubes with the "compare" scenario's DATA only (no tree growth) so entering side-by-side
  // shows the right graph instantly. Growth happens later, in EnterSideBySide.
    private void PreloadSideCubes()
    {
        if (!IsCentralCoastV3()) return;
        int compareScenario = (warmingIdx == 0) ? 1 : 0;
        for (int i = 0; i < sideCubes.Length; i++)
            if (sideCubes[i] != null)
            {
                sideCubes[i].dataOnlyLoad = true;
                sideCubes[i].SetWarmingIdx(compareScenario);
                sideCubes[i].UpdateDataFromWeb(timeIdx, true, true);
            }
        if (aggregateSideCubeController != null)
        {
            aggregateSideCubeController.dataOnlyLoad = true;
            aggregateSideCubeController.SetWarmingIdx(compareScenario);
            aggregateSideCubeController.UpdateDataFromWeb(timeIdx, true, true);
        }
    }
}
