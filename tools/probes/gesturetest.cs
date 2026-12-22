using System;
using UnityEngine;
using MSCCoop;

public static class Probe
{
    public static Action<string> L;
    public static void Run(Action<string> log) { L = log; var g = new GameObject("probe_gesture"); UnityEngine.Object.DontDestroyOnLoad(g); g.AddComponent<GestureTest>(); log("started"); }
}

public class GestureTest : MonoBehaviour
{
    static readonly byte[] gs = { 0, 1, 2, 4, 8, 16, 32, 64, 128 };
    static readonly string[] names = { "none", "wave", "finger", "drink", "smoke", "punch", "hold", "watch", "crouch" };
    float t0 = -1f, next; int step;
    void Update()
    {
        if (!Core.I.InGame || Core.I.PlayerRoot == null) return;
        if (t0 < 0f) { t0 = Time.realtimeSinceStartup; next = t0 + 8f; return; }
        if (Time.realtimeSinceStartup < next) return;
        if (step == 0) Core.I.players.Preview = true;
        int i = step / 2;
        if (i >= gs.Length) { Players.TestGesture = 0; Core.I.players.Preview = false; Probe.L("done"); Destroy(gameObject); return; }
        if (step % 2 == 0) { Players.TestGesture = gs[i] == 0 ? (byte)0 : gs[i]; Probe.L("gesture " + names[i]); }
        else Application.CaptureScreenshot("_MSCCoop_g_" + names[i] + ".png");
        step++; next = Time.realtimeSinceStartup + (step % 2 == 1 ? 1.2f : 0.3f);
    }
}
