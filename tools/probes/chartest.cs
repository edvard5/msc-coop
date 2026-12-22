using System;
using UnityEngine;
using MSCCoop;

// dev probe: step through bodies/outfits on the preview copy, screenshot each
public static class Probe
{
    public static Action<string> L;
    public static void Run(Action<string> log) { L = log; var g = new GameObject("probe_chartest"); UnityEngine.Object.DontDestroyOnLoad(g); g.AddComponent<CharTest>(); log("started"); }
}

public class CharTest : MonoBehaviour
{
    float t0 = -1f, next; int step;
    void Update()
    {
        if (!Core.I.InGame || Core.I.PlayerRoot == null) return;
        if (t0 < 0f) { t0 = Time.realtimeSinceStartup + 8f; next = t0; return; }
        if (Time.realtimeSinceStartup < next) return;
        if (step == 0) { Core.I.players.Preview = true; var b = Character.Bodies; Probe.L("bodies " + b.Count + ": " + string.Join(", ", b.ConvertAll(Character.BodyName).ToArray())); }
        else if (step % 2 == 1) { Application.CaptureScreenshot("_MSCCoop_shot_" + (step / 2) + ".png"); Probe.L("shot " + (step / 2) + " look " + Character.Local.Serialize()); }
        else { Character.Step("Body", 1); Character.Step("Shirt", 5); Character.Step("Face", 1); }
        step++; next = Time.realtimeSinceStartup + 1.5f;
        if (step > 14) { Probe.L("done"); Core.I.players.Preview = false; Character.Local.Body = Character.Local.Shirt = Character.Local.Pants = Character.Local.Face = ""; Character.Save(); Destroy(gameObject); }
    }
}
