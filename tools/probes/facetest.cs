using System;
using UnityEngine;
using MSCCoop;

public static class Probe
{
    public static Action<string> L;
    public static void Run(Action<string> log) { L = log; var g = new GameObject("probe_face"); UnityEngine.Object.DontDestroyOnLoad(g); g.AddComponent<FaceTest>(); log("started"); }
}

public class FaceTest : MonoBehaviour
{
    float t0 = -1f; int step;
    void Update()
    {
        if (!Core.I.InGame || Core.I.PlayerRoot == null) return;
        if (t0 < 0f) { t0 = Time.realtimeSinceStartup; return; }
        float t = Time.realtimeSinceStartup - t0;
        if (step == 0 && t > 10f) { Core.I.DevShow(1); step++; }
        else if (step == 1 && t > 14f) { Application.CaptureScreenshot("_MSCCoop_face.png"); step++; }
        else if (step == 2 && t > 16f) { Core.I.DevHide(); Probe.L("done"); Destroy(gameObject); }
    }
}
