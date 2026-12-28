using System.Collections;
using BepInEx.Unity.IL2CPP.Utils;
using HarmonyLib;
using Rlyeh.Localizer.Core;
using Rog.View;
using TMPro;
using UnityEngine;

namespace Rlyeh.Localizer;

// Separate event-page adapter. Acquisition and shop playback are never owned.
// Keep its lifetime and generations independent from the acquisition adapter.
internal sealed class ApocalypseEventLocalizer
{
    internal sealed class State
    {
        internal TMP_Typewriter View = null!;
        internal RogueEventStoryPage Page = null!;
        internal readonly RevisionSlot Slot = new();
        internal string Source = "", Bound = "";
        internal string? Ready;
        internal bool Pending;
        internal Coroutine? Waiter;
        internal float Deadline;
    }
    private readonly Plugin plugin;
    private readonly Dictionary<int, State> states = new();
    private readonly HashSet<int> nativeCalls = new();
    internal ApocalypseEventLocalizer(Plugin plugin) => this.plugin = plugin;
    internal static RogueEventStoryPage? Owner(TMP_Typewriter view)
    {
        if (!view) return null;
        var page = view.GetComponentInParent<RogueEventStoryPage>(true);
        return page && page.m_typewriter == view ? page : null;
    }
    internal static bool Owns(TMP_Text text)
    {
        var page = text.GetComponentInParent<RogueEventStoryPage>(true);
        return page && page.m_typewriter && page.m_typewriter.m_text == text;
    }
    private void Native(TMP_Typewriter view, Action action)
    {
        int id = view.GetInstanceID(); bool added = nativeCalls.Add(id);
        try { action(); } finally { if (added) nativeCalls.Remove(id); }
    }
    private void Trace(State state, string message)
    {
        if (plugin.Trace) plugin.Log.LogInfo($"APOCALYPSE_EVENT {message} id={state.View.GetInstanceID()} frame={Time.frameCount}");
    }
    private bool Current(State state) => state.View && state.View.isActiveAndEnabled &&
        Owner(state.View) == state.Page &&
        TmpBufferLocalizer.ReadCurrentSource(state.View.m_text) == state.Bound;
    private string Validate(State state, string target)
    {
        try { TextCatalog.ValidateControls(state.Source, target); return target; }
        catch (InvalidDataException) { return state.Source; }
    }
    private void Bind(State state, string value)
    {
        var view = state.View;
        if (!view.m_isInitialized) Native(view, view.Initialize);
        if (UiLocalizer.HasKorean(value)) plugin.Ui?.EnsureTmpFont(view.m_text);
        state.Bound = value;
        Native(view, () => view.SetText(value));
    }
    private void StopWait(State state)
    {
        state.Pending = false; state.Slot.Invalidate();
        if (state.View && state.Waiter != null)
        {
            state.View.StopCoroutine(state.Waiter);
            if (state.View.m_coroutine == state.Waiter) state.View.m_coroutine = null;
        }
        state.Waiter = null;
    }
    private void CancelQuietly(State state)
    {
        StopWait(state);
        if (!state.View || !state.View.IsPlaying) return;
        var done = state.View.OnCompleteAction;
        state.View.OnCompleteAction = null;
        try { Native(state.View, state.View.SkipToEnd); }
        finally { if (state.View) state.View.OnCompleteAction = done; }
    }
    private void Prepare(State state)
    {
        long revision = state.Slot.Begin(state.Source);
        state.Ready = null; state.Pending = false;
        if (!plugin.Mode.Enabled || plugin.Ui == null || !UiLocalizer.HasJapanese(state.Source))
        { state.Ready = state.Source; return; }
        string context = UiLocalizer.Context(state.View);
        if (plugin.Service.TryGetReady(state.Source, "ui", out string ready, context))
        { state.Ready = Validate(state, ready); return; }
        state.Pending = true;
        state.Deadline = Time.realtimeSinceStartup + 8;
        string source = state.Source;
        bool accepted = plugin.Service.Request(source, "ui", (value, error) =>
        {
            if (!Current(state) || !state.Pending || !state.Slot.Accepts(revision, source)) return;
            state.Ready = error == null && value != null ? Validate(state, value) : source;
        }, context, presentation: true);
        if (!accepted) { state.Pending = false; state.Ready = source; }
    }
    // ContinuePlay can leave page.m_story pointing at the initial story. Read
    // the actual native playback input, never that potentially stale model.
    // SetText/UniTask/IsPlaying are deliberately not hooked.
    internal bool Play(TMP_Typewriter view)
    {
        var owner = Owner(view);
        if (!owner || nativeCalls.Contains(view.GetInstanceID())) return true;
        string input = TmpBufferLocalizer.ReadCurrentSource(view.m_text) ?? "";
        int id = view.GetInstanceID();
        if (states.TryGetValue(id, out var old) && old.View == view)
        {
            if (input == old.Bound) input = old.Source;
            CancelQuietly(old);
        }
        var state = new State { View = view, Page = owner!, Source = input };
        states[id] = state;
        Prepare(state);
        if (state.Ready != null)
        {
            Bind(state, state.Ready);
            Trace(state, "native-ready");
            return true;
        }
        StartWait(state);
        return false;
    }
    private void StartWait(State state)
    {
        Bind(state, "");
        // A real coroutine keeps even inlined native IsPlaying checks true.
        // Do not patch IsPlaying or create a synthetic completion callback.
        state.Waiter = state.View.StartCoroutine(Wait(state));
        state.View.m_coroutine = state.Waiter;
        Trace(state, "waiting nativeIsPlaying=" + state.View.IsPlaying);
    }
    private IEnumerator Wait(State state)
    {
        yield return null; // let StartCoroutine publish its actual handle first
        while (Current(state) && state.Pending && state.Ready == null && Time.realtimeSinceStartup < state.Deadline)
            yield return null;
        if (!Current(state) || !state.Pending) yield break;
        state.Pending = false; state.Slot.Invalidate();
        state.View.m_coroutine = null; state.Waiter = null;
        Bind(state, state.Ready ?? state.Source);
        Trace(state, state.Ready != null ? "translation-ready" : "timeout-original");
        Native(state.View, state.View.Play);
    }
    internal void SkipPending(TMP_Typewriter view)
    {
        if (!Owner(view) || nativeCalls.Contains(view.GetInstanceID()) ||
            !states.TryGetValue(view.GetInstanceID(), out var state) || !state.Pending) return;
        string value = state.Ready ?? state.Source;
        StopWait(state); Bind(state, value);
        Native(view, view.Play);
        Trace(state, "pending-skip"); // caller's original Skip invokes completion
    }
    internal void Release(RogueEventStoryPage owner)
    {
        foreach (var pair in states.Where(x => x.Value.Page == owner).ToArray())
        {
            CancelQuietly(pair.Value);
            states.Remove(pair.Key);
        }
    }
    internal void Tick()
    {
        foreach (var pair in states.ToArray())
        {
            var state = pair.Value;
            if (!state.View) { state.Slot.Invalidate(); states.Remove(pair.Key); }
            else if (!Current(state) && state.Pending) StopWait(state);
        }
    }
    internal void ResetForMode()
    {
        foreach (var state in states.Values.ToArray())
        {
            if (!state.View) continue;
            bool resume = state.Pending || state.View.IsPlaying;
            CancelQuietly(state);
            if (!Current(state))
            {
                // Do not overwrite input already replaced by the next native event.
                if (Owner(state.View) == state.Page &&
                    TmpBufferLocalizer.ReadCurrentSource(state.View.m_text) == state.Bound)
                    Bind(state, state.Source);
                continue;
            }
            Prepare(state);
            if (resume && state.Ready == null) { StartWait(state); continue; }
            StopWait(state); Bind(state, state.Ready ?? state.Source);
            if (resume) Native(state.View, state.View.Play);
            else
            {
                var done = state.View.OnCompleteAction; state.View.OnCompleteAction = null;
                try { Native(state.View, state.View.Play); Native(state.View, state.View.SkipToEnd); }
                finally { if (state.View) state.View.OnCompleteAction = done; }
            }
            Trace(state, "mode=" + plugin.Mode.Enabled);
        }
    }
}

