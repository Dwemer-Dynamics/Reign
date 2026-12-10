using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Reign.Client.Dialogue.UI;
using Reign.Client.Reputation.UI;
using SandBox.View.Map;
using TaleWorlds.InputSystem;

namespace Reign.Client.Platform.Integration
{
    // The native global map bar also ticks over modal screens opened above an
    // inventory/party panel. Those screens need not register campaign shortcuts.
    internal static class ReignMapBarInputSafetyPatch
    {
        private const string HarmonyId = "com.bannerlordreign.reign.mapbar.input_safety";
        private static readonly FieldInfo RegisteredGameKeys =
            AccessTools.Field(typeof(InputContext), "_registeredGameKeys");
        private static readonly HashSet<InputKey> ClaimedThisFrame = new HashSet<InputKey>();
        private static readonly HashSet<InputKey> ClaimedShortcutPresses = new HashSet<InputKey>();
        private static Harmony _harmony;

        internal static void Apply()
        {
            if (_harmony != null) return;
            try
            {
                if (RegisteredGameKeys == null || RegisteredGameKeys.FieldType != typeof(List<GameKey>))
                    throw new MissingFieldException("InputContext._registeredGameKeys has an unsupported layout.");

                Type mapBar = Type.GetType("SandBox.GauntletUI.Map.GauntletMapBarGlobalLayer, SandBox.GauntletUI", true);
                Type navalMapBar = Type.GetType("NavalDLC.GauntletUI.Map.GauntletNavalMapBarGlobalLayer, NavalDLC.GauntletUI", false);
                _harmony = new Harmony(HarmonyId);
                Patch(mapBar);
                if (navalMapBar != null) Patch(navalMapBar);
                ReignLog.Info("Installed map-bar input safety patch (Naval DLC: " + (navalMapBar != null) + ").");
            }
            catch (Exception ex)
            {
                Unapply();
                ReignLog.Warn("Map-bar input safety patch failed to load: " + ex);
                return;
            }

            try { PatchNavigation(); }
            catch (Exception ex) { ReignLog.Warn("Map navigation shortcut press patch failed to load: " + ex); }
        }

        internal static void Unapply()
        {
            _harmony?.UnpatchAll(HarmonyId);
            _harmony = null;
            ClaimedThisFrame.Clear();
            ClaimedShortcutPresses.Clear();
        }

        internal static bool IsCampaignShortcutPressed(InputKey key) =>
            Input.IsKeyPressed(key)
            && (Input.IsKeyDown(InputKey.LeftAlt) || Input.IsKeyDown(InputKey.RightAlt))
            && !Input.IsKeyDown(InputKey.LeftControl) && !Input.IsKeyDown(InputKey.RightControl)
            && !Input.IsKeyDown(InputKey.LeftShift) && !Input.IsKeyDown(InputKey.RightShift);

        internal static void ClaimCampaignShortcutPress(InputKey key)
        {
            ClaimedThisFrame.Add(key);
            ClaimedShortcutPresses.Add(key);
        }

        // A release can arrive after Alt has been lifted and can be read by more
        // than one native layer. Keep claimed presses through that entire frame.
        internal static void BeginInputFrame()
        {
            ClaimedThisFrame.Clear();
            ClaimedShortcutPresses.RemoveWhere(key =>
                Input.IsKeyPressed(key) || (!Input.IsKeyDown(key) && !Input.IsKeyReleased(key)));
        }

        private static void PatchNavigation()
        {
            MethodInfo target = AccessTools.DeclaredMethod(typeof(MapScreen), "TickNavigationInput", new[] { typeof(float) });
            if (target == null || target.ReturnType != typeof(bool))
                throw new MissingMethodException(typeof(MapScreen).FullName, "TickNavigationInput(float)");
            _harmony.Patch(target, transpiler: new HarmonyMethod(typeof(ReignMapBarInputSafetyPatch), nameof(GuardPressedReads)));
        }

