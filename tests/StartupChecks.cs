using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using HarmonyLib;
using QuietRoughSeas;
using Vintagestory.API.Common;

class StartupMod : Mod { }
class StartupChecks
{
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    static int checks;
    static void Check(bool ok, string message) { if (!ok) throw new Exception("FAIL " + message); checks++; Console.WriteLine("PASS " + message); }
    static void Set(object o, string name, object value)
    {
        FieldInfo field = null;
        for (Type t = o.GetType(); t != null && field == null; t = t.BaseType)
            field = t.GetField(name, Any) ?? t.GetField("<" + name + ">k__BackingField", Any);
        field.SetValue(o, value);
    }
    static void Main(string[] args)
    {
        try { Run(args); Console.WriteLine("TOTAL " + checks + " assertions passed"); }
        catch (Exception e) { Console.WriteLine(e); Environment.ExitCode = 1; }
    }
    static void Run(string[] args)
    {
        foreach (string path in args) Console.WriteLine("DEPENDENCY " + path + " SHA256=" + Convert.ToHexString(SHA256.HashData(System.IO.File.ReadAllBytes(path))).ToLowerInvariant());
        Assembly upstream = AssemblyLoadContext.Default.LoadFromAssemblyPath(args[0]);
        Assembly legacy = AssemblyLoadContext.Default.LoadFromAssemblyPath(args[1]);
        Console.WriteLine("Legacy loaded: " + legacy.FullName);
        Type mount = upstream.GetType("RoughSeas.Propulsion.MountStrokes", true);
        foreach (string name in new[] { "DrawnShare", "Pace", "Finish" })
        {
            MethodInfo target = mount.GetMethod(name, Any);
            var reads = PatchProcessor.GetOriginalInstructions(target).Where(i => i.operand is MethodInfo m && m.Name == "GetAnimationState").ToList();
            foreach (var read in reads) Console.WriteLine("IL " + name + " " + read.opcode + " " + ((MethodInfo)read.operand).DeclaringType + "::" + read.operand);
            Check(reads.Count == 1, name + " exact bundled IL has one state read");
        }
        var quiet = new QuietRoughSeasSystem();
        var mod = (Mod)RuntimeHelpers.GetUninitializedObject(typeof(StartupMod));
        Set(mod, "Logger", StrokeProxy.Make<ILogger>((m,a) => { Console.WriteLine("LOG " + string.Join(" ", a.Select(x=>x?.ToString()))); return null; }));
        Set(quiet, "Mod", mod);
        typeof(QuietRoughSeasSystem).GetMethod("LoadHarmony", Any).Invoke(quiet, null);
        typeof(QuietRoughSeasSystem).GetMethod("InstallRowingAnimations", Any).Invoke(quiet, new object[] { upstream.GetTypes().ToList() });
        typeof(QuietRoughSeasSystem).GetMethod("InstallAnimationSafety", Any).Invoke(quiet, new object[] { upstream.GetTypes().ToList() });
        Check(true, "all original cosmetic animation and renderer hooks install");
        foreach (string name in new[] { "DrawnShare", "Pace", "Finish" })
        {
            MethodInfo target = mount.GetMethod(name, Any);
            Check(Harmony.GetPatchInfo(target)?.Transpilers.Count == 1, name + " has one owned transpiler");
            // Rebuilding wrappers must still read pristine original IL, not instructions
            // mutated by the preceding transpiler evaluation.
            var harmony = new Harmony("quietroughseas.regression.repatch");
            harmony.Patch(target, postfix: new HarmonyMethod(typeof(StartupChecks).GetMethod("Noop", Any)));
            harmony.Unpatch(target, HarmonyPatchType.Postfix, harmony.Id);
            Check(true, name + " repatch/unpatch succeeds");
        }
        // Client/server pre-start or source-loader restart may install the same
        // persistent Harmony owner again in the same process.
        var foreign = new Harmony("quietroughseas.regression.foreign");
        foreign.Patch(mount.GetMethod("Pace", Any), postfix: new HarmonyMethod(typeof(StartupChecks).GetMethod("Noop", Any)));
        var restarted = new QuietRoughSeasSystem();
        Set(restarted, "Mod", mod);
        typeof(QuietRoughSeasSystem).GetMethod("LoadHarmony", Any).Invoke(restarted, null);
        typeof(QuietRoughSeasSystem).GetMethod("InstallRowingAnimations", Any).Invoke(restarted, new object[] { upstream.GetTypes().ToList() });
        typeof(QuietRoughSeasSystem).GetMethod("InstallAnimationSafety", Any).Invoke(restarted, new object[] { upstream.GetTypes().ToList() });
        Check(true, "cosmetic animation and renderer hooks reinstall after restart");
        Check(Harmony.GetPatchInfo(mount.GetMethod("Pace", Any)).Postfixes.Any(p => p.owner == foreign.Id), "restart preserves foreign patches");
        Check(true, "second startup installation succeeds without duplicate transpiler");
        foreach (string name in new[] { "DrawnShare", "Pace", "Finish" })
            Check(Harmony.GetPatchInfo(mount.GetMethod(name, Any)).Transpilers.Count == 1, name + " remains patched exactly once");
        foreach (int count in new[] { 0, 2 })
        {
            var instructions = Enumerable.Range(0, count).Select(_ => new CodeInstruction(OpCodes.Callvirt, typeof(IAnimationManager).GetMethod("GetAnimationState"))).ToArray();
            bool rejected = false;
            try { QuietRoughSeasSystem.RewriteStrokeReads(instructions).ToArray(); }
            catch (InvalidOperationException e) { rejected = e.Message == "Expected exactly one MountStrokes animation state read; found " + count; }
            Check(rejected, "unexpected " + count + "-read IL still fails loudly");
        }
        RowingChecks.Green(upstream, Check);
        Lifecycle(upstream, mod, args[2]);
    }
    static string failAt;
    static bool observedPartial;
    static void FailInstall()
    {
        if (failAt != "late") return;
        observedPartial = Harmony.HasAnyPatches("quietroughseas");
        throw new InvalidOperationException("Injected late startup failure");
    }
    static void FailApply(string postfixName)
    {
        if (failAt != "current" || postfixName != "HelpfulRoughCurrentPostfix") return;
        observedPartial = Harmony.HasAnyPatches("quietroughseas");
        throw new InvalidOperationException("Injected current installation failure");
    }
    static void FailPatch(Harmony __instance)
    {
        if (failAt != "patch" || __instance.Id != "quietroughseas" || !Harmony.HasAnyPatches("quietroughseas")) return;
        observedPartial = true;
        throw new InvalidOperationException("Injected Harmony patch failure after a successful owned patch");
    }
    static Dictionary<MethodBase, string> OwnedSnapshot()
    {
        return Harmony.GetAllPatchedMethods().Select(m => (m, p: Harmony.GetPatchInfo(m)))
            .Where(x => x.p.Owners.Contains("quietroughseas"))
            .ToDictionary(x => x.m, x => string.Join("|", x.p.Prefixes.Concat(x.p.Postfixes).Concat(x.p.Transpilers).Concat(x.p.Finalizers)
                .Where(p => p.owner == "quietroughseas").Select(p => p.PatchMethod.Name).OrderBy(n => n)));
    }
    static void Lifecycle(Assembly upstream, Mod ownMod, string reloadPath)
    {
        var rough = (Mod)RuntimeHelpers.GetUninitializedObject(typeof(StartupMod));
        Set(rough, "Info", new ModInfo { ModID = "roughseas", Version = "5.0.1" });
        Set(rough, "Systems", upstream.GetTypes().Where(t => typeof(ModSystem).IsAssignableFrom(t) && !t.IsAbstract)
            .Select(t => (ModSystem)RuntimeHelpers.GetUninitializedObject(t)).ToList());
        var loader = StrokeProxy.Make<IModLoader>((m,a) => m.Name == "GetMod" && (string)a[0] == "roughseas" ? rough : null);
        var api = StrokeProxy.Make<ICoreAPI>((m,a) => m.Name == "get_ModLoader" ? loader : m.Name == "get_Logger" ? ownMod.Logger : null);
        var faults = new Harmony("quietroughseas.regression.faults");
        faults.Patch(typeof(QuietRoughSeasSystem).GetMethod("InstallPlayerMotion", Any), prefix: new HarmonyMethod(typeof(StartupChecks).GetMethod("FailInstall", Any)));
        faults.Patch(typeof(QuietRoughSeasSystem).GetMethod("Apply", Any), prefix: new HarmonyMethod(typeof(StartupChecks).GetMethod("FailApply", Any)));
        faults.Patch(typeof(Harmony).GetMethod("Patch"), prefix: new HarmonyMethod(typeof(StartupChecks).GetMethod("FailPatch", Any)));
        var instance = new QuietRoughSeasSystem();
        Set(instance, "Mod", ownMod);
        foreach (string phase in new[] { "late", "current", "patch" })
        {
            typeof(QuietRoughSeasSystem).GetField("patched", Any).SetValue(null, false);
            failAt = phase;
            observedPartial = false;
            instance.StartPre(api);
            Check(observedPartial, phase + " actual StartPre failure occurs after owned hooks installed");
            Check(!Harmony.HasAnyPatches("quietroughseas"), phase + " failed StartPre rolls back every owned hook");
            Check(!(bool)typeof(QuietRoughSeasSystem).GetField("patched", Any).GetValue(null), phase + " failed StartPre remains retryable");
            Check(Harmony.GetPatchInfo(upstream.GetType("RoughSeas.Propulsion.MountStrokes").GetMethod("Pace", Any)).Postfixes.Any(p => p.owner == "quietroughseas.regression.foreign"), phase + " rollback preserves foreign hook");
            failAt = null;
            instance.StartPre(api);
            Check((bool)typeof(QuietRoughSeasSystem).GetField("patched", Any).GetValue(null), phase + " actual StartPre retry completes");
        }
        faults.UnpatchAll(faults.Id);
        var expected = OwnedSnapshot();
        Check(expected.Count > 10, "actual StartPre installs full hook set, not just rowing");
        var second = new QuietRoughSeasSystem(); Set(second, "Mod", ownMod); second.StartPre(api);
        var repeated = OwnedSnapshot();
        Check(expected.Count == repeated.Count && expected.All(p => repeated.TryGetValue(p.Key, out var s) && s == p.Value), "actual same-assembly repeated StartPre is idempotent");
        var context = new AssemblyLoadContext("QRS source reload");
        context.Resolving += (_, name) => AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == name.Name && a != typeof(StartupChecks).Assembly);
        var reloaded = context.LoadFromAssemblyPath(reloadPath);
        var type = reloaded.GetType("QuietRoughSeas.QuietRoughSeasSystem", true);
        var replacement = (ModSystem)Activator.CreateInstance(type); Set(replacement, "Mod", ownMod);
        Check(type != typeof(QuietRoughSeasSystem), "second source assembly context has independent type/static state");
        faults.Patch(type.GetMethod("InstallPlayerMotion", Any), prefix: new HarmonyMethod(typeof(StartupChecks).GetMethod("FailInstall", Any)));
        failAt = "late";
        observedPartial = false;
        replacement.StartPre(api);
        Check(observedPartial && !Harmony.HasAnyPatches("quietroughseas"), "second-context actual StartPre failure rolls back replaced owned hooks");
        Check(!(bool)type.GetField("patched", Any).GetValue(null), "second-context failed StartPre remains retryable");
        Check(Harmony.GetPatchInfo(upstream.GetType("RoughSeas.Propulsion.MountStrokes").GetMethod("Pace", Any)).Postfixes.Any(p => p.owner == "quietroughseas.regression.foreign"), "second-context failure preserves foreign hook");
        failAt = null;
        replacement.StartPre(api);
        Check((bool)type.GetField("patched", Any).GetValue(null), "second-context actual StartPre retry completes");
        faults.UnpatchAll(faults.Id);
        var replaced = OwnedSnapshot();
        Check(expected.Count == replaced.Count && expected.All(p => replaced.TryGetValue(p.Key, out var s) && s == p.Value), "actual second-context StartPre replaces full owned hook set without duplicates");
        Check(Harmony.GetAllPatchedMethods().Select(Harmony.GetPatchInfo).SelectMany(p => p.Prefixes.Concat(p.Postfixes).Concat(p.Transpilers).Concat(p.Finalizers)).Where(p => p.owner == "quietroughseas").All(p => AssemblyLoadContext.GetLoadContext(p.PatchMethod.DeclaringType.Assembly) == context), "every replacement hook and generated transpiler belongs to the new source context");
        Check(Harmony.GetPatchInfo(upstream.GetType("RoughSeas.Propulsion.MountStrokes").GetMethod("Pace", Any)).Postfixes.Any(p => p.owner == "quietroughseas.regression.foreign"), "source reload preserves foreign hook");
        replacement.StartPre(api);
        var replacementRepeated = OwnedSnapshot();
        Check(replacementRepeated.Count == expected.Count && replacementRepeated.All(p => expected.TryGetValue(p.Key, out var s) && s == p.Value), "second context repeated actual StartPre stays idempotent");
    }
    static void Noop() { }
}
