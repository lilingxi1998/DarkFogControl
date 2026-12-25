using System;
using BepInEx;
using BepInEx.Logging;
using UnityEngine;
using UXAssist.Common;
using UXAssist.UI;

namespace DarkFogControl
{
    // DarkFogControl 的 BepInEx 入口类：注册配置、初始化各功能模块，并把控制按钮/开关注入 UXAssist 配置窗口。
    [BepInPlugin("lilingxi1998.plugin.DarkFogControl", "DarkFogControl", "1.0.0")]
    [BepInDependency(UXAssist.PluginInfo.PLUGIN_GUID)]
    public class DarkFogControlPlugin : BaseUnityPlugin
    {
        // UXAssist 的 I18N 和控件接口都使用字符串 key，集中定义可以减少按钮文本和配置项写错的风险。
        private const string WindowTitleKey = "hard_fog_control";
        private const string KillGroundUnitsKey = "kill_ground_units";
        private const string DestroyGroundBuildingsKey = "destroy_ground_buildings";
        private const string ClearCurrentPlanetKey = "clear_current_planet";
        private const string DeleteOwnerlessRuinsKey = "delete_ownerless_ruins";
        private const string GeothermalRuinBuildKey = "geothermal_ruin_build";
        private const string AutoClearGroundUnitsKey = "auto-clear-ground-units";
        private const string AutoClearGroundBuildingsKey = "auto-clear-ground-buildings";
        private const string SuperThreatReducerHiveKey = "super-threat-reducer-hive-enabled";
        private const string SuperThreatReducerGroundKey = "super-threat-reducer-ground-enabled";
        private const string RelayLaunchDisabledKey = "relay-launch-disabled";
        private const string MaxDarkFogHivesKey = "max-dark-fog-hives";
        private const string MaxDarkFogBasesKey = "max-dark-fog-bases";
        private const string ManualLaunchKey = "manual-launch";

        // 两列控件共用起始高度和行距。
        private const float TopY = 10f;
        private const float RowHeight = 36f;
        private const int FontSize = 16;

        private static UIButton killGroundUnitsButton;
        private static UIButton destroyGroundBuildingsButton;
        private static UIButton clearCurrentPlanetButton;
        private static UIButton deleteOwnerlessRuinsButton;
        private static UIButton maxDarkFogHivesButton;
        private static UIButton maxDarkFogBasesButton;
        private static UIButton manualLaunchButton;
        private static MyConfigWindow configWindow;

        // 共享日志入口；按钮型模块和配置型模块都通过它写入同一个 DarkFogControl 日志源。
        internal static ManualLogSource Log;

        // BepInEx 在插件加载时调用 Awake；这里完成配置绑定、模块初始化、翻译注册和 UI 创建事件挂接。
        public void Awake()
        {
            // 先注入日志引用，后续模块初始化失败或运行时操作都能留下统一日志。
            Log = Logger;
            DarkFogControl.Log = Logger;
            SurfaceRuinControl.Log = Logger;
            DarkFogLevelControl.Log = Logger;
            DarkFogSummonControl.Init(Logger);

            // 每个控制器保存自己的 ConfigEntry，并在配置变更时安装或卸载对应 Harmony Patch。
            SuperThreatReducerControl.Init(
                Config.Bind("DarkFogControl", "SuperThreatReducerHiveEnabled", false, "开启太空巢穴降压。清零太空巢穴威胁度并跳过袭击扫描。"),
                Config.Bind("DarkFogControl", "SuperThreatReducerGroundEnabled", false, "开启地面基地降压。跳过地面基地威胁度累积和袭击扫描。"),
                Logger);
            RelayControl.Init(
                Config.Bind("DarkFogControl", "RelayLaunchDisabled", false, "开启后停用巢穴自动发射中继站的检测；手动发射仍然可用。"),
                Logger);
            DarkFogControl.InitAutoClear(
                Config.Bind("DarkFogControl", "AutoClearGroundUnitsEnabled", false, "持续清理地面黑雾单位，每帧处理一个基地（可能导致卡顿！）"),
                Config.Bind("DarkFogControl", "AutoClearGroundBuildingsEnabled", false, "持续清理地面黑雾非核心建筑，每帧处理一个基地（可能导致卡顿！）"));
            GeothermalRuinBuildMode.Init(Logger);

            RegisterTranslations();

            // UXAssist 的配置窗口可能晚于插件 Awake 创建，所以用事件延迟注入 DarkFogControl 的页签。
            MyConfigWindow.OnUICreated += CreateUI;
            Log.LogInfo("DarkFogControl 初始化");
        }

