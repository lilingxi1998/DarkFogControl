using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace DarkFogControl
{
    // 自动清理：配置与补丁生命周期、每帧调度、独立的单位和建筑轮询。
    internal static partial class DarkFogControl
    {
        private const string AutoClearPatchGuid = "lilingxi1998.plugin.DarkFogControl.DarkFogAutoClear";
        // 没有基地时不要每帧全量扫描基地池；空闲期间按帧数间隔重新查找新基地。
        private const int AutoClearIdleRescanFrames = 60;
        // 自动清理时 enemyPool 兜底扫描间隔：30 帧，约 0.5 秒（60 FPS）。
        private const int AutoClearFallbackScanFrames = 30;

        internal static ConfigEntry<bool> AutoClearEnabledConfig { get; private set; }
        internal static ConfigEntry<bool> AutoClearBuildingsEnabledConfig { get; private set; }

        private static Harmony autoClearHarmony;
        private static EventHandler autoClearSettingChangedHandler;
        private static readonly BaseRotation unitRotation = new BaseRotation();
        private static readonly BaseRotation buildingRotation = new BaseRotation();
        private static readonly Dictionary<int, int> nextFallbackFrameByBase = new Dictionary<int, int>();

        internal static void InitAutoClear(ConfigEntry<bool> enabledConfig, ConfigEntry<bool> buildingsEnabledConfig)
        {
            UnsubscribeAutoClearSettings();

            AutoClearEnabledConfig = enabledConfig;
            AutoClearBuildingsEnabledConfig = buildingsEnabledConfig;
            autoClearSettingChangedHandler = OnAutoClearSettingChanged;
            if (AutoClearEnabledConfig != null)
            {
                AutoClearEnabledConfig.SettingChanged += autoClearSettingChangedHandler;
            }

            if (AutoClearBuildingsEnabledConfig != null)
            {
                AutoClearBuildingsEnabledConfig.SettingChanged += autoClearSettingChangedHandler;
            }

            SetAutoClearActive(IsAnyAutoClearEnabled());
        }

        internal static void UninitAutoClear()
        {
            UnsubscribeAutoClearSettings();

            SetAutoClearActive(false);
            autoClearSettingChangedHandler = null;
            AutoClearEnabledConfig = null;
            AutoClearBuildingsEnabledConfig = null;
            unitRotation.Reset(-1);
            nextFallbackFrameByBase.Clear();
            unitRotation.ClearBuffers();
            buildingRotation.Reset(-1);
            buildingRotation.ClearBuffers();
        }

        private static void UnsubscribeAutoClearSettings()
        {
            if (autoClearSettingChangedHandler == null)
            {
                return;
            }

            if (AutoClearEnabledConfig != null)
            {
                AutoClearEnabledConfig.SettingChanged -= autoClearSettingChangedHandler;
            }

            if (AutoClearBuildingsEnabledConfig != null)
            {
                AutoClearBuildingsEnabledConfig.SettingChanged -= autoClearSettingChangedHandler;
            }
        }

        private static bool IsAnyAutoClearEnabled()
        {
            return (AutoClearEnabledConfig != null && AutoClearEnabledConfig.Value)
                || (AutoClearBuildingsEnabledConfig != null && AutoClearBuildingsEnabledConfig.Value);
        }

        private static void OnAutoClearSettingChanged(object sender, EventArgs args)
        {
            SetAutoClearActive(IsAnyAutoClearEnabled());
        }

        private static void SetAutoClearActive(bool active)
        {
            if (active)
            {
                if (autoClearHarmony != null)
                {
                    return;
                }

                autoClearHarmony = Harmony.CreateAndPatchAll(typeof(DarkFogControl), AutoClearPatchGuid);
                LogInfo("DarkFogControl AutoClear enabled - per-frame staggered cleanup");
                return;
            }

            if (autoClearHarmony == null)
            {
                return;
            }

            autoClearHarmony.UnpatchSelf();
            autoClearHarmony = null;
            LogInfo("DarkFogControl AutoClear disabled");
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(GameMain), "Update")]
        private static void GameMain_Update_Postfix()
        {
            if (GameMain.mainPlayer == null)
            {
                return;
            }

            if (AutoClearEnabledConfig != null && AutoClearEnabledConfig.Value)
            {
                AutoClearNextBase();
            }

            if (AutoClearBuildingsEnabledConfig != null && AutoClearBuildingsEnabledConfig.Value)
            {
                AutoClearNextBaseBuildings();
            }
        }

        // 两个开关各自获取当前工厂；单位清理期间星球或工厂状态可能改变。
        private static bool TryGetLocalFactory(out PlanetData planet, out PlanetFactory factory)
        {
            planet = GameMain.localPlanet;
            factory = planet == null ? null : GameMain.data.GetOrCreateFactory(planet);
            return factory?.enemySystem?.bases != null;
        }

        private static void AutoClearNextBase()
        {
            if (!TryGetLocalFactory(out PlanetData planet, out PlanetFactory factory))
            {
                return;
            }

            int frame = Time.frameCount;
            if (unitRotation.PlanetId != planet.id)
            {
                unitRotation.Reset(planet.id);
                nextFallbackFrameByBase.Clear();
            }

            ScanResult result = unitRotation.TakeNext(factory, frame, out int baseId);
            if (result == ScanResult.Empty)
            {
                ClearDarkFogAssaultTips();
            }

            if (result != ScanResult.Ready)
            {
                return;
            }

            if (GetGroundBase(factory, baseId) == null)
            {
                nextFallbackFrameByBase.Remove(baseId);
            }
            else
            {
                unitRotation.PrepareBuffers(baseId);
                // 字典未命中时 TryGetValue 写入默认值 0。
                nextFallbackFrameByBase.TryGetValue(baseId, out int nextFrame);
                bool scanFallback = frame >= nextFrame;
                if (scanFallback)
                {
                    nextFallbackFrameByBase[baseId] = frame + AutoClearFallbackScanFrames;
                }

                ClearGroundUnitsAndFormations(
                    factory, unitRotation.BaseList, unitRotation.BaseSet, unitRotation.RemovedModels, scanFallback);
                RemoveRememberedEnemyModels(factory, unitRotation.RemovedModels);
            }

            // 最后一个槽位即使已经失效也要刷新；判断在清理之后执行。
            if (unitRotation.IsLast)
            {
                RefreshGroundDefenseSearch(factory);
                ClearDarkFogAssaultTips();
            }
        }

        private static void AutoClearNextBaseBuildings()
        {
            if (!TryGetLocalFactory(out PlanetData planet, out PlanetFactory factory))
            {
                return;
            }

            int frame = Time.frameCount;
            if (buildingRotation.PlanetId != planet.id)
            {
                buildingRotation.Reset(planet.id);
            }

            if (buildingRotation.TakeNext(factory, frame, out int baseId) != ScanResult.Ready)
            {
                return;
            }

            if (GetGroundBase(factory, baseId) != null)
            {
                buildingRotation.PrepareBuffers(baseId);
                ClearGroundNonCoreBuildings(
                    factory, buildingRotation.BaseList, buildingRotation.BaseSet, buildingRotation.RemovedModels);
                ClearLocalDarkFogBuildingRenderResidue(planet, factory, buildingRotation.RemovedModels);
            }

            if (buildingRotation.IsLast)
            {
                RefreshGroundDefenseSearch(factory);
            }
        }

        private enum ScanResult
        {
            Waiting,
            Empty,
            Ready
        }

        // 每条通道独占一个游标和一组工作缓冲。换星只重置扫描，不提前清空缓冲。
        private sealed class BaseRotation
        {
            private readonly List<int> baseIds = new List<int>();
            private int index;
            private int nextScanFrame;

            public int PlanetId { get; private set; } = -1;
            public bool IsLast => index == baseIds.Count;
            public readonly List<int> BaseList = new List<int>();
            public readonly HashSet<int> BaseSet = new HashSet<int>();
            public readonly List<EnemyModelRef> RemovedModels = new List<EnemyModelRef>();

            public void Reset(int planetId)
            {
                PlanetId = planetId;
                baseIds.Clear();
                index = 0;
                nextScanFrame = 0;
            }

            public ScanResult TakeNext(PlanetFactory factory, int frame, out int baseId)
            {
                baseId = 0;
                // 只有空列表需要等待；走完非空列表后，下一帧立即重新收集。
                bool empty = baseIds.Count == 0;
                if (empty && frame < nextScanFrame)
                {
                    return ScanResult.Waiting;
                }

                if (empty || index >= baseIds.Count)
                {
                    CollectGroundBaseIdsDescending(factory.enemySystem.bases, baseIds);
                    index = 0;
                    if (baseIds.Count == 0)
                    {
                        nextScanFrame = frame + AutoClearIdleRescanFrames;
                        return ScanResult.Empty;
                    }
                }

                baseId = baseIds[index];
                index++;
                return ScanResult.Ready;
            }

            public void PrepareBuffers(int baseId)
            {
                BaseList.Clear();
                BaseList.Add(baseId);
                BaseSet.Clear();
                BaseSet.Add(baseId);
                RemovedModels.Clear();
            }

            public void ClearBuffers()
            {
                BaseList.Clear();
                BaseSet.Clear();
                RemovedModels.Clear();
            }
        }
    }
}
