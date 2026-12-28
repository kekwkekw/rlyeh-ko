using System.Collections;
using BepInEx.Unity.IL2CPP.Utils;
using HarmonyLib;
using Rlyeh.Localizer.Core;
using Rog.View;
using TMPro;
using UnityEngine;

namespace Rlyeh.Localizer;

// Only the exact page -> controller -> catchphrase -> typewriter reference chain
// can opt in. Never infer ownership from a shared TMP_Typewriter component alone.
internal sealed class AcquisitionTextLocalizer
{
    internal sealed class State
    {
        internal TMP_Typewriter View = null!;
        internal UnitAcquireActionController Controller = null!;
        internal readonly RevisionSlot Slot = new();
        internal string Source = "", Bound = "";
        internal string? Ready;
        internal bool Pending;
        internal string LastTrace = "";
        internal Coroutine? Waiter;
        internal float Deadline;
    }
    private readonly Plugin plugin;
    private readonly Dictionary<int, State> states = new();
    private readonly HashSet<int> nativeCalls = new();
    internal AcquisitionTextLocalizer(Plugin plugin) => this.plugin = plugin;
    internal static UnitAcquireActionController? Owner(TMP_Typewriter view)
    {
        if (!view) return null;
        var phrase = view.GetComponentInParent<UnitCatchphraseView>(true);
        if (!phrase || phrase.m_typewriter != view) return null;
        var controller = phrase.GetComponentInParent<UnitAcquireActionController>(true);
        if (!controller || controller.m_catchphrase != phrase) return null;
        var page = controller.GetComponentInParent<UnitAcquirePage>(true);
        return page && page.m_actionController == controller ? controller : null;
    }
    internal static bool Owns(TMP_Text text)
    {
        var phrase = text.GetComponentInParent<UnitCatchphraseView>(true);
        return phrase && phrase.m_typewriter && phrase.m_typewriter.m_text == text && Owner(phrase.m_typewriter);
    }
    private void Native(TMP_Typewriter view, Action action)
    {
        int id = view.GetInstanceID(); bool added = nativeCalls.Add(id);
        try { action(); } finally { if (added) nativeCalls.Remove(id); }
    }
    private void Trace(State state, string message)
    {
        if (plugin.Trace) plugin.Log.LogInfo($"ACQUISITION {message} id={state.View.GetInstanceID()} frame={Time.frameCount}");
    }
    private bool Current(State state) => state.View && state.View.isActiveAndEnabled &&
        Owner(state.View) == state.Controller;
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
    // This is the native caller's observed void Play boundary. SetText can be
    // inlined/bypassed, and UniTask-returning methods are deliberately unpatched.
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
        var state = new State { View = view, Controller = owner!, Source = input };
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
    internal void Release(UnitAcquireActionController owner)
    {
        foreach (var pair in states.Where(x => x.Value.Controller == owner).ToArray())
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
            else if (plugin.Trace && Current(state)) TraceFrame(state);
        }
    }
    internal void ResetForMode()
    {
        foreach (var state in states.Values.ToArray())
        {
            if (!state.View) continue;
            bool resume = state.Pending || state.View.IsPlaying;
            CancelQuietly(state);
            if (!Current(state)) { Bind(state, state.Source); continue; }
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
    private void TraceFrame(State state)
    {
        var text = state.View.m_text;
        var info = text.textInfo;
        if (info == null) return;
        var glyphs = new List<char>(); var alpha = new List<byte>();
        for (int i = 0; i < info.characterCount; i++)
        {
            var c = info.characterInfo[i];
            if (!c.isVisible) continue;
            glyphs.Add(c.character);
            alpha.Add(info.meshInfo[c.materialReferenceIndex].colors32[c.vertexIndex].a);
        }
        string row = System.Text.Json.JsonSerializer.Serialize(new {
            source = state.Source, bound = state.Bound, pending = state.Pending,
            playing = state.View.IsPlaying, glyphs = new string(glyphs.ToArray()), alpha
        });
        if (row == state.LastTrace) return;
        state.LastTrace = row;
        Trace(state, "frame " + row);
    }
}

[HarmonyPatch(typeof(TMP_Typewriter), nameof(TMP_Typewriter.Play))]
internal static class AcquisitionPlayPatch
{
    private static bool Prefix(TMP_Typewriter __instance) => !Hooks.Acquisition.Active || Plugin.Instance.Acquisition.Play(__instance);
}
[HarmonyPatch(typeof(TMP_Typewriter), nameof(TMP_Typewriter.SkipToEnd))]
internal static class AcquisitionSkipPatch
{
    private static void Prefix(TMP_Typewriter __instance)
    {
        if (Hooks.Acquisition.Active) Plugin.Instance.Acquisition.SkipPending(__instance);
    }
}
[HarmonyPatch(typeof(UnitCatchphraseView), nameof(UnitCatchphraseView.OnNextClick))]
internal static class AcquisitionNextPatch
{
    private static void Prefix(UnitCatchphraseView __instance)
    {
        if (Hooks.Acquisition.Active) Plugin.Instance.Acquisition.SkipPending(__instance.m_typewriter);
    }
}
[HarmonyPatch]
internal static class AcquisitionReleasePatch
{
    private static System.Reflection.MethodBase[] TargetMethods() => new[] {
        AccessTools.Method(typeof(UnitAcquireActionController), nameof(UnitAcquireActionController.Clear)),
        AccessTools.Method(typeof(UnitAcquireActionController), nameof(UnitAcquireActionController.OnSkipClick)) };
    private static void Prefix(UnitAcquireActionController __instance)
    {
        if (Hooks.Acquisition.Active) Plugin.Instance.Acquisition.Release(__instance);
    }
}
