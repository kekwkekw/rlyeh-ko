using HarmonyLib;
using Rlyeh.Localizer.Core;
using Rog.View;
using TMPro;
using UnityEngine;

namespace Rlyeh.Localizer;

// A native typewriter retains per-character alpha and mesh references. Its input
// must be final before Play; it cannot share the late generic TMP replacement path.
internal sealed class TypewriterLocalizer
{
    private sealed class State
    {
        internal TMP_Typewriter View = null!;
        internal readonly RevisionSlot Slot = new();
        internal string Source = "";
        internal string? Ready;
        internal bool PlayRequested, Started, Pending, WasActive;
        internal float Deadline;
    }
    private readonly Plugin plugin;
    private readonly Dictionary<int, State> states = new();
    private int nativeDepth;
    internal TypewriterLocalizer(Plugin plugin) => this.plugin = plugin;
    internal static bool Owns(TMP_Text text)
    {
        var owner = text.GetComponentInParent<TMP_Typewriter>(true);
        return owner && (!owner.m_text || owner.m_text == text);
    }
    private void Native(Action action)
    {
        nativeDepth++;
        try { action(); } finally { nativeDepth--; }
    }
    private void CancelEffect(TMP_Typewriter view)
    {
        // Skip owns tween/coroutine cleanup. Cancellation must not advance the
        // acquisition sequence through its completion callback.
        var done = view.OnCompleteAction;
        view.OnCompleteAction = null;
        try { Native(view.SkipToEnd); }
        finally { if (view) view.OnCompleteAction = done; }
    }
    internal void SetText(TMP_Typewriter view, ref string source)
    {
        if (nativeDepth > 0) return;
        int id = view.GetInstanceID();
        if (!states.TryGetValue(id, out var state) || state.View != view)
            states[id] = state = new() { View = view };
        else if (state.Started) CancelEffect(view);
        state.Source = source ?? "";
        state.PlayRequested = state.Started = false;
        state.WasActive = view.isActiveAndEnabled;
        Prepare(state);
        source = state.Ready ?? "";
        EnsureFont(view, source);
    }
    private void EnsureFont(TMP_Typewriter view, string text)
    {
        if (!view.m_isInitialized) Native(view.Initialize);
        if (view.m_text && UiLocalizer.HasKorean(text)) plugin.Ui?.EnsureTmpFont(view.m_text);
    }
    private void Prepare(State state)
    {
        long revision = state.Slot.Begin(state.Source);
        state.Pending = false;
        state.Ready = null;
        if (!plugin.Mode.Enabled || plugin.Ui == null || !UiLocalizer.HasJapanese(state.Source))
        { state.Ready = state.Source; return; }
        string context = UiLocalizer.Context(state.View);
        if (plugin.Service.TryGetReady(state.Source, "ui", out string ready, context))
        { state.Ready = Validate(state.Source, ready); return; }
        state.Pending = true;
        state.Deadline = Time.realtimeSinceStartup + 8;
        string original = state.Source;
        bool accepted = plugin.Service.Request(original, "ui", (value, error) =>
        {
            if (!state.View || !state.Pending || !state.Slot.Accepts(revision, original)) return;
            state.Pending = false;
            state.Ready = error == null && value != null ? Validate(original, value) : original;
            ApplyReady(state);
        }, context);
        if (!accepted) { state.Pending = false; state.Ready = original; }
    }
    private string Validate(string source, string target)
    {
        try { TextCatalog.ValidateControls(source, target); return target; }
        catch (InvalidDataException) { plugin.Log.LogWarning("Typewriter controls changed; original retained"); return source; }
    }
    private void Bind(State state)
    {
        string text = state.Ready ?? state.Source;
        EnsureFont(state.View, text);
        Native(() => state.View.SetText(text));
    }
    private void ApplyReady(State state)
    {
        if (state.Started) return;
        Bind(state);
        if (state.PlayRequested && state.View.isActiveAndEnabled)
        {
            state.Started = true;
            Native(state.View.Play);
        }
    }
    internal bool Play(TMP_Typewriter view)
    {
        if (nativeDepth > 0 || !states.TryGetValue(view.GetInstanceID(), out var state)) return true;
        if (!state.WasActive && view.isActiveAndEnabled && !state.Pending) Prepare(state);
        state.WasActive = view.isActiveAndEnabled;
        state.PlayRequested = true;
        if (state.Pending) return false;
        // Native SetText may have prepared Japanese text before its asynchronous
        // translation. Rebind once, before Play captures any glyph references.
        Bind(state);
        state.Started = true;
        return true;
    }
    internal void Skip(TMP_Typewriter view)
    {
        if (nativeDepth > 0 || !states.TryGetValue(view.GetInstanceID(), out var state)) return;
        bool waiting = state.Pending;
        state.Pending = false;
        state.Slot.Invalidate();
        if (waiting)
        {
            state.Ready = plugin.Mode.Enabled && plugin.Service.TryGetReady(state.Source, "ui", out string value)
                ? Validate(state.Source, value) : state.Source;
            Bind(state);
            // Give the native Skip path a real running effect so completion has
            // exactly the same semantics as skipping a warm-cache animation.
            if (state.PlayRequested) Native(view.Play);
        }
        state.PlayRequested = false;
        state.Started = true;
    }
    internal void Remove(TMP_Typewriter view)
    {
        if (states.Remove(view.GetInstanceID(), out var state)) state.Slot.Invalidate();
    }
    internal bool IsWaiting(TMP_Typewriter view) => nativeDepth == 0 &&
        states.TryGetValue(view.GetInstanceID(), out var state) && state.Pending && state.PlayRequested;
    internal void Tick()
    {
        foreach (var pair in states.ToArray())
        {
            var state = pair.Value;
            if (!state.View) { state.Slot.Invalidate(); states.Remove(pair.Key); continue; }
            if (!state.View.isActiveAndEnabled && state.WasActive)
            {
                if (state.Started) CancelEffect(state.View);
                state.Pending = false; state.Slot.Invalidate();
                state.Started = false;
                state.PlayRequested = false; state.Ready = state.Source;
                state.WasActive = false;
                continue;
            }
            if (state.View.isActiveAndEnabled && !state.WasActive)
            {
                state.WasActive = true;
                state.Started = false;
                Prepare(state);
                if (state.Ready != null) ApplyReady(state);
            }
            if (state.Pending && Time.realtimeSinceStartup >= state.Deadline)
            {
                state.Pending = false; state.Slot.Invalidate(); state.Ready = state.Source;
                plugin.Log.LogWarning("Typewriter translation timed out; original effect retained");
                ApplyReady(state);
            }
        }
    }
    internal void ResetForMode()
    {
        foreach (var state in states.Values.ToArray())
        {
            if (!state.View) continue;
            if (!state.View.isActiveAndEnabled)
            {
                CancelEffect(state.View);
                state.Slot.Invalidate();
                state.Pending = state.Started = state.PlayRequested = state.WasActive = false;
                state.Ready = state.Source;
                Bind(state);
                continue; // Never start a coroutine on an inactive pooled view.
            }
            bool resume = state.Pending && state.PlayRequested || state.View.IsPlaying;
            bool completed = state.Started && !resume;
            CancelEffect(state.View);
            state.Started = false; state.PlayRequested = resume;
            Prepare(state);
            if (completed)
            {
                // Do not replay an already completed acquisition or call its
                // callback again just because the user changed the language.
                state.Pending = false; state.Slot.Invalidate();
                state.Ready ??= state.Source;
                Bind(state);
                var done = state.View.OnCompleteAction;
                state.View.OnCompleteAction = null;
                try { Native(state.View.Play); Native(state.View.SkipToEnd); }
                finally { if (state.View) state.View.OnCompleteAction = done; }
                state.Started = true;
            }
            else if (state.Ready != null) ApplyReady(state);
            else Native(() => state.View.SetText(""));
        }
    }
}

