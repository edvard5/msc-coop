using System;
using System.IO;
using UnityEngine;
using MSCCoop;

// dev probe: fake a join request (host saves the game, then tries to send), check the game keeps running
public static class Probe
{
    public static Action<string> L;
    public static void Run(Action<string> log) { L = log; var g = new GameObject("probe_save"); UnityEngine.Object.DontDestroyOnLoad(g); g.AddComponent<SaveTest>(); log("started"); }
}

public class SaveTest : MonoBehaviour
{
    float t0 = -1f; int step;
    void Update()
    {
        if (!Core.I.InGame || Core.I.PlayerRoot == null) return;
        if (t0 < 0f) { t0 = Time.realtimeSinceStartup; return; }
        float t = Time.realtimeSinceStartup - t0;
        string f = Path.Combine(Application.persistentDataPath, "defaultES2File.txt");
        if (step == 0 && t > 20f)
        {
            Probe.L("save file before: " + File.GetLastWriteTime(f).ToString("HH:mm:ss") + " " + new FileInfo(f).Length);
            var fake = new Member { Id = new Steamworks.CSteamID(76561190000000001UL), Name = "probe" };
            var w = Core.I.net.Writer(Msg.SaveRequest);
            Dev.InjectReceive(((MemoryStream)w.BaseStream).ToArray(), fake);
            step++;
        }
        else if (step == 1 && t > 28f)
        {
            Probe.L("save file after: " + File.GetLastWriteTime(f).ToString("HH:mm:ss") + " " + new FileInfo(f).Length);
            Probe.L("player at " + Core.I.PlayerRoot.position + ", fps " + (1f / Time.smoothDeltaTime).ToString("0"));
            Application.CaptureScreenshot("_MSCCoop_shot_save.png");
            step++;
        }
        else if (step == 2 && t > 31f) { Probe.L("done"); Destroy(gameObject); }
    }
}
