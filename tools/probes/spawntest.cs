using System;
using System.IO;
using System.Linq;
using HutongGames.PlayMaker;
using UnityEngine;
using MSCCoop;

// dev probe: local spawn through a creator, then a faked spawn from "the other player"
public static class Probe
{
    public static Action<string> L;
    public static void Run(Action<string> log) { L = log; var g = new GameObject("probe_spawn"); UnityEngine.Object.DontDestroyOnLoad(g); g.AddComponent<SpawnTest>(); log("started"); }
}

public class SpawnTest : MonoBehaviour
{
    float t0 = -1f; int step; PlayMakerFSM beer;
    static int CountBeer() { return UnityEngine.Object.FindObjectsOfType<PlayMakerFSM>().Count(f => f.FsmName == "Use" && f.FsmVariables.StringVariables.Any(v => v.Name == "ID" && v.Value != null && v.Value.StartsWith("beercase"))); }
    void Update()
    {
        if (!Core.I.InGame || Core.I.PlayerRoot == null) return;
        if (t0 < 0f) { t0 = Time.realtimeSinceStartup; return; }
        float t = Time.realtimeSinceStartup - t0;
        if (step == 0 && t > 15f)
        {
            var sp = Resources.FindObjectsOfTypeAll<GameObject>().First(g => g.name == "Spawner" && g.transform.parent == null);
            beer = sp.transform.Find("CreateItems").GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "Beer");
            Probe.L("beer creator " + (beer != null) + ", beer cases now " + CountBeer() + ", states: " + (beer != null ? string.Join(",", beer.FsmStates.Select(s => s.Name).ToArray()) : ""));
            if (beer != null) beer.Fsm.Event(beer.FsmEvents.First(e => e.Name == "MSCCOOP_SPAWN")); // as if we bought one
            step++;
        }
        else if (step == 1 && t > 18f)
        {
            Probe.L("after local spawn: beer cases " + CountBeer());
            // the other player bought one: id beercase77 at our feet
            var w = Core.I.net.Writer(Msg.Spawn);
            int cid = Ids.Of(beer.transform, "creator:" + beer.FsmName);
            w.Write(cid); w.Write("beercase77"); { var v = Core.I.PlayerRoot.position + Core.I.PlayerRoot.forward * 1.5f; w.Write(v.x); w.Write(v.y); w.Write(v.z); }
            w.Write(0f); w.Write(0f); w.Write(0f); w.Write(1f);
            Dev.InjectReceive(((MemoryStream)w.BaseStream).ToArray(), new Member { Id = new Steamworks.CSteamID(76561190000000001UL), Name = "probe" });
            step++;
        }
        else if (step == 2 && t > 21f)
        {
            var b = UnityEngine.Object.FindObjectsOfType<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "Use" && f.FsmVariables.StringVariables.Any(v => v.Name == "ID" && v.Value == "beercase77"));
            Probe.L("after remote spawn: beer cases " + CountBeer() + ", beercase77 " + (b != null ? "exists at " + b.transform.position : "MISSING"));
            // the same message again must not make a second one
            var w = Core.I.net.Writer(Msg.Spawn);
            w.Write(Ids.Of(beer.transform, "creator:" + beer.FsmName)); w.Write("beercase77"); { var v = Core.I.PlayerRoot.position; w.Write(v.x); w.Write(v.y); w.Write(v.z); } w.Write(0f); w.Write(0f); w.Write(0f); w.Write(1f);
            Dev.InjectReceive(((MemoryStream)w.BaseStream).ToArray(), new Member { Id = new Steamworks.CSteamID(76561190000000001UL), Name = "probe" });
            step++;
        }
        else if (step == 3 && t > 24f) { Probe.L("after duplicate message: beer cases " + CountBeer()); Application.CaptureScreenshot("_MSCCoop_shot_spawn.png"); Probe.L("done"); Destroy(gameObject); }
    }
}
