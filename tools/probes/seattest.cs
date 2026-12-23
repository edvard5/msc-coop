using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEngine;
using HutongGames.PlayMaker;
using MSCCoop;

public static class Probe
{
    public static Action<string> L;
    public static void Run(Action<string> log) { L = log; var g = new GameObject("probe_seat"); UnityEngine.Object.DontDestroyOnLoad(g); g.AddComponent<SeatTest>(); log("started"); }
}

public class SeatTest : MonoBehaviour
{
    float t0 = -1f; int step;
    static string Path(Transform t) { var s = t.name; while (t.parent != null) { t = t.parent; s = t.name + "/" + s; } return s; }
    void Update()
    {
        if (!Core.I.InGame || Core.I.PlayerRoot == null) return;
        if (t0 < 0f) { t0 = Time.realtimeSinceStartup; return; }
        float t = Time.realtimeSinceStartup - t0;
        try
        {
            if (step == 0 && t > 15f)
            {
                var g = FsmVariables.GlobalVariables; var sb = new StringBuilder();
                foreach (var v in g.FloatVariables) sb.AppendLine("float " + v.Name + " = " + v.Value);
                foreach (var v in g.BoolVariables) sb.AppendLine("bool " + v.Name + " = " + v.Value);
                foreach (var v in g.IntVariables) sb.AppendLine("int " + v.Name + " = " + v.Value);
                foreach (var v in g.StringVariables) sb.AppendLine("string " + v.Name + " = " + v.Value);
                foreach (var tr in Resources.FindObjectsOfTypeAll<Transform>())
                {
                    if (tr.root.name != "PLAYER" || tr.gameObject.hideFlags != HideFlags.None) continue;
                    var n = tr.name.ToLower();
                    if (n.Contains("bee") || n.Contains("wasp") || n.Contains("sting") || n.Contains("swell") || n.Contains("drunk") || n.Contains("blur") || n.Contains("poison") || n.Contains("sick") || n.Contains("hangover") || n.Contains("eye"))
                        sb.AppendLine("player obj: " + Path(tr) + " active " + tr.gameObject.activeSelf + " fsm " + string.Join(",", tr.GetComponents<PlayMakerFSM>().Select(f => f.FsmName).ToArray()));
                }
                File.WriteAllText("_MSCCoop_dev/globals.txt", sb.ToString());
                // walk to the van's passenger side and sit
                var van = GameObject.Find("HAYOSIKO(1500kg, 250)").transform;
                var rides = typeof(Seats).GetMethod("RideOf", BindingFlags.NonPublic | BindingFlags.Instance);
                var ride = rides.Invoke(Core.I.seats, new object[] { van, 1 });
                var sit = typeof(Seats).GetMethod("SitDown", BindingFlags.NonPublic | BindingFlags.Instance);
                sit.Invoke(Core.I.seats, new object[] { ride, 0 });
                step++;
            }
            else if (step == 1 && t > 18f)
            {
                var p = Core.I.PlayerRoot;
                Probe.L("seated: " + Core.I.seats.Seated + ", parent " + (p.parent != null ? p.parent.name : "-") + ", camera at " + (Core.I.PlayerCamera != null ? Core.I.PlayerCamera.position.ToString() : "?"));
                Application.CaptureScreenshot("_MSCCoop_seat.png");
                step++;
            }
            else if (step == 2 && t > 20f)
            {
                typeof(Seats).GetMethod("StandUp", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(Core.I.seats, new object[] { true });
                var p = Core.I.PlayerRoot;
                Probe.L("stood up: seated " + Core.I.seats.Seated + ", parent " + (p.parent != null ? p.parent.name : "-") + " at " + p.position + ", controller on " + p.GetComponent<CharacterController>().enabled);
                step++;
            }
            else if (step == 3 && t > 23f)
            {
                Probe.L("3 s later at " + Core.I.PlayerRoot.position + " (falling through the world if y keeps dropping)");
                Probe.L("done"); Destroy(gameObject);
            }
        }
        catch (Exception e) { Probe.L("probe error: " + e); Destroy(gameObject); }
    }
}
