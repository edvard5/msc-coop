using System;
using System.Linq;
using UnityEngine;
using MSCCoop;

public static class Probe
{
    public static Action<string> L;
    public static void Run(Action<string> log) { L = log; var g = new GameObject("probe_vehspawn"); UnityEngine.Object.DontDestroyOnLoad(g); g.AddComponent<VehSpawn>(); log("started"); }
}

public class VehSpawn : MonoBehaviour
{
    float t0 = -1f; int step;
    void Update()
    {
        if (!Core.I.InGame || Core.I.PlayerRoot == null) return;
        if (t0 < 0f) { t0 = Time.realtimeSinceStartup; return; }
        float t = Time.realtimeSinceStartup - t0;
        try
        {
            if (step == 0 && t > 18f)
            {
                Core.I.spawner.SetAllowed(true);
                var cat = Core.I.spawner.Catalog();
                Probe.L("vehicles in catalog: " + string.Join(", ", cat.Where(kv => kv.Value.StartsWith("vehicle:")).Select(kv => kv.Key).ToArray()));
                Core.I.spawner.Spawn("vehicle:HAYOSIKO(1500kg, 250)");
                step++;
            }
            else if (step == 1 && t > 21f)
            {
                Core.I.PlayerRoot.Rotate(0, 120, 0);
                Core.I.spawner.Spawn("vehicle:KEKMET(350-400psi)");
                step++;
            }
            else if (step == 2 && t > 27f)
            {
                for (int i = 20; i < 23; i++) { var v = Core.I.vehicles.Get(i); Probe.L("index " + i + ": " + (v != null ? v.name + " at " + v.position + " rb " + (v.GetComponent<Rigidbody>() != null) : "none")); }
                Probe.L("original van still at " + GameObject.Find("HAYOSIKO(1500kg, 250)").transform.position);
                Application.CaptureScreenshot("_MSCCoop_vehspawn.png");
                step++;
            }
            else if (step == 3 && t > 30f) { Probe.L("done"); Destroy(gameObject); }
        }
        catch (Exception e) { Probe.L("probe error: " + e); Destroy(gameObject); }
    }
}
