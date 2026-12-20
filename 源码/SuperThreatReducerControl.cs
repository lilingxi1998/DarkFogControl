using System;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace DarkFogControl
{
    /// <summary>
    /// 太空巢穴和地面基地共用一套补丁，各自按配置控制威胁度和袭击判定。
    /// </summary>
    [HarmonyPatch]
    internal static class SuperThreatReducerControl
    {
        // 独立 Harmony ID 让本模块可以单独卸载，不影响 DarkFogControl 其他补丁。
        private const string PatchGuid = "lilingxi1998.plugin.DarkFogControl.SuperThreatReducer";

        // 太空巢穴和地面基地分成两个开关，因为玩家可能只想关闭其中一种威胁来源。
        internal static ConfigEntry<bool> EnabledConfigHive { get; private set; }
        internal static ConfigEntry<bool> EnabledConfigGround { get; private set; }

        private static ManualLogSource Log;
        private static Harmony harmony;
        private static EventHandler settingChangedHandler;

        // 初始化两个配置项，并根据任意一个开关是否启用来决定是否安装补丁。
        internal static void Init(
            ConfigEntry<bool> enabledConfigHive,
            ConfigEntry<bool> enabledConfigGround,
            ManualLogSource log)
        {
            // 防御性解绑旧配置，避免热重载或重复 Init 后事件处理器叠加。
            UnsubscribeSettings();

            // 保存依赖并同时监听两个开关；Harmony 只装一套，具体行为在补丁函数里按开关分流。
            Log = log;
            EnabledConfigHive = enabledConfigHive;
            EnabledConfigGround = enabledConfigGround;
            settingChangedHandler = OnSettingChanged;
            EnabledConfigHive.SettingChanged += settingChangedHandler;
            EnabledConfigGround.SettingChanged += settingChangedHandler;
            UpdateHarmonyState();
        }

        // 插件卸载时解绑配置事件并卸载补丁，防止静态事件保留已失效的控制器状态。
        internal static void Uninit()
        {
            UnsubscribeSettings();
            DestroyHarmony();
            settingChangedHandler = null;
            EnabledConfigHive = null;
            EnabledConfigGround = null;
            Log = null;
        }

        private static void UnsubscribeSettings()
        {
            if (settingChangedHandler == null)
            {
                return;
            }

            if (EnabledConfigHive != null)
            {
                EnabledConfigHive.SettingChanged -= settingChangedHandler;
            }

            if (EnabledConfigGround != null)
            {
                EnabledConfigGround.SettingChanged -= settingChangedHandler;
            }
        }

        // 任一配置变更后重新计算整体 Harmony 状态。
        private static void OnSettingChanged(object sender, EventArgs args)
        {
            UpdateHarmonyState();
        }

        // 只要太空或地面降压有一个启用，就需要安装补丁；具体行为由各补丁函数判断。
        private static bool IsAnyEnabled =>
            (EnabledConfigHive != null && EnabledConfigHive.Value) ||
            (EnabledConfigGround != null && EnabledConfigGround.Value);

        // 根据两个开关的组合决定安装或卸载 Harmony，避免无功能启用时仍拦截游戏逻辑。
        private static void UpdateHarmonyState()
        {
            if (IsAnyEnabled)
            {
                EnsureHarmony();
            }
            else
            {
                DestroyHarmony();
            }
        }

        // 确保补丁只安装一次；重复安装会让 Prefix/Postfix 多次执行。
        private static void EnsureHarmony()
        {
            if (harmony != null)
            {
                return;
            }

            harmony = Harmony.CreateAndPatchAll(typeof(SuperThreatReducerControl), PatchGuid);
            Log?.LogInfo("SuperThreatReducer enabled");
        }

        // 卸载本模块所有补丁；两个开关都关闭时恢复原版威胁逻辑。
        private static void DestroyHarmony()
        {
            if (harmony == null)
            {
                return;
            }

            harmony.UnpatchSelf();
            harmony = null;
            Log?.LogInfo("SuperThreatReducer disabled");
        }

        // 太空巢穴：保留 DecisionAI 的感知和仇恨更新，只在原方法返回后清零威胁。
        [HarmonyPostfix]
        [HarmonyPatch(typeof(EnemyDFHiveSystem), "DecisionAI")]
        private static void EnemyDFHiveSystem_DecisionAI_Postfix(EnemyDFHiveSystem __instance)
        {
            // 太空降压未启用时不修改任何巢穴状态。
            if (EnabledConfigHive == null || !EnabledConfigHive.Value)
            {
                return;
            }

            // 只处理已经实体化并存活的巢穴，避免改到未加载或已死亡的系统数据。
            if (__instance == null || !__instance.realized || !__instance.isAlive)
            {
                return;
            }

            __instance.evolve.threat = 0;
            __instance.evolve.threatshr = 0;
        }

        // 太空降压开启时跳过跨星球电网扫描和袭击判定。
        [HarmonyPrefix]
        [HarmonyPatch(typeof(EnemyDFHiveSystem), "AssaultingWavesDetermineAI")]
        private static bool EnemyDFHiveSystem_AssaultingWavesDetermineAI_Prefix()
        {
            return EnabledConfigHive == null || !EnabledConfigHive.Value;
        }

        // 地面基地：地面降压开启时跳过电网扫描、威胁累积和袭击判定。
        [HarmonyPrefix]
        [HarmonyPatch(typeof(DFGBaseComponent), "UpdateFactoryThreat")]
        private static bool DFGBaseComponent_UpdateFactoryThreat_Prefix()
        {
            return EnabledConfigGround == null || !EnabledConfigGround.Value;
        }
    }
}
