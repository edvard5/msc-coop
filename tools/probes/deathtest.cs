using System;
using System.Linq;
using UnityEngine;
using HutongGames.PlayMaker;
using MSCCoop;

public static class Probe
{
    public static Action<string> L;
    public static void Run(Action<string> log) { L = log; var g = new GameObject("probe_death"); UnityEngine.Object.DontDestroyOnLoad(g); g.AddComponent<DeathTest>(); log("started"); }
}

public class DeathTest : MonoBehaviour
{
    float t0 = -1f; int step; Vector3 before; PlayMakerFSM fsm;
    void Update()
    {
        if (!Core.I.InGame || Core.I.PlayerRoot == null) return;
        if (t0 < 0f) { t0 = Time.realtimeSinceStartup; return; }
        float t = Time.realtimeSinceStartup - t0;
        if (step == 0 && t > 20f)
        {
            Probe.L("in lobby: " + Core.I.net.InLobby);
            fsm = Resources.FindObjectsOfTypeAll<PlayMakerFSM>().First(f => f.FsmName == "Activate Dead Body" && f.name == "Death" && f.gameObject.hideFlags == HideFlags.None);
            before = Core.I.PlayerRoot.position;
            FsmVariables.GlobalVariables.FindFsmFloat("PlayerThirst").Value = 90f;
            fsm.FsmVariables.FindFsmBool("Wasp").Value = true;
            fsm.gameObject.SetActive(true); // as the wasp sting does
            step++;
        }
        else if (step == 1 && t > 24f)
        {
            var p = Core.I.PlayerRoot;
            Probe.L("death object active: " + fsm.gameObject.activeSelf);
            Probe.L("CharacterMotor kept: " + (p.GetComponent("CharacterMotor") != null) + ", controller: " + (p.GetComponent<CharacterController>() != null) + ", FPSCamera active: " + (GameObject.Find("PLAYER/Pivot/AnimPivot/Camera/FPSCamera") != null));
            Probe.L("moved from " + before + " to " + p.position + " (" + (p.position - before).magnitude.ToString("0") + " m); thirst " + FsmVariables.GlobalVariables.FindFsmFloat("PlayerThirst").Value);
            var go = GameObject.Find("GameOverScreen"); Probe.L("game over screen: " + (go != null && go.activeInHierarchy));
            Application.CaptureScreenshot("_MSCCoop_death.png");
            step++;
        }
        else if (step == 2 && t > 27f) { Probe.L("done"); Destroy(gameObject); }
    }
}
