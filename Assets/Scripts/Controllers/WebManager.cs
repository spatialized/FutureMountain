using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;
using static CubeController;
using Unity.Profiling;

/// <summary>
/// Class for managing Unity web requests
/// </summary>
public class WebManager : MonoBehaviour
{
//#if LOCAL_VERSION
//    public static bool runOnLocal = false;                // Run on local (true) or remote (false) server
//#elif WEB_VERSION
//    public static bool runOnLocal = true;                 // Run on local (true) or remote (false) server
//#else
//    public static bool runOnLocal = false;                // Run on local (true) or remote (false) server
//#endif

    private static bool debug = false;
    private static bool debugDetailed = false;
    private const int MaxRequestAttempts = 3;
    private const float RetryDelaySeconds = 1.5f;

    private static WebManager _instance;
    public static WebManager Instance { get { return _instance; } }
    private SimulationSettings settings;
#if LOCAL_VERSION
    private static string connectionStringBase = "http://localhost:13198/api/";
#elif WEB_VERSION
    private static string connectionStringBase = "https://data.futuremtn.org/api/";
#else
    private static string connectionStringBase = "https://data.futuremtn.org/api/";
#endif

    //private static string connectionStringBase = runOnLocal ? "http://localhost:13198/api/" : "https://data.futuremtn.org/api/";
    //private static string connectionStringBase = runOnLocal ? "https://localhost:7273/api/" : "https://data.futuremtn.org/api/";
    //private static string connectionStringBase = runOnLocal ? "http://localhost:5056/api/" : "http://192.168.0.32:5550/api/";
    private static string apiPathCubes = "cubedata/";
    private static string apiPathWater = "waterdata/";
    private static string apiPathFire = "firedata/";
    private static string apiPathPatch = "patchdata/";
    private static string apiPathDates = "dates/";
    private static string apiPathTerrain = "terraindata/";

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

