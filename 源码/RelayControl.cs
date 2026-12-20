using System;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace DarkFogControl
{
    // 中继站发射控制：开启后停用巢穴的自动发射检测，手动发射仍可通过召唤逻辑直接派发。
    [HarmonyPatch]
    internal static class RelayControl
    {
        private const string PatchGuid = "lilingxi1998.plugin.DarkFogControl.RelayControl";

        internal static ConfigEntry<bool> LaunchDisabledConfig { get; private set; }

        private static ManualLogSource Log;
        private static Harmony harmony;
        private static EventHandler settingChangedHandler;

        internal static void Init(ConfigEntry<bool> launchDisabledConfig, ManualLogSource log)
        {
            UnsubscribeSettingChanged();

            Log = log;
            LaunchDisabledConfig = launchDisabledConfig;
            settingChangedHandler = OnSettingChanged;
            LaunchDisabledConfig.SettingChanged += settingChangedHandler;
            SetActive(LaunchDisabledConfig.Value);
        }

        internal static void Uninit()
        {
            UnsubscribeSettingChanged();
            SetActive(false);
            settingChangedHandler = null;
            LaunchDisabledConfig = null;
            Log = null;
        }

        private static void UnsubscribeSettingChanged()
        {
            if (LaunchDisabledConfig != null && settingChangedHandler != null)
            {
                LaunchDisabledConfig.SettingChanged -= settingChangedHandler;
            }
        }

        private static void OnSettingChanged(object sender, EventArgs args)
        {
            SetActive(LaunchDisabledConfig != null && LaunchDisabledConfig.Value);
        }

        // active 表示禁用自动发射的补丁生效，不影响手动派发。
        private static void SetActive(bool active)
        {
            if (active)
            {
                if (harmony != null)
                {
                    return;
                }

                harmony = Harmony.CreateAndPatchAll(typeof(RelayControl), PatchGuid);
                Log?.LogInfo("RelayControl automatic launch detection disabled");
                return;
            }

            if (harmony == null)
            {
                return;
            }

            harmony.UnpatchSelf();
            harmony = null;
            Log?.LogInfo("RelayControl automatic launch detection enabled");
        }

        // 停用发射检测；手动发射直接调用 TryDispatchFromHive，不经过此方法。
        [HarmonyPrefix]
        [HarmonyPatch(typeof(EnemyDFHiveSystem), "DetermineRelayDemand")]
        private static bool DetermineRelayDemandPrefix()
        {
            return false;
        }
    }
}
