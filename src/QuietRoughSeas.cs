using System;
using System.Collections.Generic;
using System.Reflection;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace QuietRoughSeas
{
    /// <summary>Contents of ModConfig/quietroughseas.json.</summary>
    public class QuietRoughSeasConfig
    {
        /// <summary>
        /// False permits only helpful longitudinal boat currents (Rough Seas and Rivers).
        /// True leaves both boat current sources unchanged. Player currents use RiversPushPlayers.
        /// </summary>
        public bool RiversPushBoats = false;
        public bool RiversPushPlayers = false;

        /// <summary>
        /// False spares every living creature except players from lightning
        /// damage, from Rough Seas storms and the game's own thunderstorms alike.
        /// True leaves lightning as the game has it.
        /// </summary>
        public bool LightningDamagesAnimals = false;

        /// <summary>
        /// Rough Seas stroke name ("paddling", "sculling", "rowing", "pole",
        /// "seatedpole") to a multiplier on the power that stroke puts into
        /// the water. Hunger is unchanged. Top speed grows with roughly the
        /// cube root of the power, so 8 about doubles it. Left out or 1
        /// leaves a stroke as Rough Seas has it.
        /// </summary>
        public Dictionary<string, double> StrokePowerMultiplier;

        public static Dictionary<string, double> DefaultStrokePowerMultiplier()
        {
            Dictionary<string, double> defaults = new Dictionary<string, double>();
            defaults["paddling"] = 8;
            defaults["sculling"] = 8;
            return defaults;
        }
    }

    // Reflection-only Harmony integration: source mods have no direct Harmony reference.
    public partial class QuietRoughSeasSystem : ModSystem
    {
        const string TargetModId = "roughseas";
        const string RiversModId = "rivers";
        const string HarmonyId = "quietroughseas";

        const string ConfigFile = "quietroughseas.json";

        /// <summary>Whether the Rivers mod is left to push boats. Read from the config file.</summary>
        static bool riversPushBoats = new QuietRoughSeasConfig().RiversPushBoats;

        /// <summary>Stroke name to power multiplier. Read from the config file.</summary>
        static Dictionary<string, double> strokePowerMultiplier = QuietRoughSeasConfig.DefaultStrokePowerMultiplier();

        // Rough Seas stroke configs whose efficiency has already been multiplied, so none is done twice.
        static readonly List<object> scaledStrokes = new List<object>();
        const BindingFlags Declared = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        // Harmony patches are process-wide; in single player the client and
        // the server both start this system, so only patch once.
        static bool patched;
        static readonly object patchLock = new object();


        bool supported;

        Type harmonyMethodType;
        object harmony;
        MethodInfo harmonyPatch;

        // Run before every other mod system gets a chance to log anything.
        public override double ExecuteOrder() { return -1000; }

        public override void StartPre(ICoreAPI api)
        {
            Mod target = api.ModLoader.GetMod(TargetModId);
            supported = target != null && SupportedVersion(target.Info.Version);
            if (!supported)
            {
                Mod.Logger.Warning("Quiet Rough Seas 1.8.2 supports exactly Rough Seas 5.0.1; found {0}. No patches or power edits applied.", target == null ? "missing" : target.Info.Version);
                return;
            }
            lock (patchLock)
            {
                if (patched) return;

                // Hold the lock through installation and rollback. Success is published
                // only when the complete owned hook set has been installed.
                try
                {
                    List<Type> types = ModTypes(api, TargetModId);
                    LoadHarmony();

                    int logs = Apply(FindLogMethods(types), "SkipLog", null);
                    if (logs > 0) Mod.Logger.Notification("Silenced {0} Rough Seas debug log methods.", logs);
                    else Mod.Logger.Warning("Found no Rough Seas debug log methods to silence. Rough Seas probably changed how it logs; this mod needs an update.");

                    int swings = Apply(FindSwingMethods(types), "AllowSwing", null);
                    if (swings > 0) Mod.Logger.Notification("Boats now only take hit damage from axes.");
                    else Mod.Logger.Warning("Found no Rough Seas hull swing method to patch. Boats can still be damaged by hand; this mod needs an update.");

                    LoadConfig(api);

                    InstallRowingAnimations(types);
                    InstallAnimationSafety(types);
                    InstallCurrents(api, types);
                    InstallRiverPlayers(api);
                    InstallLightning();
                    InstallPlayerMotion(types);

                    patched = true;
                }
                catch (Exception e)
                {
                    patched = false;
                    try { RemoveOwnedHooks(); }
                    catch (Exception rollbackError)
                    {
                        Mod.Logger.Warning("Could not roll back Quiet Rough Seas hooks; startup remains retryable: {0}", rollbackError);
                    }
                    Mod.Logger.Warning("Could not patch Rough Seas; owned hooks rolled back when possible, startup remains retryable: {0}", e);
                }
            }
        }

        /// <summary>Reads ModConfig/quietroughseas.json, writing it with the defaults if it is missing.</summary>
        void LoadConfig(ICoreAPI api)
        {
            QuietRoughSeasConfig config = null;
            try
            {
                config = api.LoadModConfig<QuietRoughSeasConfig>(ConfigFile);
            }
            catch (Exception e)
            {
                Mod.Logger.Warning("Could not read {0}, using the defaults: {1}", ConfigFile, e.Message);
            }

            if (config == null) config = new QuietRoughSeasConfig();
            if (config.StrokePowerMultiplier == null) config.StrokePowerMultiplier = QuietRoughSeasConfig.DefaultStrokePowerMultiplier();

            // Written back every time, so a file from an older version gains the newer settings.
            try { api.StoreModConfig(config, ConfigFile); }
            catch (Exception e) { Mod.Logger.Warning("Could not write {0}: {1}", ConfigFile, e.Message); }

            strokePowerMultiplier = config.StrokePowerMultiplier;

            riversPushBoats = config.RiversPushBoats;
            riversPushPlayers = config.RiversPushPlayers;
            lightningDamagesAnimals = config.LightningDamagesAnimals;

        }

        // ---- Stroke power (edits Rough Seas' loaded propulsion config) ----

        // Rough Seas reads its propulsion config in AssetsLoaded, once on each
        // side, so this runs on each side after that.
        public override void AssetsFinalize(ICoreAPI api)
        {
            if (!supported) return;
            try
            {
                ScaleStrokePower(api);
            }
            catch (Exception e)
            {
                Mod.Logger.Warning("Could not change Rough Seas stroke power: {0}", e);
            }
        }

        void ScaleStrokePower(ICoreAPI api)
        {
            Mod target = api.ModLoader.GetMod(TargetModId);
            if (target == null || strokePowerMultiplier == null || strokePowerMultiplier.Count == 0) return;

            const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            System.Collections.IDictionary strokes = null;
            foreach (ModSystem system in target.Systems)
            {
                if (system.GetType().Name != "PropulsionModSystem") continue;
                PropertyInfo configProperty = system.GetType().GetProperty("Config", any);
                object config = configProperty == null ? null : configProperty.GetValue(system);
                FieldInfo strokesField = config == null ? null : config.GetType().GetField("Strokes", any);
                strokes = strokesField == null ? null : strokesField.GetValue(config) as System.Collections.IDictionary;
            }
            if (strokes == null)
            {
                Mod.Logger.Warning("Found no Rough Seas propulsion config. Boat speed is unchanged; this mod needs an update.");
                return;
            }

            foreach (KeyValuePair<string, double> entry in strokePowerMultiplier)
            {
                double multiplier = entry.Value;
                if (double.IsNaN(multiplier) || double.IsInfinity(multiplier) || multiplier <= 0)
                {
                    Mod.Logger.Warning("StrokePowerMultiplier for '{0}' in {1} must be a number above 0, ignoring it.", entry.Key, ConfigFile);
                    continue;
                }
                if (!strokes.Contains(entry.Key))
                {
                    Mod.Logger.Warning("Rough Seas has no stroke called '{0}' ({1}), ignoring it.", entry.Key, ConfigFile);
                    continue;
                }

                object stroke = strokes[entry.Key];
                FieldInfo efficiency = stroke == null ? null : stroke.GetType().GetField("GrossEfficiency", any);
                if (efficiency == null || efficiency.FieldType != typeof(double))
                {
                    Mod.Logger.Warning("Rough Seas stroke '{0}' has no efficiency to change; this mod needs an update.", entry.Key);
                    continue;
                }

                lock (scaledStrokes)
                {
                    bool done = false;
                    foreach (object seen in scaledStrokes)
                    {
                        if (ReferenceEquals(seen, stroke)) { done = true; break; }
                    }
                    if (done) continue;
                    scaledStrokes.Add(stroke);
                }

                double before = (double)efficiency.GetValue(stroke);
                efficiency.SetValue(stroke, before * multiplier);
                Mod.Logger.Notification("Rough Seas '{0}' stroke power multiplied by {1} on the {2} (efficiency {3} to {4}).", entry.Key, multiplier, api.Side, before, before * multiplier);
            }
        }

        // ---- Harmony prefixes (returning false skips the original method) ----

        static bool SkipLog() { return false; }



        // "slot" is matched by name to the parameter of Rough Seas' Swing method.
        static bool AllowSwing(ItemSlot slot)
        {
            ItemStack stack = slot == null ? null : slot.Itemstack;
            return stack != null && stack.Collectible != null && stack.Collectible.Tool == EnumTool.Axe;
        }

        // ---- Finding the methods to patch ----

        /// <summary>Every type in the assemblies of the given mod's mod systems.</summary>
        static List<Type> ModTypes(ICoreAPI api, string modId)
        {
            List<Type> types = new List<Type>();
            Mod target = api.ModLoader.GetMod(modId);
            if (target == null) return types;

            List<Assembly> assemblies = new List<Assembly>();
            foreach (ModSystem system in target.Systems)
            {
                Assembly asm = system.GetType().Assembly;
                if (!assemblies.Contains(asm)) assemblies.Add(asm);
            }

            foreach (Assembly asm in assemblies)
            {
                Type[] found;
                try { found = asm.GetTypes(); }
                catch (ReflectionTypeLoadException e) { found = e.Types; }
                foreach (Type type in found)
                {
                    if (type != null) types.Add(type);
                }
            }
            return types;
        }

        /// <summary>Every void "Log" method declared on a Rough Seas mod system.</summary>
        static List<MethodInfo> FindLogMethods(List<Type> types)
        {
            List<MethodInfo> found = new List<MethodInfo>();
            foreach (Type type in types)
            {
                if (!typeof(ModSystem).IsAssignableFrom(type)) continue;
                foreach (MethodInfo method in type.GetMethods(Declared))
                {
                    if (method.Name == "Log" && method.ReturnType == typeof(void) && !method.IsAbstract && !method.IsGenericMethodDefinition)
                    {
                        found.Add(method);
                    }
                }
            }
            return found;
        }

        /// <summary>The "Swing" method(s) on Rough Seas entity behaviors that take the attacker's ItemSlot as "slot".</summary>
        static List<MethodInfo> FindSwingMethods(List<Type> types)
        {
            List<MethodInfo> found = new List<MethodInfo>();
            foreach (Type type in types)
            {
                if (!typeof(EntityBehavior).IsAssignableFrom(type)) continue;
                foreach (MethodInfo method in type.GetMethods(Declared))
                {
                    if (method.Name != "Swing" || method.ReturnType != typeof(void) || method.IsAbstract) continue;
                    foreach (ParameterInfo p in method.GetParameters())
                    {
                        if (p.Name == "slot" && p.ParameterType == typeof(ItemSlot))
                        {
                            found.Add(method);
                            break;
                        }
                    }
                }
            }
            return found;
        }

        // ---- Harmony through reflection ----

        void LoadHarmony()
        {
            Assembly harmonyAsm = null;
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (asm.GetName().Name == "0Harmony") { harmonyAsm = asm; break; }
            }
            if (harmonyAsm == null) harmonyAsm = Assembly.Load("0Harmony");

            Type harmonyType = harmonyAsm.GetType("HarmonyLib.Harmony", true);
            harmonyMethodType = harmonyAsm.GetType("HarmonyLib.HarmonyMethod", true);
            harmony = Activator.CreateInstance(harmonyType, new object[] { HarmonyId });

            // Harmony's registry outlives a source-mod assembly on client reload.
            // A new assembly has a fresh static `patched` flag, but registering
            // our transpiler again chains two rewrites: the second sees no raw
            // state read and (correctly) rejects the unexpected instruction set.
            // Replace only our persistent owner before reinstalling all hooks.
            // Never remove another mod's patches or relax the IL count guards.
            MethodInfo unpatchOwned = harmonyType.GetMethod("UnpatchAll", new[] { typeof(string) });
            if (unpatchOwned == null) throw new MissingMethodException("HarmonyLib.Harmony", "UnpatchAll(string)");
            MethodInfo hasOwned = harmonyType.GetMethod("HasAnyPatches", new[] { typeof(string) });
            if (hasOwned == null) throw new MissingMethodException("HarmonyLib.Harmony", "HasAnyPatches(string)");
            if ((bool)hasOwned.Invoke(null, new object[] { HarmonyId }))
                Mod.Logger.Notification("Replacing previous Quiet Rough Seas Harmony hooks before startup; other patch owners are unchanged.");
            unpatchOwned.Invoke(harmony, new object[] { HarmonyId });

            // Harmony.Patch(MethodBase original, HarmonyMethod prefix, postfix, transpiler, finalizer)
            foreach (MethodInfo m in harmonyType.GetMethods(BindingFlags.Instance | BindingFlags.Public))
            {
                if (m.Name != "Patch") continue;
                ParameterInfo[] ps = m.GetParameters();
                if (ps.Length >= 2 && ps[0].ParameterType == typeof(MethodBase) && ps[1].ParameterType == harmonyMethodType)
                {
                    harmonyPatch = m;
                    break;
                }
            }
            if (harmonyPatch == null) throw new MissingMethodException("HarmonyLib.Harmony", "Patch");
        }

        // Never use an unscoped unpatch: the Harmony registry is shared with every mod.
        void RemoveOwnedHooks()
        {
            if (harmony == null) return;
            MethodInfo unpatchOwned = harmony.GetType().GetMethod("UnpatchAll", new[] { typeof(string) });
            if (unpatchOwned == null) throw new MissingMethodException("HarmonyLib.Harmony", "UnpatchAll(string)");
            unpatchOwned.Invoke(harmony, new object[] { HarmonyId });
        }

        /// <summary>Puts the named static prefix (and optional postfix) of this class on every target. Returns how many were patched.</summary>
        int Apply(List<MethodInfo> targets, string prefixName, string postfixName)
        {
            if (targets.Count == 0) return 0;

            object prefix = HarmonyMethodFor(prefixName);
            object postfix = postfixName == null ? null : HarmonyMethodFor(postfixName);

            int count = 0;
            foreach (MethodInfo target in targets)
            {
                object[] args = new object[harmonyPatch.GetParameters().Length];
                args[0] = target;
                args[1] = prefix;
                args[2] = postfix;
                try
                {
                    harmonyPatch.Invoke(harmony, args);
                    count++;
                }
                catch (Exception e)
                {
                    Mod.Logger.Warning("Could not patch {0}.{1}: {2}", target.DeclaringType.FullName, target.Name, e.InnerException ?? e);
                    throw;
                }
            }
            return count;
        }

        object HarmonyMethodFor(string name)
        {
            MethodInfo method = typeof(QuietRoughSeasSystem).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic);
            if (method == null) throw new MissingMethodException("QuietRoughSeasSystem", name);
            return Activator.CreateInstance(harmonyMethodType, new object[] { method });
        }
    }
}