using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Rlyeh.Localizer.Core;

public sealed class TranslationService
{
    private sealed class Job
    {
        public readonly string Source, Scope, Key;
        public readonly long Revision;
        public readonly List<Action<string?,string?>> Listeners = new();
        public LinkedListNode<Job>? Node;
        public bool Priority;
        public Job(string source, string scope, string key, long revision)
            => (Source, Scope, Key, Revision) = (source, scope, key, revision);
    }
    private readonly object gate = new();
    private readonly LinkedList<Job> urgent = new(), regular = new();
    private readonly Dictionary<(long,string),Job> pending = new();
    private volatile bool failed;
    public bool EngineFailed => failed;
    private readonly ConcurrentQueue<Action> priorityResults = new();
    private readonly HashSet<string> observed = new();
    private readonly Queue<(string Id,string Source,string? Context)> notes = new();
    private void Observe(string source, string? context)
    {
        if (source.Length > 6000 || context?.Length > 2048 || failed) return;
        lock (gate)
        {
            if (observed.Count >= 10000 || notes.Count >= 128) return;
            string id = TextCatalog.Hash((context ?? "") + "\u001f" + source);
            if (!observed.Add(id)) return;
            notes.Enqueue((id,source,context));
        }
        wake.Set();
    }
    private readonly AutoResetEvent wake = new(false);
    private readonly ConcurrentQueue<Action> completions = new();
    private readonly ConcurrentDictionary<string, string> cache = new();
    private readonly Dictionary<string,string> exact = new();
    private string? exactJson, catalogJson;
    private volatile bool cacheReady, inputsChanged;
    private readonly string root;
    private readonly string snapshot;
    private readonly Action<string> log;
    private readonly int delayMs;
    public TextCatalog Catalog { get; }
    public MasterDisplayCache MasterDisplays { get; } = new();
    public LocalizationSwitch Mode { get; }
    public TranslationService(string root, string snapshot, Action<string> log, int delayMs = 0, LocalizationSwitch? mode = null)
    {
        this.root = root; this.snapshot = snapshot; this.log = log;
        Mode = mode ?? new LocalizationSwitch();
        this.delayMs = Math.Clamp(delayMs, 0, 10000);
        // Both reviewed sources are independent of native startup and each other.
        string exports = Path.Combine(root, "glossary");
        try
        {
            string json = File.ReadAllText(Path.Combine(exports, "exact.json"));
            var entries = JsonSerializer.Deserialize<Dictionary<string,string>>(json);
            if (entries == null || entries.Any(e => string.IsNullOrWhiteSpace(e.Key) || string.IsNullOrWhiteSpace(e.Value)))
                throw new InvalidDataException("Invalid exact translations");
            exact = entries;
            exactJson = json;
        }
        catch (Exception ex) { log("Exact glossary skipped: " + ex.Message); }
        try
        {
            string json = File.ReadAllText(Path.Combine(exports, "text-catalog.json"));
            Catalog = TextCatalog.Parse(json);
            catalogJson = json;
        }
        catch (Exception ex) { log("Text catalog rejected; hdTrans remains available: " + ex.Message); Catalog = new(new TextCatalog.Document()); }
        Task.Factory.StartNew(Run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }
    public bool Request(string source, string scope, Action<string?, string?> done, string? context = null, bool presentation = false)
    {
        long revision = Mode.Revision;
        if (!Mode.Accepts(revision)) return false;
        bool high = scope != "ui" || presentation;
        var results = high ? priorityResults : completions;
        var callback = done;
        done = (value, error) => { if (Mode.Accepts(revision)) callback(value, error); };
        if (TryGetReady(source, scope, out string translation, context))
        { results.Enqueue(() => done(translation, null)); return true; }
        string observedSource = source;
        if (scope == "ui")
        {
            if (Catalog.LookupUi(source, context, out _) < 0)
            { results.Enqueue(() => done(null, "Ambiguous UI rules; source retained")); return true; }
            if (UiDecoration.TryParse(source, out var decoration))
            {
                if (Catalog.LookupUi(decoration.Body, context, out _) < 0)
                { results.Enqueue(() => done(null, "Ambiguous decorated UI rules; source retained")); return true; }
                source = decoration.Body;
                var originalDone = done;
                done = (value, error) =>
                {
                    if (error != null || value == null) originalDone(null, error);
                    else if (decoration.TryRestore(value, out string result)) originalDone(result, null);
                    else originalDone(null, "UI decoration controls changed; source retained");
                };
            }
        }
        string key = CacheKey(source, scope);
        lock (gate)
        {
            if (failed || !Mode.Accepts(revision)) return false;
            if (!pending.TryGetValue((revision,key), out var job))
            {
                var target = high ? urgent : regular;
                if (target.Count >= 256) return false;
                job = new(source,scope,key,revision);
                pending.Add((revision,key),job);
                job.Node = target.AddLast(job);
            }
            else if (high && job.Node?.List == regular)
            {
                regular.Remove(job.Node);
                urgent.AddLast(job.Node);
            }
            job.Priority |= high;
            job.Listeners.Add(done);
        }
        if (scope == "ui") Observe(observedSource,context);
        wake.Set();
        return true;
    }
    // The worker publishes its revision only after loading the matching files.
    // The diagnostic delay still exercises the asynchronous engine path.
    public bool TryGetReady(string source, string scope, out string translation, string? context = null)
    {
        long revision = Mode.Revision;
        if (Mode.Accepts(revision) && TryGetReadyEnabled(source, scope, out translation, context) && Mode.Accepts(revision)) return true;
        translation = "";
        return false;
    }
    private bool TryGetReadyEnabled(string source, string scope, out string translation, string? context)
    {
        if (scope == "ui" && MasterDisplays.TryGet(source, out translation)) return true;
        if (scope == "ui")
        {
            int match = Catalog.LookupUi(source, context, out translation);
            if (match != 0) return match == 1;
        }
        if (TryStored(source, scope, out translation, context)) return true;
        if (scope != "ui" || !UiDecoration.TryParse(source, out var decoration)) return false;
        int innerMatch = Catalog.LookupUi(decoration.Body, context, out string inner);
        if (innerMatch < 0) return false;
        if (innerMatch == 1 || TryStored(decoration.Body, scope, out inner, context))
            return decoration.TryRestore(inner, out translation);
        return false;
    }
    private static string CacheKey(string source, string scope)
        // Only newly supported UI tags need a new namespace. Existing story/plain
        // UI cache entries retain their revision and remain immediately available.
        => (scope == "ui" && source.Contains('<') && new DisplayText(source, ui: true).UsesUiExtensions
            ? "ui-tmp-v1" : scope) + "\u001f" + source;
    private bool TryStored(string source, string scope, out string translation, string? context)
    {
        translation = "";
        string key = CacheKey(source, scope);
        if (!exact.TryGetValue(key, out translation!) && !exact.TryGetValue(source, out translation!) &&
            (delayMs != 0 || !cacheReady || inputsChanged || !cache.TryGetValue(key, out translation!)))
        {
            translation = "";
            return false;
        }
        // Preserve UI context evidence. The worker owns disk writes.
        if (scope == "ui") Observe(source,context);
        return true;
    }
    private void Warn(string message) => completions.Enqueue(() => log(message));
    public void Drain()
    {
        for (int n = 0; n < 64; n++)
        {
            if (!priorityResults.TryDequeue(out var action) && !completions.TryDequeue(out action)) break;
            try { action(); }
            catch (Exception ex) { log("Translation callback skipped: " + ex.GetType().Name); }
        }
    }

    private bool ReadCache(string row)
    {
        try
        {
            var pair = JsonSerializer.Deserialize<string[]>(row);
            if (pair is not [string key, string value] || key.Length is 0 or > 65536 ||
                string.IsNullOrWhiteSpace(value) || value.Length > 131072 ||
                key.Contains('\0') || value.Contains('\0') || key.Contains('\uFFFD') || value.Contains('\uFFFD') ||
                key.IndexOf('\u001f') is not (> 0 and < 32) || key.EndsWith('\u001f')) return false;
            cache[key] = value;
            return true;
        }
        catch (JsonException) { return false; }
    }
    private bool ReadObservation(string row)
    {
        try
        {
            using var obj = JsonDocument.Parse(row);
            if (obj.RootElement.ValueKind != JsonValueKind.Object ||
                !obj.RootElement.TryGetProperty("id", out var field) || field.ValueKind != JsonValueKind.String ||
                field.GetString() is not { Length: 64 } id ||
                !obj.RootElement.TryGetProperty("source", out var source) || source.ValueKind != JsonValueKind.String ||
                source.GetString() is not { Length: > 0 and <= 6000 } text) return false;
            string? context = null;
            if (obj.RootElement.TryGetProperty("context", out var element))
            {
                if (element.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)) return false;
                context = element.GetString();
                if (context?.Length > 2048) return false;
            }
            if (id != TextCatalog.Hash((context ?? "") + "\u001f" + text)) return false;
            lock (gate) if (observed.Count < 10000) observed.Add(id);
            return true;
        }
        catch (JsonException) { return false; }
    }
    private Job? Next(out bool high)
    {
        lock (gate)
        {
            high = urgent.Count > 0;
            var list = high ? urgent : regular;
            if (list.First == null) return null;
            var job = list.First.Value;
            list.RemoveFirst();
            job.Node = null;
            return job;
        }
    }
    private void Complete(Job job, bool high, string? value, string? error)
    {
        lock (gate)
        {
            pending.Remove((job.Revision,job.Key));
            high |= job.Priority;
        }
        if (!Mode.Accepts(job.Revision)) return;
        foreach (var callback in job.Listeners)
            (high ? priorityResults : completions).Enqueue(() => callback(value,error));
    }

