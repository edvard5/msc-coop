using System;
using System.IO;
using System.Linq;
using UnityEngine;
using MSCCoop;

// dev probe: play the other player's side of item sync into our game (claim, movement stream, rest) and check the result
public static class Probe
{
    public static Action<string> L;
    public static void Run(Action<string> log) { L = log; var g = new GameObject("probe_items"); UnityEngine.Object.DontDestroyOnLoad(g); g.AddComponent<ItemTest>(); log("started"); }
}

public class ItemTest : MonoBehaviour
{
    float t0 = -1f, tNext; int step; Rigidbody rb; int id; Vector3 start, target; Member friend;
    static void Vec(BinaryWriter w, Vector3 v) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
    static void Quat(BinaryWriter w, Quaternion q) { w.Write(q.x); w.Write(q.y); w.Write(q.z); w.Write(q.w); }
    void Send(BinaryWriter w) { Dev.InjectReceive(((MemoryStream)w.BaseStream).ToArray(), friend); }

    void Update()
    {
        if (!Core.I.InGame || Core.I.PlayerRoot == null) return;
        if (t0 < 0f) { t0 = Time.realtimeSinceStartup; return; }
        float t = Time.realtimeSinceStartup - t0;
        if (step == 0 && t > 15f)
        {
            friend = new Member { Id = new Steamworks.CSteamID(76561190000000002UL), Name = "fakefriend" };
            // an ordinary item lying near the player
            rb = UnityEngine.Object.FindObjectsOfType<Rigidbody>().Where(r => r.gameObject.layer == LayerMask.NameToLayer("Parts") && !r.isKinematic && r.mass < 5f && r.transform.root.name == "ITEMS")
                .OrderBy(r => (r.position - Core.I.PlayerRoot.position).sqrMagnitude).FirstOrDefault();
            if (rb == null) { Probe.L("no item found"); Destroy(gameObject); return; }
            id = Ids.Of(rb.gameObject); start = rb.position; target = start + new Vector3(1.5f, 0.6f, 0f);
            Probe.L("item " + rb.name + " id " + id + " at " + start + " kinematic " + rb.isKinematic);
            var w = Core.I.net.Writer(Msg.ItemClaim); w.Write(id); Send(w);
            step++; tNext = t;
        }
        else if (step >= 1 && step <= 20 && t >= tNext)
        {
            // 20 states over 1.3 s moving the item to target (as if carried)
            float k = step / 20f;
            var w = Core.I.net.Writer(Msg.ItemState);
            w.Write(Time.realtimeSinceStartup); w.Write((byte)1);
            w.Write(id); Vec(w, Vector3.Lerp(start, target, k)); Quat(w, Quaternion.identity); Vec(w, (target - start) / 1.3f); Vec(w, Vector3.zero);
            Send(w);
            if (step == 10) Probe.L("mid-stream: kinematic " + rb.isKinematic + " at " + rb.position);
            step++; tNext = t + 0.066f;
        }
        else if (step == 21 && t >= tNext + 0.5f)
        {
            var w = Core.I.net.Writer(Msg.ItemRest); w.Write(id); Vec(w, target); Quat(w, Quaternion.identity); Send(w);
            step++; tNext = t;
        }
        else if (step == 22 && t >= tNext + 1f)
        {
            Probe.L("after rest: at " + rb.position + " (target " + target + ", off by " + (rb.position - target).magnitude.ToString("0.00") + " m), kinematic " + rb.isKinematic);
            Probe.L(rb.isKinematic ? "FAIL: item left frozen" : (rb.position - target).magnitude < 0.3f ? "PASS" : "FAIL: wrong place");
            Probe.L("done"); Destroy(gameObject);
        }
    }
}
