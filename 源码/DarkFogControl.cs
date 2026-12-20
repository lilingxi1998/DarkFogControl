using System;
using System.Collections.Generic;
using BepInEx.Logging;
using HarmonyLib;

namespace DarkFogControl
{
    // 手动清理入口。完整摧毁依次处理单位、阵型、建筑、中继、核心和基地组件。
    [HarmonyPatch]
    internal static partial class DarkFogControl
    {
        // DarkFogControlPlugin 注入日志；按钮操作和自动清理都通过它记录日志。
        internal static ManualLogSource Log;

        // UI 按钮入口：清理当前星球的地面暗雾基地。
        internal static void ClearCurrentPlanetDarkFog()
        {
            if (GameMain.mainPlayer == null)
            {
                Feedback.Report("彻底摧毁基地：当前没有玩家角色。", Log);
                return;
            }

            PlanetData planet = GameMain.localPlanet;
            if (planet == null)
            {
                Feedback.Report("彻底摧毁基地：当前不在星球表面。", Log);
                return;
            }

            ClearPlanetDarkFog(planet);
        }

        // UI 按钮入口：只消灭当前星球全部地面黑雾基地的移动单位，不摧毁建筑和核心。
        internal static void ClearCurrentPlanetGroundUnitsOnly()
        {
            if (GameMain.mainPlayer == null)
            {
                return;
            }

            PlanetData planet = GameMain.localPlanet;
            if (planet == null)
            {
                return;
            }

            PlanetFactory planetFactory = GameMain.data.GetOrCreateFactory(planet);
            if (planetFactory?.enemySystem?.bases == null)
            {
                Feedback.Report("彻底摧毁基地：当前星球的工厂未加载。", Log);
                return;
            }

            List<int> baseIds = CollectGroundBaseIdsDescending(planetFactory.enemySystem.bases);
            if (baseIds.Count <= 0)
            {
                ClearDarkFogAssaultTips();
                return;
            }

            HashSet<int> baseIdSet = new HashSet<int>(baseIds);
            List<EnemyModelRef> removedModels = new List<EnemyModelRef>();
            ClearGroundUnitsAndFormations(planetFactory, baseIds, baseIdSet, removedModels, scanEnemyPoolFallback: true);
            ClearLocalDarkFogRenderResidue(planet, planetFactory, baseIds, removedModels);
            RefreshGroundDefenseSearch(planetFactory);
            ClearDarkFogAssaultTips();
        }

        // UI 按钮入口：消灭当前星球除基地核心以外的所有地面黑雾建筑，不影响地面单位和阵型。
        internal static void DestroyCurrentPlanetGroundBuildings()
        {
            if (GameMain.mainPlayer == null || !TryGetLocalFactory(out PlanetData planet, out PlanetFactory planetFactory))
            {
                return;
            }

            List<int> baseIds = CollectGroundBaseIdsDescending(planetFactory.enemySystem.bases);
            if (baseIds.Count <= 0)
            {
                return;
            }

            HashSet<int> baseIdSet = new HashSet<int>(baseIds);
            List<EnemyModelRef> removedModels = new List<EnemyModelRef>();
            ClearGroundNonCoreBuildings(planetFactory, baseIds, baseIdSet, removedModels);
            ClearLocalDarkFogBuildingRenderResidue(planet, planetFactory, removedModels);
            RefreshGroundDefenseSearch(planetFactory);
        }

        // 清理指定星球上的所有地面暗雾对象，并同步处理中继、废墟、渲染和提示残留。
        private static void ClearPlanetDarkFog(PlanetData planet)
        {
            LogInfo("planet.name: " + planet.name);
            LogInfo("astroId: " + planet.astroId);

            // 确保星球工厂存在；敌人系统和基地对象池是后续所有删除操作的入口。
            PlanetFactory planetFactory = GameMain.data.GetOrCreateFactory(planet);
            if (planetFactory?.enemySystem?.bases == null)
            {
                return;
            }

            ObjectPool<DFGBaseComponent> bases = planetFactory.enemySystem.bases;
            // 倒序收集 baseId，后续删除对象池元素时更不容易受到 cursor/索引变化影响。
            List<int> baseIds = CollectGroundBaseIdsDescending(bases);
            if (baseIds.Count <= 0)
            {
                // 没有基地也清一下袭击提示，避免 UI 保留旧红点。
                ClearDarkFogAssaultTips();
                Feedback.Report($"彻底摧毁基地：{planet.displayName ?? planet.name} 没有地面黑雾基地。", Log);
                return;
            }

            HashSet<int> baseIdSet = new HashSet<int>(baseIds);
            // 先杀单位，再清阵型、建筑、核心，最后解绑基地组件和渲染；这个顺序减少对象池悬挂引用。
            List<EnemyModelRef> removedModels = new List<EnemyModelRef>();
            ClearGroundUnitsAndFormations(planetFactory, baseIds, baseIdSet, removedModels, scanEnemyPoolFallback: true);
            ClearGroundNonCoreBuildings(planetFactory, baseIds, baseIdSet, removedModels);
            // 先处理中继站：停靠的中继站会通过 LeaveBase 被赶回巢穴，再摧毁基地核心。
            ReturnRelaysForGroundBases(planet, baseIdSet);
            ClearGroundBaseCores(planetFactory, baseIds, removedModels);
            UnlinkGroundBaseRuins(planetFactory, bases, baseIds);
            ClearLocalDarkFogRenderResidue(planet, planetFactory, baseIds, removedModels);
            RefreshGroundDefenseSearch(planetFactory);
            ClearDarkFogAssaultTips();
            Feedback.Report($"彻底摧毁基地：已摧毁 {baseIds.Count} 个地面黑雾基地；停靠的中继站已返回巢穴，基地坑已变为无主废墟（不会自动存档或放置地热）。", Log);
        }

        // 刷新炮塔搜索缓存；暗雾被删除后，防御系统需要重新计算可攻击目标配对。
        private static void RefreshGroundDefenseSearch(PlanetFactory planetFactory)
        {
            try
            {
                planetFactory?.defenseSystem?.RefreshTurretSearchPair();
            }
            catch (Exception ex)
            {
                LogInfo("error to refresh turret search pair: " + ex.Message);
            }
        }

        // 清理 UI 上的暗雾袭击红点/提示，避免敌人已被删除但提示还停留。
        private static void ClearDarkFogAssaultTips()
        {
            try
            {
                UIRoot.instance?.uiGame?.dfAssaultTip?.ClearAllSpots();
            }
            catch (Exception)
            {
                LogInfo("error to clear dark fog assault tips");
            }
        }

        // 日志包装，避免每个调用点都处理 Log 为空的情况。
        private static void LogInfo(string message)
        {
            Log?.LogInfo(message);
        }
    }
}
