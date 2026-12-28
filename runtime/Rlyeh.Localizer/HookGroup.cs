using System.Reflection;
using HarmonyLib;

namespace Rlyeh.Localizer;

// Only publish a feature once all its patches are installed. A failed rollback
// must still leave its handlers inert. Other groups can share the same targets.
internal sealed class HookGroup
{
    private readonly string name;
    internal bool Active { get; private set; }
    internal HookGroup(string name) => this.name = name;

    private static MethodBase[] Targets(Type patch)
    {
        var selector = patch.GetMethod("TargetMethods", BindingFlags.Static | BindingFlags.NonPublic);
        if (selector != null)
        {
            if (selector.Invoke(null, null) is MethodBase[] methods &&
                methods.Length != 0 && methods.All(m => m != null)) return methods;
            throw new MissingMethodException(patch.Name + ".TargetMethods");
        }
        var spec = HarmonyMethodExtensions.GetMergedFromType(patch);
        var target = AccessTools.DeclaredMethod(spec.declaringType, spec.methodName, spec.argumentTypes);
        return new MethodBase[] { target ?? throw new MissingMethodException(spec.declaringType.FullName, spec.methodName) };
    }

    internal void Install(Action<string> info, Action<string> warn, params Type[] patches)
    {
        if (Active) return;
        Harmony? harmony = null;
        string step = "preflight";
        try
        {
            var targets = new List<MethodBase>();
            foreach (Type patch in patches)
            {
                step = patch.Name;
                targets.AddRange(Targets(patch));
            }
            harmony = new Harmony("local.rlyeh.korean." + name);
            foreach (Type patch in patches)
            {
                step = patch.Name;
                harmony.PatchAll(patch);
            }
            foreach (var target in targets)
                if (Harmony.GetPatchInfo(target)?.Owners.Contains(harmony.Id) != true)
                    throw new InvalidOperationException("No hook installed for " + target.Name);
            Active = true;
            info($"Hooks {name} ready ({patches.Length} classes, {targets.Count} targets)");
        }
        catch (Exception ex)
        {
            Active = false;
            try { harmony?.UnpatchSelf(); }
            catch (Exception cleanup) { warn($"Hooks {name} inactive, rollback incomplete: {cleanup.Message}"); }
            warn($"Hooks {name} disabled at {step}: {ex.GetBaseException().Message}");
        }
    }
}