[HarmonyPatch(typeof(TMP_Typewriter), nameof(TMP_Typewriter.Play))]
internal static class ApocalypseEventPlayPatch
{
    private static bool Prefix(TMP_Typewriter __instance) => !Hooks.Events.Active || Plugin.Instance.ApocalypseEvents.Play(__instance);
}
[HarmonyPatch(typeof(TMP_Typewriter), nameof(TMP_Typewriter.SkipToEnd))]
internal static class ApocalypseEventSkipPatch
{
    private static void Prefix(TMP_Typewriter __instance)
    {
        if (Hooks.Events.Active) Plugin.Instance.ApocalypseEvents.SkipPending(__instance);
    }
}
[HarmonyPatch]
internal static class ApocalypseEventInputPatch
{
    private static System.Reflection.MethodBase[] TargetMethods() => new[] {
        AccessTools.Method(typeof(RogueEventStoryPage), nameof(RogueEventStoryPage.OnNextClick)),
        AccessTools.Method(typeof(RogueEventStoryPage), nameof(RogueEventStoryPage.OnMessageSkipClick)),
        AccessTools.Method(typeof(RogueEventStoryPage), nameof(RogueEventStoryPage.OnBackgroundClick)) };
    private static void Prefix(RogueEventStoryPage __instance)
    {
        if (Hooks.Events.Active) Plugin.Instance.ApocalypseEvents.SkipPending(__instance.m_typewriter);
    }
}
[HarmonyPatch]
internal static class ApocalypseEventReplacePatch
{
    private static System.Reflection.MethodBase[] TargetMethods() => new[] {
        AccessTools.Method(typeof(RogueEventStoryPage), nameof(RogueEventStoryPage.Setup)),
        AccessTools.Method(typeof(RogueEventStoryPage), nameof(RogueEventStoryPage.ContinuePlay)) };
    private static void Prefix(RogueEventStoryPage __instance)
    {
        if (Hooks.Events.Active) Plugin.Instance.ApocalypseEvents.Release(__instance);
    }
}