    // hdTrans can reload user files independently. After a live edit, avoid
    // serving or persisting engine output under the previous revision.
    private static bool Metadata(string? name) =>
        string.Equals(name, "desktop.ini", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, "Thumbs.db", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, ".DS_Store", StringComparison.OrdinalIgnoreCase);

    private const string ConfigName = "hdtrans.config.yaml";
    private static bool StockConfig(string user) =>
        File.ReadAllText(Path.Combine(user, ConfigName)).Replace("\r\n", "\n") ==
        "ehnd: false\nstrict_dict: true\nspeech_levels: auto\n";

    private FileSystemWatcher? WatchUserFiles(string user)
    {
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(user);
            bool stock;
            try { stock = StockConfig(user); } catch { stock = false; }
            void Invalidate(object sender, EventArgs args)
            {
                if (inputsChanged) return;
                if (args is FileSystemEventArgs file)
                {
                    if (Metadata(file.Name) && (file is not RenamedEventArgs rename || Metadata(rename.OldName))) return;
                    if (stock && file.ChangeType == WatcherChangeTypes.Changed &&
                        string.Equals(file.Name, ConfigName, StringComparison.OrdinalIgnoreCase))
                    {
                        try { if (StockConfig(user)) return; } catch { /* suspend if uncertain */ }
                    }
                }
                inputsChanged = true;
                Warn("hdTrans inputs changed; translation cache suspended until restart");
            }
            watcher.Changed += Invalidate;
            watcher.Created += Invalidate;
            watcher.Deleted += Invalidate;
            watcher.Renamed += Invalidate;
            watcher.Error += Invalidate;
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception ex)
        {
            watcher?.Dispose();
            Warn("Dictionary monitoring unavailable; memory only: " + ex.Message);
            return null;
        }
    }

    private string? CachePath(string version, string dictionary, string exports, string user)
    {
        try
        {
            if (exactJson == null || catalogJson == null)
                throw new InvalidDataException("Reviewed input unavailable");
            // Only stock inputs can reuse the v0.4.0 namespace.
            if (Directory.EnumerateFileSystemEntries(user).Count(p => !Metadata(Path.GetFileName(p)) || Directory.Exists(p)) != 3 ||
                !StockConfig(user))
                throw new InvalidDataException("Custom hdTrans inputs");
            using var input = File.OpenRead(dictionary);
            using var hasher = SHA256.Create();
            string material = version + DisplayText.PolicyVersion + Convert.ToHexString(hasher.ComputeHash(input));
            foreach (string file in new[] { "names.txt", "userdict.txt" })
            {
                byte[] bytes = File.ReadAllBytes(Path.Combine(user, file));
                if (!bytes.SequenceEqual(File.ReadAllBytes(Path.Combine(exports,file))))
                    throw new InvalidDataException("Custom hdTrans glossary");
                material += Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
            }
            material += exactJson + File.ReadAllText(Path.Combine(exports, "manifest.json")) + catalogJson;
            return Path.Combine(root, "cache", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material))) + ".jsonl");
        }
        catch (Exception ex) { Warn("Translation cache: memory only: " + ex.Message); return null; }
    }

    private void Run()
    {
        try
        {
            string exports = Path.Combine(root, "glossary");
            string native = Path.Combine(root, "native");
            string user = Path.Combine(native, "hdtrans-data", "user");
            string dictionary = snapshot;
            string bundled = Path.Combine(native, "hdtrans-data", "dicts.hdsnap");
            if (!File.Exists(dictionary) && File.Exists(bundled))
            {
                Warn("Configured Dictionary missing; using bundled dictionary for this session");
                dictionary = bundled;
            }
            using var watcher = WatchUserFiles(user);
            using var engine = new HdTransEngine(Path.Combine(native, "hdTransEngine.dll"), dictionary);
            string? cachePath = null;
            if (!string.IsNullOrWhiteSpace(engine.DictionaryDiagnostics))
                Warn("hdTrans dictionary diagnostics; translation cache memory only: " + engine.DictionaryDiagnostics);
            else if (watcher != null)
                cachePath = CachePath(engine.Version, dictionary, exports, user);
            exactJson = catalogJson = null;
            using var writer = new LocalJournal(cachePath,"translation cache",ReadCache,Warn);
            using var observations = new LocalJournal(Path.Combine(root,"cache","ui-observations.jsonl"),
                "UI observations",ReadObservation,Warn);
            cacheReady = true;
            string revision = cachePath == null ? "memory" : Path.GetFileName(cachePath)[..12];
            completions.Enqueue(() => log("hdTrans ready " + engine.Version + "; cache=" + cache.Count + "; glossary=" + revision));
            while (true)
            {
                var job = Next(out bool high);
                if (job == null)
                {
                    (string Id,string Source,string? Context) note;
                    bool found;
                    lock (gate) found = notes.TryDequeue(out note);
                    if (!found) { wake.WaitOne(); continue; }
                    observations.Append(JsonSerializer.Serialize(new { id=note.Id, source=note.Source, context=note.Context }));
                    continue;
                }
                try
                {
                    if (delayMs > 0 && Mode.Accepts(job.Revision)) Thread.Sleep(delayMs);
                    if (!Mode.Accepts(job.Revision)) { Complete(job,high,null,null); continue; }
                    if (!exact.TryGetValue(job.Key, out var value) && !exact.TryGetValue(job.Source, out value) &&
                        (inputsChanged || !cache.TryGetValue(job.Key, out value)))
                    {
                        var doc = new DisplayText(job.Source, ui: job.Scope == "ui");
                        if (doc.HasUnsupportedTag) throw new InvalidOperationException("Unsupported display tag; source retained");
                        value = string.IsNullOrWhiteSpace(doc.Plain) ? job.Source : doc.Restore(engine.Translate(doc.Plain));
                        if (string.IsNullOrWhiteSpace(value)) throw new InvalidDataException("Empty local translation");
                        if (!inputsChanged)
                        {
                            cache[job.Key] = value;
                            writer.Append(JsonSerializer.Serialize(new[] { job.Key, value }));
                        }
                    }
                    Complete(job,high,value,null);
                }
                catch (Exception ex) { Complete(job,high,null,ex.Message); }
            }
        }
        catch (Exception ex)
        {
            string error = ex.ToString();
            Warn("LOCAL ENGINE FAILED: " + error);
            Job[] stranded;
            lock (gate)
            {
                failed = true;
                stranded = pending.Values.ToArray();
                regular.Clear(); urgent.Clear(); notes.Clear();
            }
            foreach (var job in stranded) Complete(job,true,null,error);
        }
    }
}
