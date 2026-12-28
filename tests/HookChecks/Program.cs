using System.Runtime.CompilerServices;
using HarmonyLib;
using Rlyeh.Localizer;

static void Check(bool ok, string label)
{
    if (!ok) throw new Exception(label);
    Console.WriteLine("PASS " + label);
}
static HookGroup Load(string name, params Type[] types)
{
    var group = new HookGroup(name);
    group.Install(Console.WriteLine, Console.WriteLine, types);
    return group;
}
var first = Load("First", typeof(First));
Check(first.Active && Target.Shared() == 11, "first owner");
var missing = Load("Missing", typeof(Second), typeof(Missing));
Check(!missing.Active && !Second.Prepared, "all targets checked before patching");
var partial = Load("Partial", typeof(Second), typeof(Bad));
var shared = AccessTools.Method(typeof(Target), nameof(Target.Shared));
Check(Second.Prepared && !partial.Active && Target.Shared() == 11 &&
    Harmony.GetPatchInfo(shared).Owners.Single() == "local.rlyeh.korean.First", "rollback preserves other owner");
var last = Load("Last", typeof(Last));
Check(last.Active && Target.Other() == 22 && Target.Shared() == 11, "later groups work");

static class Target
{
    [MethodImpl(MethodImplOptions.NoInlining)] public static int Shared() => 1;
    [MethodImpl(MethodImplOptions.NoInlining)] public static int Other() => 2;
}
[HarmonyPatch(typeof(Target), nameof(Target.Shared))]
static class First { static void Postfix(ref int __result) => __result += 10; }
[HarmonyPatch(typeof(Target), nameof(Target.Shared))]
static class Second
{
    internal static bool Prepared;
    static bool Prepare() => Prepared = true;
    static void Postfix(ref int __result) => __result += 100;
}
[HarmonyPatch(typeof(Target), "NotPresent")]
static class Missing { static void Postfix() { } }
[HarmonyPatch(typeof(Target), nameof(Target.Other))]
static class Bad
{
    static bool Prepare() => throw new InvalidOperationException("test interruption");
    static void Postfix() { }
}
[HarmonyPatch(typeof(Target), nameof(Target.Other))]
static class Last { static void Postfix(ref int __result) => __result += 20; }