[HarmonyPatch(typeof(TMP_Typewriter), nameof(TMP_Typewriter.SetText))]
internal static class TypewriterSetTextPatch
{
    private static void Prefix(TMP_Typewriter __instance, ref string __0) => Plugin.Instance.Typewriters.SetText(__instance, ref __0);
}
[HarmonyPatch(typeof(TMP_Typewriter), nameof(TMP_Typewriter.Play))]
internal static class TypewriterPlayPatch
{
    private static bool Prefix(TMP_Typewriter __instance) => Plugin.Instance.Typewriters.Play(__instance);
}
[HarmonyPatch(typeof(TMP_Typewriter), nameof(TMP_Typewriter.SkipToEnd))]
internal static class TypewriterSkipPatch
{
    private static void Prefix(TMP_Typewriter __instance) => Plugin.Instance.Typewriters.Skip(__instance);
}
[HarmonyPatch(typeof(TMP_Typewriter), nameof(TMP_Typewriter.IsPlaying), MethodType.Getter)]
internal static class TypewriterIsPlayingPatch
{
    // Callers awaiting the native effect must not mistake translation preparation
    // for completion and close the page before its first glyph can appear.
    private static void Postfix(TMP_Typewriter __instance, ref bool __result) =>
        __result |= Plugin.Instance.Typewriters.IsWaiting(__instance);
}
[HarmonyPatch(typeof(TMP_Typewriter), nameof(TMP_Typewriter.OnDestroy))]
internal static class TypewriterDestroyPatch
{
    private static void Prefix(TMP_Typewriter __instance) => Plugin.Instance.Typewriters.Remove(__instance);
}