        private static void RegisterTranslations()
        {
            I18N.Add(WindowTitleKey, "Dark Fog Control", "黑雾操控");
            I18N.Add(KillGroundUnitsKey, "Kill ground Dark Fog units", "消灭地面黑雾单位");
            I18N.Add(DestroyGroundBuildingsKey, "Destroy ground Dark Fog buildings", "消灭地面黑雾建筑");
            I18N.Add(ClearCurrentPlanetKey, "Thoroughly destroy ground Dark Fog bases", "彻底摧毁地面黑雾基地");
            I18N.Add(DeleteOwnerlessRuinsKey, "Delete ownerless ground ruins", "删除地面无主废墟");
            I18N.Add(GeothermalRuinBuildKey, "Geothermal ruin build", "地热废墟建造");
            I18N.Add(AutoClearGroundUnitsKey, "Auto clear ground Dark Fog units", "持续消灭地面黑雾单位");
            I18N.Add(AutoClearGroundBuildingsKey, "Auto clear ground Dark Fog buildings", "持续消灭地面黑雾建筑");
            I18N.Add(SuperThreatReducerHiveKey, "Space Hive Suppression", "太空巢穴降压");
            I18N.Add(SuperThreatReducerGroundKey, "Ground Base Suppression", "地面基地降压");
            I18N.Add(RelayLaunchDisabledKey, "Stop relay launch", "停止中继站发射");
            I18N.Add(MaxDarkFogHivesKey, "Max space Dark Fog hive level", "太空黑雾巢穴升满级");
            I18N.Add(MaxDarkFogBasesKey, "Max ground Dark Fog base level", "地面黑雾基地升满级");
            I18N.Add(ManualLaunchKey, "Launch relays for summoning beacons across the star system", "全星系召唤发射");
            I18N.Apply();
        }

        // 插件卸载或游戏关闭时释放事件和 Harmony Patch，避免下次加载时重复挂接或保留失效配置引用。
        public void OnDestroy()
        {
            MyConfigWindow.OnUICreated -= CreateUI;
            DarkFogControl.UninitAutoClear();
            SuperThreatReducerControl.Uninit();
            RelayControl.Uninit();
            GeothermalRuinBuildMode.Uninit();
            DarkFogControl.Log = null;
            SurfaceRuinControl.Log = null;
            DarkFogLevelControl.Log = null;
            DarkFogSummonControl.Uninit();
            configWindow = null;
            Log = null;
        }

        // 创建 DarkFogControl 的配置页；左侧放常驻开关，右侧放立即执行的存档/星球操作按钮。
        private static void CreateUI(MyConfigWindow wnd, RectTransform trans)
        {
            configWindow = wnd;

            wnd.AddSplitter(trans, 10f);
            wnd.AddTabGroup(trans, WindowTitleKey, "tab-group-hard-fog");
            RectTransform tab = wnd.AddTab(trans, WindowTitleKey);
            AddConfigSwitches(wnd, tab);
            AddActionButtons(wnd, tab);
        }

        private static void AddConfigSwitches(MyConfigWindow wnd, RectTransform tab)
        {
            const float leftX = 10f;
            float y = TopY;

            // 这些复选框直接绑定 ConfigEntry；用户切换时控制器会收到 SettingChanged 并更新补丁状态。
            wnd.AddCheckBox(leftX, y, tab, SuperThreatReducerControl.EnabledConfigHive, SuperThreatReducerHiveKey, FontSize);
            y += RowHeight;
            wnd.AddCheckBox(leftX, y, tab, SuperThreatReducerControl.EnabledConfigGround, SuperThreatReducerGroundKey, FontSize);
            y += RowHeight;
            wnd.AddCheckBox(leftX, y, tab, RelayControl.LaunchDisabledConfig, RelayLaunchDisabledKey, FontSize);
            y += RowHeight;
            wnd.AddCheckBox(leftX, y, tab, DarkFogControl.AutoClearEnabledConfig, AutoClearGroundUnitsKey, FontSize);
            y += RowHeight;
            wnd.AddCheckBox(leftX, y, tab, DarkFogControl.AutoClearBuildingsEnabledConfig, AutoClearGroundBuildingsKey, FontSize);
        }

