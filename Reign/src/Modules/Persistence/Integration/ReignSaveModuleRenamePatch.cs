using System;
using System.IO;
using HarmonyLib;
using Reign.Client.Platform.Integration;
using TaleWorlds.Core;
using TaleWorlds.SaveSystem;

namespace Reign.Client.Persistence.Integration
{
    internal static class ReignSaveModuleRenamePatch
    {
        private const string HarmonyId = "com.bannerlordreign.reign.save_module_rename";
        private const string LegacyModuleId = "ReignBeta";
        private const string CurrentModuleId = "Reign";
        private const string LegacyVersionKey = "Module_" + LegacyModuleId;
        private const string CurrentVersionKey = "Module_" + CurrentModuleId;
        private static Harmony _harmony;

        internal static void Apply()
        {
            if (_harmony != null) return;

            try
            {
                var harmony = new Harmony(HarmonyId);
                harmony.Patch(
                    AccessTools.Method(typeof(MetaData), nameof(MetaData.Deserialize), new[] { typeof(Stream) }),
                    postfix: new HarmonyMethod(typeof(ReignSaveModuleRenamePatch), nameof(AfterDeserialize)));
                _harmony = harmony;
                ReignLog.Info("Save module rename compatibility loaded.");
            }
            catch (Exception ex)
            {
                ReignLog.Warn("Save module rename compatibility failed: " + ex);
            }
        }

        internal static void Unapply()
        {
            _harmony?.UnpatchAll(HarmonyId);
            _harmony = null;
        }

        private static void AfterDeserialize(MetaData __result)
        {
            if (__result == null || !__result.TryGetValue(LegacyVersionKey, out string version)
                || string.IsNullOrWhiteSpace(version) || __result.TryGetValue(CurrentVersionKey, out _)
                || !__result.TryGetValue("Modules", out string moduleList) || string.IsNullOrEmpty(moduleList))
                return;

            var modules = moduleList.Split(MBSaveLoad.ModuleCodeSeperator);
            int legacyIndex = Array.IndexOf(modules, LegacyModuleId);
            if (legacyIndex < 0 || Array.LastIndexOf(modules, LegacyModuleId) != legacyIndex
                || Array.IndexOf(modules, CurrentModuleId) >= 0)
                return;

            // Bannerlord compares the module list and version before loading any behavior state.
            // Keep the file, campaign identity, and native save type IDs intact.
            modules[legacyIndex] = CurrentModuleId;
            __result[CurrentVersionKey] = version;
            __result["Modules"] = string.Join(MBSaveLoad.ModuleCodeSeperator.ToString(), modules);
        }
    }
}
