using System;
using UnityEngine;
using MSCCoop;

// dev probe: screenshot every tab of the F9 window plus a notification and the chat overlay
public static class Probe
{
    public static Action<string> L;
    public static void Run(Action<string> log) { L = log; var g = new GameObject("probe_ui"); UnityEngine.Object.DontDestroyOnLoad(g); g.AddComponent<UiTest>(); log("started"); }
}

public class UiTest : MonoBehaviour
{
    float next = -1f; int step;
    void Update()
    {
        if (!Core.I.InGame || Core.I.PlayerRoot == null) return;
        if (next < 0f) { next = Time.realtimeSinceStartup + 10f; return; }
        if (Time.realtimeSinceStartup < next) return;
        next = Time.realtimeSinceStartup + 1.5f;
        switch (step++)
        {
            case 0: Core.I.Chat("probe: hello from the chat"); Core.I.Chat("* ploxo_mne joined"); Core.I.DevShow(0); break;
            case 1: Application.CaptureScreenshot("_MSCCoop_ui_play.png"); break;
            case 2: Core.I.DevShow(1); break;
            case 3: Application.CaptureScreenshot("_MSCCoop_ui_character.png"); break;
            case 4: Core.I.DevShow(2); break;
            case 5: Application.CaptureScreenshot("_MSCCoop_ui_chat.png"); break;
            case 6: Core.I.DevShow(3); break;
            case 7: Application.CaptureScreenshot("_MSCCoop_ui_settings.png"); break;
            case 8: Core.I.DevHide(); Core.I.Toast("Game saved (autosave)"); break;
            case 9: Application.CaptureScreenshot("_MSCCoop_ui_hud.png"); break;
            case 10: Probe.L("done"); Destroy(gameObject); break;
        }
    }
}