        settings = FindObjectOfType<SimulationSettings>();
    }

    // Session chae of cube data JSON, keyed by (scenario prefix, patchID, warmingIdx)
    // Cube time-series is read-only for the session so a hit is always valid.
    // Keyed by the scenario prefix so Central Coast and BigCreek never share entries
    private readonly Dictionary<string, string> cubeDataCache = new Dictionary<string, string>();
    private static bool debugCache = false; // set true to log cache hits/misses

    private string CubeDataCacheKey(int patchId, int warmingIdx)
    {
        string prefix = (settings != null) ? settings.ScenarioApiPrefix : "";
        return $"{prefix}_{patchId}_{warmingIdx}";
    }

    // Deliver a chached payload one frame later, so callers see the same async ordering as a real fetch
    private IEnumerator DeliverCached(string payload, Action<string> callback)
    {
        yield return null; // wait one frame
        if (callback != null)
            callback(payload);
    }

    private string BuildUri(string endpoint, params object[] segments)
    {
        if (settings == null)
            settings = FindObjectOfType<SimulationSettings>();

        string scenarioPrefix = settings != null ? settings.ScenarioApiPrefix : "";
        string uri = connectionStringBase + scenarioPrefix + endpoint.Trim('/');

        foreach (object segment in segments)
            uri += "/" + segment;

        return uri;
    }

    //public void RequestCubeData(int patchIdx, int warmingIdx, int timeIdxStart, int timeIdxEnd, Action<string> callback)
    //{
    //    string uri = connectionStringBase + apiPathCubes + patchIdx + "/" + warmingIdx + "/" + timeIdxStart + "/" + timeIdxEnd;
    //    if (debug)
    //        Debug.Log("RequestCubeData()... uri:  " + uri);

    //    Coroutine coroutine = this.StartCoroutine(this.GetRequest(uri, callback));
    //}

    // Gets all data rows for given Patch Id and Warming Idx
    // public Coroutine RequestCubeData(int patchIdx, int warmingIdx, Action<string> callback)
    // {
    //     string uri = BuildUri(apiPathCubes, patchIdx, warmingIdx);

    //     if(debug)
    //         Debug.Log("RequestCubeData()... uri:  " + uri);

    //     return this.StartCoroutine(this.GetRequest(uri, callback));
    // }

    // Profiler marker for the cube-row JSON parse (temporary, for diagnosing load hitches).
    static readonly ProfilerMarker pmParseCubeRows = new ProfilerMarker("CC.ParseCubeRows");

    public Coroutine RequestCubeData(int patchIdx, int warmingIdx, Action<string> callback)
    {
        string key = CubeDataCacheKey(patchIdx, warmingIdx);

        if (cubeDataCache.TryGetValue(key, out string cached))
        {
            if (debugCache)
                Debug.Log($"RequestCubeData()... CACHE HIT key: {key},");

            return this.StartCoroutine(DeliverCached(cached, callback));
        }
        
        if (debugCache)
            Debug.Log($"RequestCubeData()... CACHE MISS key: {key},");

        string uri = BuildUri(apiPathCubes, patchIdx, warmingIdx);

        // Wrap the callback so a successgul response is chached before the caller sees it.
        return this.StartCoroutine(GetRequest(uri, payload =>
        {
            cubeDataCache[key] = payload; // Store in cache
            if (callback != null)
                callback(payload);
        }));
    }

    // Session cache of PARSED cube rows, keyed like the JSON cache. Rows are read-only after load, so
    // every cube that needs the same (patch, scenario) shares one array and the JSON is parsed once.
    private readonly Dictionary<string, Assets.Scripts.Models.CubeData[]> cubeRowsCache =
        new Dictionary<string, Assets.Scripts.Models.CubeData[]>();

    public Coroutine RequestCubeRows(int patchIdx, int warmingIdx, Action<Assets.Scripts.Models.CubeData[]> callback)
    {
        string key =  CubeDataCacheKey(patchIdx, warmingIdx);

        if (cubeRowsCache.TryGetValue(key, out Assets.Scripts.Models.CubeData[] cached))
        {
            if (debugCache) Debug.Log("RequestCubeRows()... CACHE HIT  key:" + key);
            return this.StartCoroutine(DeliverCachedRows(cached, callback));
        }

        // CC V3: the same key requested again while it is still downloading (aggregate P1 + P2, a prefetch
        // + a real load) waits for that download instead of fetching and parsing ~7.7 MB a second time.
        bool dedupe = IsCentralCoastV3;
        if (dedupe)
        {
            if (rowsInFlight.TryGetValue(key, out List<Action<Assets.Scripts.Models.CubeData[]>> waiting))
            {
                if (debugCache) Debug.Log("RequestCubeRows()... IN FLIGHT, joining  key:" + key);
                waiting.Add(callback);
                return null;   // callers don't use the returned coroutine
            }
            rowsInFlight[key] = new List<Action<Assets.Scripts.Models.CubeData[]>> { callback };
        }

        if (debugCache) Debug.Log("RequestCubeRows()... CACHE MISS -> fetch  key:" + key);
        string uri = BuildUri(apiPathCubes, patchIdx, warmingIdx);

        return this.StartCoroutine(this.GetRequest(uri, json =>
        {
            // The API returns a bare JSON array; JsonUtility needs it wrapped in an object.
            // Assets.Scripts.Models.CubeData[] rows =
            //     JsonUtility.FromJson<Assets.Scripts.Models.CubeDataModelList>("{\"rows\":" + json + "}").rows;

            Assets.Scripts.Models.CubeData[] rows;
            var sw = System.Diagnostics.Stopwatch.StartNew();   // TEMP load-timing diagnostic
            using (pmParseCubeRows.Auto())
            {
                rows = JsonUtility.FromJson<Assets.Scripts.Models.CubeDataModelList>("{\"rows\":" + json + "}").rows;
            }
            sw.Stop();
            if (CubeController.logLoadTiming && settings != null && settings.apiProfile == ScenarioApiProfile.CentralCoastV3)
                Debug.Log($"[LoadTiming] frame {Time.frameCount} parse key:{key} rows:{rows?.Length ?? 0} " +
                          $"json:{json.Length / 1024}KB parse={sw.Elapsed.TotalMilliseconds:F1}ms");
            cubeRowsCache[key] = rows;

            if (dedupe)
            {
                // Hand the rows to everyone who asked for this key while it was downloading
                List<Action<Assets.Scripts.Models.CubeData[]>> callbacks = rowsInFlight[key];
                rowsInFlight.Remove(key);
                foreach (var cb in callbacks)
                    if (cb != null) cb(rows);
            }
            else if (callback != null)
            {
                callback(rows);
            }
        },
        // Failed after retries: forget the in-flight entry so a later request can try again
        () => { if (dedupe) rowsInFlight.Remove(key); }));
    }

    // CC V3 requests for keys that are still downloading (see RequestCubeRows).
    private readonly Dictionary<string, List<Action<Assets.Scripts.Models.CubeData[]>>> rowsInFlight =
        new Dictionary<string, List<Action<Assets.Scripts.Models.CubeData[]>>>();

    private bool IsCentralCoastV3 => settings != null && settings.apiProfile == ScenarioApiProfile.CentralCoastV3;

    // Download + parse a cube's rows into the session cache without giving them to any cube, so a later
    // RequestCubeRows for the same (patch, scenario) is a cache hit. onDone runs when the rows are cached
    // (or right away if they already were); it does not run if the download fails.
    public void PrefetchCubeRows(int patchIdx, int warmingIdx, Action onDone)
    {
        RequestCubeRows(patchIdx, warmingIdx, rows => { if (onDone != null) onDone(); });
    }

    // Deliver cached rows one frame later, so callers see the same async ordering as a real fetch.
    private IEnumerator DeliverCachedRows(Assets.Scripts.Models.CubeData[] rows,
Action<Assets.Scripts.Models.CubeData[]> callback)
    {
        yield return null;
        if (callback != null) callback(rows);
    }


    // Gets precipitation data for given data warmingIdx
    public Coroutine RequestWaterData(int index, Action<string> callback)
    {
        string uri = BuildUri(apiPathWater, index);

        if (debug)
            Debug.Log("RequestWaterData()... uri:  " + uri);

        return this.StartCoroutine(this.GetRequest(uri, callback));
    }

    // Gets precipitation data for whole timeline
    public Coroutine GetTimelineWaterData(Action<string> callback)
    {
        string uri = BuildUri(apiPathWater, "total");

        if (debug)
            Debug.Log("GetTimelineWaterData()... uri:  " + uri);

        return this.StartCoroutine(this.GetRequest(uri, callback));
    }


    // Gets fire data for given warmingIdx
    public Coroutine RequestFireData(int warmingIdx, Action<string> callback)
    {
        //https://data.futuremtn.org/api/FireData/2
        string uri = BuildUri(apiPathFire, warmingIdx);

        if (debug)
            Debug.Log("RequestFireData()... uri:  " + uri);

        return this.StartCoroutine(this.GetRequest(uri, callback));
    }



    // Gets fire data for given warmingIdx
    public Coroutine RequestTerrainData(int warmingIdx, Action<string> callback)
    {
        //https://data.futuremtn.org/api/TerrainData/1
        string uri = BuildUri(apiPathTerrain, warmingIdx);

        if (debug)
            Debug.Log("RequestTerrainData()... uri:  " + uri);

        return this.StartCoroutine(this.GetRequest(uri, callback));
    }



    // Gets all patch extents data 
    public Coroutine RequestAllPatchData(Action<string> callback)
    {
        //https://data.futuremtn.org/api/PatchData
        string uri = BuildUri(apiPathPatch);

        if (debug)
            Debug.Log("RequestAllPatchData()... uri:  " + uri);

        return this.StartCoroutine(this.GetRequest(uri, callback));
    }

    // Gets patch extents data 
    public Coroutine RequestPatchData(int patchId, Action<string> callback)
    {
        //https://data.futuremtn.org/api/PatchData/{patchId}
        string uri = BuildUri(apiPathPatch, patchId);

        if (debug && debugDetailed)
            Debug.Log("RequestPatchData()... /" + patchId+" uri:  " + uri);

        return this.StartCoroutine(this.GetRequest(uri, callback));
    }

    // Unused
    public Coroutine GetDateIndex(int year, int month, int day, Action<string> callback)
    {
        string uri = BuildUri(apiPathDates, year, month, day);
        if(debug)
            Debug.Log("GetDateIndex()... uri:  " + uri);

        return this.StartCoroutine(this.GetRequest(uri, callback));
    }

    public Coroutine GetDataDates(Action<string> callback)
    {
        string uri = BuildUri(apiPathDates);
        if(debug)
            Debug.Log("GetDataDates()... uri:  " + uri);

        return this.StartCoroutine(this.GetRequest(uri, callback));
    }

    // onFailed (optional) runs once if every attempt fails; existing callers pass nothing and behave as before.
    private IEnumerator GetRequest(string uri, Action<string> callback, Action onFailed = null)
    {
        for (int attempt = 1; attempt <= MaxRequestAttempts; attempt++)
        {
            using (UnityWebRequest webRequest = UnityWebRequest.Get(uri))
            {
                webRequest.SetRequestHeader("Access-Control-Allow-Origin", "*");

                // Request and wait for the desired page.
                yield return webRequest.SendWebRequest();

                var data = webRequest.downloadHandler.text;

                if (debug && debugDetailed)
                    Debug.Log("GetRequest()... uri: " + uri);

                if (webRequest.result == UnityWebRequest.Result.Success)
                {
                    if(debug && debugDetailed)
                        Debug.Log("GetRequest()... data: " + data);

                    if (callback != null)
                        callback(data);
                    yield break;
                }

                Debug.LogWarning(
                    "GetRequest()... Request failed. attempt:" + attempt +
                    "/" + MaxRequestAttempts +
                    " uri:" + uri +
                    " result:" + webRequest.result +
                    " status:" + webRequest.responseCode +
                    " error:" + webRequest.error +
                    " responsePreview:" + PreviewResponse(data));
            }

            if (attempt < MaxRequestAttempts)
            {
                yield return new WaitForSeconds(RetryDelaySeconds * attempt);
            }
        }

        Debug.LogError("GetRequest()... Failed after retries. uri:" + uri);
        if (onFailed != null) onFailed();
    }

    private static string PreviewResponse(string data)
    {
        if (string.IsNullOrEmpty(data))
            return "";

        data = data.Replace("\r", " ").Replace("\n", " ");
        return data.Length <= 200 ? data : data.Substring(0, 200);
    }


    //date snow evap netpsn depthtogw vegaccesswater qout litter soil height_over trans_over height_under trans_under leafc_over stemc_over rootc_over leafc_under stemc_under rootc_under year month day
    /// <summary>
    /// Cube data parameter columns used in simulation
    /// </summary>
    private enum DataColumnIdx
    {
        Date = 0,
        Snow = 1,
        Evap = 2,
        NetPsn = 3,
        DepthToGW = 4,
        WaterAccess = 5,
        StreamLevel = 6,
        Litter = 7,
        SoilCarbon = 8,
        HeightOver = 9,
        TransOver = 10,
        HeightUnder = 11,
        TransUnder = 12,
        LeafCarbonOver = 13,
        StemCarbonOver = 14,
        RootCarbonOver = 15,
        LeafCarbonUnder = 16,
        StemCarbonUnder = 17,
        RootCarbonUnder = 18,
        Year = 19,
        Month = 20,
        Day = 21
    };

    //  date snow evap netpsn depthtogw vegaccesswater qout litter soil height_over trans height_under leafc_over stemc_over rootc_over leafc_under stemc_under rootc_under year month day
    private enum AggregateDataColumnIdx
    {
        Date = 0,
        Snow = 1,
        Evap = 2,
        NetPsn = 3,
        DepthToGW = 4,
        WaterAccess = 5,
        StreamLevel = 6,
        Litter = 7,
        SoilCarbon = 8,
        HeightOver = 9,
        Trans = 10,
        HeightUnder = 11,
        //TransUnder = 12,
        LeafCarbonOver = 13,
        StemCarbonOver = 14,
        RootCarbonOver = 15,
        LeafCarbonUnder = 16,
        StemCarbonUnder = 17,
        RootCarbonUnder = 18,
        Year = 19,
        Month = 20,
        Day = 21
    }
}
