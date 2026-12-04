using HarmonyLib;
using Rog.View;
using UnityEngine;
using System.Text.Json;

namespace Rlyeh.Localizer;

// Read-only live-event diagnostics. Never hooks a UniTask return or invokes a
// game model, command, callback, text getter, mesh rebuild or playback method.
internal static class ApocalypseTypingProbe
{
    private static readonly Dictionary<int, RogueEventStoryPage> pages = new();
    private static readonly Dictionary<int, string> previous = new();
    private static float nextScan;
    internal static void Call(TMP_Typewriter view, string method)
    {
        var page = view.GetComponentInParent<RogueEventStoryPage>(true);
        if (!page || page.m_typewriter != view) return;
        pages[page.GetInstanceID()] = page;
        Plugin.Instance.Log.LogInfo($"EVENT_CALL {method} frame={Time.frameCount} text={JsonSerializer.Serialize(TmpBufferLocalizer.ReadCurrentSource(view.m_text))}");
    }
    internal static void Tick()
    {
        try
        {
            if (Time.realtimeSinceStartup > nextScan)
            {
                nextScan = Time.realtimeSinceStartup + .3f;
                foreach (var page in Resources.FindObjectsOfTypeAll<RogueEventStoryPage>())
                    if (page && page.gameObject.scene.IsValid()) pages[page.GetInstanceID()] = page;
            }
            foreach (var pair in pages.ToArray())
            {
                var page = pair.Value;
                if (!page) { pages.Remove(pair.Key); continue; }
                var view = page.m_typewriter;
                if (!view || !view.m_text || !view.isActiveAndEnabled) continue;
                var text = view.m_text;
                var glyphs = new List<char>(); var alpha = new List<byte>();
                var info = text.textInfo;
                if (info != null) for (int i=0; i<info.characterCount; i++)
                {
                    var c=info.characterInfo[i];
                    if (!c.isVisible) continue;
                    glyphs.Add(c.character);
                    alpha.Add(info.meshInfo[c.materialReferenceIndex].colors32[c.vertexIndex].a);
                }
                string row = JsonSerializer.Serialize(new {
                    id=pair.Key, model=page.m_story?.Text, raw=TmpBufferLocalizer.ReadCurrentSource(text),
                    glyphs=new string(glyphs.ToArray()), alpha, alphaSize=view.m_alphaBuffer?.Length,
                    playing=view.IsPlaying, revision=view.m_revision, acquisition=AcquisitionTextLocalizer.Owns(text)
                });
                if (previous.GetValueOrDefault(pair.Key)==row) continue;
                previous[pair.Key]=row;
                Plugin.Instance.Log.LogInfo($"EVENT_FRAME {row} frame={Time.frameCount}");
            }
        }
        catch (Exception ex) { Plugin.Instance.Log.LogWarning("EVENT_PROBE " + ex.Message); }
    }
}
[HarmonyPatch(typeof(TMP_Typewriter), nameof(TMP_Typewriter.Play))]
internal static class ApocalypseObservePlay
{
    private static void Prefix(TMP_Typewriter __instance) => ApocalypseTypingProbe.Call(__instance, "Play");
}
[HarmonyPatch(typeof(TMP_Typewriter), nameof(TMP_Typewriter.SkipToEnd))]
internal static class ApocalypseObserveSkip
{
    private static void Prefix(TMP_Typewriter __instance) => ApocalypseTypingProbe.Call(__instance, "SkipToEnd");
}