        private static void Patch(Type type)
        {
            MethodInfo target = AccessTools.DeclaredMethod(type, "HandlePanelSwitchingInput", new[] { typeof(InputContext) });
            if (target == null || target.ReturnType != typeof(bool))
                throw new MissingMethodException(type.FullName, "HandlePanelSwitchingInput(InputContext)");
            _harmony.Patch(target, transpiler: new HarmonyMethod(typeof(ReignMapBarInputSafetyPatch), nameof(GuardReleasedReads)));
        }

        private static IEnumerable<CodeInstruction> GuardPressedReads(IEnumerable<CodeInstruction> instructions) =>
            GuardShortcutReads(instructions, nameof(InputContext.IsGameKeyPressed), nameof(IsRegisteredGameKeyPressed));

        private static IEnumerable<CodeInstruction> GuardReleasedReads(IEnumerable<CodeInstruction> instructions) =>
            GuardShortcutReads(instructions, nameof(InputContext.IsGameKeyReleased), nameof(IsRegisteredGameKeyReleased));

        private static IEnumerable<CodeInstruction> GuardShortcutReads(IEnumerable<CodeInstruction> instructions,
            string nativeMethod, string guardedMethod)
        {
            MethodInfo original = AccessTools.Method(typeof(InputContext), nativeMethod, new[] { typeof(int) });
            MethodInfo guarded = AccessTools.Method(typeof(ReignMapBarInputSafetyPatch), guardedMethod);
            int replaced = 0;
            foreach (CodeInstruction instruction in instructions)
            {
                if (instruction.Calls(original))
                {
                    // Keep branch labels and exception blocks attached to the call.
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = guarded;
                    replaced++;
                }
                yield return instruction;
            }
            if (replaced == 0)
                throw new InvalidOperationException("No native campaign shortcut reads were found for " + nativeMethod + ".");
        }

        private static GameKey FindRegisteredGameKey(InputContext inputContext, int gameKey)
        {
            var keys = inputContext == null ? null : RegisteredGameKeys.GetValue(inputContext) as List<GameKey>;
            return keys != null && gameKey >= 0 && gameKey < keys.Count ? keys[gameKey] : null;
        }

        internal static bool IsRegisteredGameKeyPressed(InputContext inputContext, int gameKey)
        {
            var binding = FindRegisteredGameKey(inputContext, gameKey);
            if (binding == null || !inputContext.IsGameKeyPressed(gameKey)) return false;
            var keyboard = binding.KeyboardKey;
            if (keyboard == null || !inputContext.IsKeyPressed(keyboard.InputKey)) return true;
            var key = keyboard.InputKey;
            // Map navigation can read the press before the Reign overlay tick.
            if (!IsCampaignShortcutPressed(key) ||
                (!ClaimedThisFrame.Contains(key) && !CanHandleReignShortcut(key))) return true;

            return binding.ControllerKey is Key controller && inputContext.IsKeyPressed(controller.InputKey);
        }

        internal static bool IsRegisteredGameKeyReleased(InputContext inputContext, int gameKey)
        {
            var binding = FindRegisteredGameKey(inputContext, gameKey);
            if (binding == null || !inputContext.IsGameKeyReleased(gameKey)) return false;
            var keyboard = binding.KeyboardKey;
            if (keyboard == null || !ClaimedShortcutPresses.Contains(keyboard.InputKey)
                || !inputContext.IsKeyReleased(keyboard.InputKey)) return true;

            // A controller release can independently trigger the same game action.
            return binding.ControllerKey is Key controller && inputContext.IsKeyReleased(controller.InputKey);
        }

        private static bool CanHandleReignShortcut(InputKey key)
        {
            switch (key)
            {
                case InputKey.L: return ReignReputationLog.CanHandleCampaignShortcut();
                case InputKey.P: return ReignPartyChatScreenManager.CanHandleCampaignShortcut();
                case InputKey.M: return ReignCorrespondenceScreenManager.CanHandleCampaignShortcut();
                default: return false;
            }
        }
    }
}
