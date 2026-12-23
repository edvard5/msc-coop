using System;
using UnityEngine;
using MSCCoop;

// dev probe: every tab of the F9 window, the cursor and control lock, the voice codec through "hear myself"
public static class Probe
{
    public static Action<string> L;
    public static void Run(Action<string> log) { L = log; var g = new GameObject("probe_ui2"); UnityEngine.Object.DontDestroyOnLoad(g); g.AddComponent<UiTest2>(); log("started"); }
}

public class UiTest2 : MonoBehaviour
{
    float next = -1f; int step;
    void Update()
    {
        if (!Core.I.InGame || Core.I.PlayerRoot == null) return;
        if (next < 0f) { next = Time.realtimeSinceStartup + 10f; return; }
        if (Time.realtimeSinceStartup < next) return;
        next = Time.realtimeSinceStartup + 1.5f;
        var inMenu = HutongGames.PlayMaker.FsmVariables.GlobalVariables.FindFsmBool("PlayerInMenu");
        switch (step++)
        {
            case 0: Core.I.DevShow(0); break;
            case 1: Probe.L("window open: cursor " + Cursor.lockState + " visible " + Cursor.visible + ", PlayerInMenu " + (inMenu != null && inMenu.Value)); Application.CaptureScreenshot("_MSCCoop_ui2_play.png"); break;
            case 2: Character.Local.Body = ""; Character.Save(); Core.I.DevShow(1); break;
            case 3: break;
            case 4: Application.CaptureScreenshot("_MSCCoop_ui2_character.png"); break;
            case 5: VoiceSettings.Loopback = true; VoiceSettings.Mode = MicMode.Always; Core.I.DevShow(3); break;
            case 6: break;
            case 7: Probe.L("voice: problem=" + (Core.I.voiceChat.Problem ?? "none") + " level=" + Core.I.voiceChat.MicLevel.ToString("0.00") + " talking=" + Core.I.voiceChat.Talking + " devices=" + string.Join("|", Microphone.devices)); Application.CaptureScreenshot("_MSCCoop_ui2_voice.png"); break;
            case 8: VoiceSettings.Loopback = false; VoiceSettings.Load(); Core.I.DevShow(0); Core.I.save.SaveNow("probe"); break;
            case 9: break;
            case 10: Probe.L("after Save now with the window open: cursor " + Cursor.lockState + " visible " + Cursor.visible + ", PlayerInMenu " + (inMenu != null && inMenu.Value)); Application.CaptureScreenshot("_MSCCoop_ui2_aftersave.png"); Core.I.DevShow(4); break;
            case 11: Application.CaptureScreenshot("_MSCCoop_ui2_settings.png"); break;
            case 12: Core.I.DevHide(); break;
            case 13: Probe.L("window closed: cursor " + Cursor.lockState + ", PlayerInMenu " + (inMenu != null && inMenu.Value)); Character.Local.Body = ""; Character.Save(); Probe.L("done"); Destroy(gameObject); break;
        }
    }
}