        private static void AddActionButtons(MyConfigWindow wnd, RectTransform tab)
        {
            const float rightX = 400f;
            const int width = 240;
            float y = TopY;

            manualLaunchButton = wnd.AddButton(
                rightX, y, width, tab, ManualLaunchKey, FontSize, "button-manual-launch", OnManualLaunchClicked);
            y += RowHeight;
            maxDarkFogHivesButton = wnd.AddButton(
                rightX, y, width, tab, MaxDarkFogHivesKey, FontSize, "button-max-dark-fog-hives", OnMaxDarkFogHivesClicked);
            y += RowHeight;
            maxDarkFogBasesButton = wnd.AddButton(
                rightX, y, width, tab, MaxDarkFogBasesKey, FontSize, "button-max-dark-fog-bases", OnMaxDarkFogBasesClicked);
            y += RowHeight;
            killGroundUnitsButton = wnd.AddButton(
                rightX, y, width, tab, KillGroundUnitsKey, FontSize, "button-kill-ground-units", OnKillGroundUnitsClicked);
            y += RowHeight;
            destroyGroundBuildingsButton = wnd.AddButton(
                rightX, y, width, tab, DestroyGroundBuildingsKey, FontSize, "button-destroy-ground-buildings", OnDestroyGroundBuildingsClicked);
            y += RowHeight;
            clearCurrentPlanetButton = wnd.AddButton(
                rightX, y, width, tab, ClearCurrentPlanetKey, FontSize, "button-clear-current-planet-dark-fog", OnClearCurrentPlanetClicked);
            y += RowHeight;
            deleteOwnerlessRuinsButton = wnd.AddButton(
                rightX, y, width, tab, DeleteOwnerlessRuinsKey, FontSize, "button-delete-ownerless-ruins", OnDeleteOwnerlessRuinsClicked);
            y += RowHeight;
            wnd.AddButton(
                rightX, y, width, tab, GeothermalRuinBuildKey, FontSize, "button-geothermal-ruin-build", OnGeothermalRuinBuildClicked);
        }

        // 只消灭当前星球地面黑雾单位的按钮动作。
        private static void OnKillGroundUnitsClicked()
        {
            RunWithButtonDisabled(killGroundUnitsButton, DarkFogControl.ClearCurrentPlanetGroundUnitsOnly);
        }

        // 消灭当前星球除基地核心以外的全部地面黑雾建筑，不处理地面单位。
        private static void OnDestroyGroundBuildingsClicked()
        {
            RunWithButtonDisabled(destroyGroundBuildingsButton, DarkFogControl.DestroyCurrentPlanetGroundBuildings);
        }

        // 彻底清理当前星球的地面黑雾基地。
        private static void OnClearCurrentPlanetClicked()
        {
            RunWithButtonDisabled(clearCurrentPlanetButton, DarkFogControl.ClearCurrentPlanetDarkFog);
        }

        // 清理当前星球上没有基地和地热绑定的基地坑废墟。
        private static void OnDeleteOwnerlessRuinsClicked()
        {
            RunWithButtonDisabled(deleteOwnerlessRuinsButton, SurfaceRuinControl.DeleteOwnerlessRuinsOnCurrentPlanet);
        }

        // 进入原版地热电站连续建造模式，后续由模式补丁负责放宽地热资源条件并创建废墟，地基检查仍由原版负责。
        private static void OnGeothermalRuinBuildClicked()
        {
            GeothermalRuinBuildMode.StartBuildMode();
            if (GeothermalRuinBuildMode.IsActive)
            {
                configWindow?.Close();
            }
        }

        // 将当前恒星系所有存活黑雾巢穴提升到满级。
        private static void OnMaxDarkFogHivesClicked()
        {
            RunWithButtonDisabled(maxDarkFogHivesButton, DarkFogLevelControl.MaximizeHivesOnCurrentStar);
        }

        // 将当前星球所有地面黑雾基地提升到满级。
        private static void OnMaxDarkFogBasesClicked()
        {
            RunWithButtonDisabled(maxDarkFogBasesButton, DarkFogLevelControl.MaximizeGroundBasesOnCurrentPlanet);
        }

        // 为当前星系所有召唤信标排队发射中继站。
        private static void OnManualLaunchClicked()
        {
            RunWithButtonDisabled(manualLaunchButton, DarkFogSummonControl.LaunchToAllSummoningBeacons);
        }

        // 执行按钮动作期间临时禁用按钮；即使 action 抛异常，finally 也会恢复按钮状态。
        private static void RunWithButtonDisabled(UIButton button, Action action)
        {
            if (button != null)
            {
                button.enabled = false;
            }

            try
            {
                action();
            }
            catch (Exception ex)
            {
                Log?.LogError("DarkFogControl button action failed: " + ex);
            }
            finally
            {
                if (button != null)
                {
                    button.enabled = true;
                }
            }
        }
    }
}
