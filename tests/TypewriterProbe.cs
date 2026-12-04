using System.Text.Json;
using Rog.View;
using TMPro;
using UnityEngine;

namespace Rlyeh.Localizer;

// Opt-in diagnostic build. A synthetic canvas calls the game's real native
// typewriter; no exchange, reward, account model or network API is called.
internal static class TypewriterProbe
{
    private const string Quote = "貴方にプレゼントを！\r\n喜びでいっぱいの夜にいたしましょう♪";
    private static GameObject? root;
    private static TMP_Typewriter view = null!;
    private static TextMeshProUGUI text = null!;
    private static string cold = "", original = "", stable = "", label = "";
    private static int stage = -1, completions, failures, frames, progressive;
    private static float since, actionAt;
    private static bool acted, active, savedMode, sawPlaying;
    private static readonly HashSet<string> reported = new();
    private static string LogPath => Path.Combine(BepInEx.Paths.GameRootPath, "typewriter-probe.jsonl");
    private static void Record(object value) => File.AppendAllText(LogPath, JsonSerializer.Serialize(value) + "\n");
    private static void Check(bool ok, string detail)
    {
        if (!ok) failures++;
        Plugin.Instance.Log.LogInfo($"TYPEWRITER_PROBE {(ok ? "PASS" : "FAIL")} {label}: {detail}");
        Record(new { kind = "check", label, ok, detail });
    }
    internal static void Tick()
    {
        try
        {
            string commandPath = Path.Combine(BepInEx.Paths.GameRootPath, "typewriter-probe.command");
            if (File.Exists(commandPath))
            {
                if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().name != "menu") return;
                if (!UnityEngine.Object.FindObjectsOfType<TextMeshProUGUI>().Any(x => x && x.font)) return;
                string command = File.ReadAllText(commandPath).Trim(); File.Delete(commandPath);
                if (command == "run") Start();
                else if (command == "clear") Clear();
                else if (command == "replay" && view) { view.SetText(Quote); view.Play(); }
            }
            if (view && Input.GetKeyDown(KeyCode.F9)) { view.SetText(Quote); view.Play(); }
            if (view && Input.GetKeyDown(KeyCode.F10)) view.SkipToEnd();
            if (!active || !view) return;
            float elapsed = Time.realtimeSinceStartup - since;
            frames++;
            if (view.IsPlaying)
            {
                sawPlaying = true;
                if (stable.Length == 0) stable = text.m_text;
                if (text.m_text != stable && reported.Add("binding")) Check(false, "text changed inside native playback");
            }
            var alpha = new List<int>();
            var glyphs = new List<char>();
            for (int i = 0; i < text.textInfo.characterCount; i++)
            {
                var ch = text.textInfo.characterInfo[i];
                if (!ch.isVisible) continue;
                alpha.Add(text.textInfo.meshInfo[ch.materialReferenceIndex].colors32[ch.vertexIndex].a);
                glyphs.Add(ch.character);
            }
            if (alpha.Any(x => x > 0) && alpha.Any(x => x < 255)) progressive++;
            if (view.IsPlaying && alpha.Zip(alpha.Skip(1), (a,b) => a + 2 < b).Any(x => x)
                && reported.Add("order")) Check(false, "later glyph visible before earlier glyph");
            Record(new { kind = "frame", label, frame = Time.frameCount, elapsed, raw = text.m_text,
                parsed = text.GetParsedText(), playing = view.IsPlaying, completions,
                glyphs = new string(glyphs.ToArray()), alpha });
            if (!acted && elapsed >= actionAt)
            {
                acted = true;
                if (stage == 2) view.SkipToEnd();
                if (stage == 4) { Plugin.Instance.SetEnabled(false); stable = ""; }
                if (stage == 5) { Plugin.Instance.SetEnabled(true); stable = ""; }
                if (stage == 6) { view.SetText("12345"); view.Play(); stable = ""; }
                if (stage == 8) { Plugin.Instance.SetEnabled(false); stable = ""; }
            }
            if (elapsed < 4.5f) return;
            Check(completions == 1, "completion count=" + completions);
            Check(!view.IsPlaying, "native effect completed");
            Check(alpha.Count > 0 && alpha.All(x => x == 255), "all visible glyphs opaque");
            if (stage == 0 || stage == 1 || stage == 4 || stage == 5)
                Check(sawPlaying && progressive > 2, "native progressive frames=" + progressive);
            if (stage == 3) Check(text.m_text == original || UiLocalizer.HasKorean(text.m_text), "skip retains one complete binding");
            else if (stage == 4 || stage == 7 || stage == 8) Check(text.m_text == original, "original retained/restored");
            else if (stage == 6) Check(text.m_text == "12345", "stale result rejected");
            else Check(UiLocalizer.HasKorean(text.m_text), "Korean bound before effect");
            if (++stage <= 10) Begin();
            else
            {
                active = false; Plugin.Instance.SetEnabled(savedMode);
                view.SetText(Quote); view.Play();
                Plugin.Instance.Log.LogInfo("TYPEWRITER_PROBE FINISHED failures=" + failures);
                Record(new { kind = "finished", failures });
            }
        }
        catch (Exception ex) { active = false; Plugin.Instance.Log.LogError("TYPEWRITER_PROBE " + ex); }
    }
    private static void Start()
    {
        if (root) Clear();
        var template = UnityEngine.Object.FindObjectsOfType<TextMeshProUGUI>().First(x => x && x.font);
        savedMode = Plugin.Instance.Mode.Enabled;
        root = new GameObject("Rlyeh_Typewriter_Probe");
        var canvas = root.AddComponent<Canvas>(); canvas.renderMode = RenderMode.ScreenSpaceOverlay; canvas.sortingOrder = 32000;
        var panel = new GameObject("Panel"); panel.transform.SetParent(root.transform, false);
        var backdrop = panel.AddComponent<UnityEngine.UI.Image>(); backdrop.color = new Color(0.03f, 0.03f, 0.08f, .96f);
        backdrop.rectTransform.sizeDelta = new Vector2(920, 300);
        var owner = new GameObject("NativeTypewriter"); owner.transform.SetParent(root.transform, false);
        var child = new GameObject("Text"); child.transform.SetParent(owner.transform, false);
        text = child.AddComponent<TextMeshProUGUI>();
        text.font = template.font; text.fontSize = 32; text.alignment = TextAlignmentOptions.Center;
        text.rectTransform.sizeDelta = new Vector2(880, 240); text.raycastTarget = false;
        view = owner.AddComponent<TMP_Typewriter>(); view.m_text = text;
        view.m_charDuration = .045f; view.m_fadeDuration = .14f;
        view.m_fadeCurve = AnimationCurve.Linear(0, 0, 1, 1);
        view.Initialize();
        view.OnCompleteAction = (Il2CppSystem.Action)(Action)(() => completions++);
        cold = Quote + "\n検証番号" + DateTime.UtcNow.Ticks;
        stage = 0; failures = 0; active = true; Begin();
    }
    private static void Begin()
    {
        Plugin.Instance.SetEnabled(stage != 5);
        completions = frames = progressive = 0; acted = sawPlaying = false; reported.Clear(); stable = "";
        since = Time.realtimeSinceStartup; actionAt = .5f;
        label = new[] { "cold", "warm", "skip-playing", "skip-pending", "F2-off-playing", "F2-on-playing", "stale-rebind", "F2-off-pending", "F2-after-completion", "pooled-activation", "F2-inactive-pool" }[stage];
        original = stage <= 1 ? cold : stage == 3 || stage == 6 || stage == 7 ? Quote + "\n確認" + DateTime.UtcNow.Ticks : Quote;
        if (stage == 8) actionAt = 3;
        bool ready = Plugin.Instance.Service.TryGetReady(original, "ui", out _);
        if (stage == 0 || stage == 3 || stage == 6 || stage == 7) Check(!ready, "uncached input");
        if (stage == 1) Check(ready, "warm cache available");
        if (stage >= 9) view.gameObject.SetActive(false);
        if (stage >= 9) Check(TypewriterLocalizer.Owns(text), "inactive parent keeps exclusive TMP ownership");
        view.SetText(original);
        if (stage == 10) { Plugin.Instance.SetEnabled(false); Plugin.Instance.SetEnabled(true); }
        if (stage >= 9) view.gameObject.SetActive(true);
        view.Play();
        if (stage == 0) Check(text.m_text == "" && view.m_coroutine == null && view.IsPlaying,
            "cold effect waits before native Play and remains logically playing to callers");
        if (stage == 1) Check(UiLocalizer.HasKorean(text.m_text) && view.IsPlaying, "warm effect starts synchronously");
        if (stage == 3) { view.SkipToEnd(); acted = true; }
        if (stage == 6) { view.SetText("12345"); view.Play(); acted = true; }
        if (stage == 7) { Plugin.Instance.SetEnabled(false); stable = ""; acted = true; }
    }
    private static void Clear()
    {
        active = false;
        if (root) { UnityEngine.Object.Destroy(root); root = null; }
    }
}
