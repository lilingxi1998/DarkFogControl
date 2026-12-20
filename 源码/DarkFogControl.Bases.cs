using System;
using System.Collections.Generic;

namespace DarkFogControl
{
    // 基地拆除：先处理中继，再由主流程删除核心，最后解除基地绑定。
    internal static partial class DarkFogControl
    {
        // 把正在服务被清理基地的太空中继站送回或重置，避免清掉地面基地后中继仍引用旧 baseId。
        private static void ReturnRelaysForGroundBases(PlanetData planet, HashSet<int> baseIds)
        {
            // 没有恒星、太空扇区或目标基地集合时没有可返回的中继。
            if (planet?.star == null || GameMain.spaceSector == null || baseIds == null || baseIds.Count <= 0)
            {
                return;
            }

            EnemyDFHiveSystem hive = GameMain.spaceSector.dfHives[planet.star.index];
            // 同一恒星可能有多个兄弟巢穴，全部扫描才能清掉所有相关中继。
            while (hive != null)
            {
                ReturnRelaysForGroundBases(hive, planet.astroId, baseIds);
                hive = hive.nextSibling;
            }
        }

        // 扫描单个巢穴的中继池，处理目标或搜索状态指向被清理星球/基地的中继。
        private static void ReturnRelaysForGroundBases(EnemyDFHiveSystem hive, int planetAstroId, HashSet<int> baseIds)
        {
            // 没有中继对象池时不能处理。
            if (hive?.relays?.buffer == null)
            {
                return;
            }

            // 倒序扫描中继池，避免状态变更后影响尚未检查的槽位。
            for (int i = hive.relays.cursor - 1; i > 0; i--)
            {
                DFRelayComponent relay = hive.relays.buffer[i];
                // 对象池 id 校验，跳过空槽或旧对象。
                if (relay == null || relay.id != i)
                {
                    continue;
                }

                // 中继可能已经锁定被清理的基地，也可能只是在这个星球搜索新落点。
                bool targetsClearedBase = relay.targetAstroId == planetAstroId && baseIds.Contains(relay.baseId);
                bool searchesPlanet = relay.searchAstroId == planetAstroId;
                if (!targetsClearedBase && !searchesPlanet)
                {
                    continue;
                }

                try
                {
                    if (searchesPlanet)
                    {
                        // 只是在搜索这个星球时，清掉搜索和信标状态即可。
                        ResetRelaySearch(relay);
                    }

                    if (targetsClearedBase && ReturnRelay(relay))
                    {
                        // 返回成功后增加中和计数，和原版 LeaveBase/被摧毁统计保持接近。
                        hive.relayNeutralizedCounter++;
                    }
                }
                catch (Exception ex)
                {
                    LogInfo("error to return relay " + relay.id + ": " + ex.Message);
                }
            }
        }

        // 让一个中继脱离被清理基地并返回巢穴；返回 true 表示确实执行了中和/返回动作。
        private static bool ReturnRelay(DFRelayComponent relay)
        {
            // stage == 2 表示中继已停靠在地面基地，使用原版 LeaveBase 让它按游戏规则离开。
            if (relay.stage == 2)
            {
                relay.LeaveBase();
                return true;
            }

            // direction < 0 通常表示已经在返回途中，只清搜索状态，不重复计入中和。
            if (relay.direction < 0)
            {
                ResetRelaySearch(relay);
                return false;
            }

            // 其他外派状态手动清空基地引用，并把 direction 设为返回方向。
            relay.ClearBaseReferences();
            relay.targetAstroId = 0;
            relay.targetLPos = UnityEngine.Vector3.zero;
            relay.targetYaw = 0f;
            // 清掉地面基地相关字段，避免下次 tick 继续访问已删除 baseId。
            relay.baseState = 0;
            relay.baseId = 0;
            relay.baseTicks = 0;
            relay.baseEvolve = default(EvolveData);
            relay.baseRespawnCD = 0;
            // direction = -1 表示回巢，速度和参数归零让后续状态机重新计算。
            relay.direction = -1;
            relay.param0 = 0f;
            // 载具和搜索/信标状态都要清掉，否则中继可能保留旧任务。
            relay.RemoveAllCarriers();
            ResetRelaySearch(relay);
            return true;
        }

        private static void ResetRelaySearch(DFRelayComponent relay)
        {
            relay.ResetSearchStates();
            relay.ResetTargetedMarker();
        }

        // 解绑并移除地面基地组件；在所有敌人和中继处理后执行，避免留下基地/废墟互相引用。
        private static void UnlinkGroundBaseRuins(PlanetFactory planetFactory, ObjectPool<DFGBaseComponent> bases, List<int> baseIds)
        {
            foreach (int baseId in baseIds)
            {
                DFGBaseComponent baseComponent = GetGroundBase(bases, baseId);
                if (baseComponent == null)
                {
                    continue;
                }

                try
                {
                    int enemyId = baseComponent.enemyId;
                    // 先清中继/巢穴引用，避免 RemoveEnemyWithComponents 过程中仍试图通过基地找回中继。
                    baseComponent.relayId = 0;
                    baseComponent.relayEnemyId = 0;
                    baseComponent.hiveAstroId = 0;

                    // 如果核心敌人仍存在，使用工厂 API 移除它和相关组件；否则只移除基地组件本身。
                    if (IsLiveGroundEnemy(planetFactory, enemyId))
                    {
                        planetFactory.RemoveEnemyWithComponents(enemyId);
                    }
                    else
                    {
                        RemoveGroundBaseComponentOnly(planetFactory, baseId);
                    }
                }
                catch (Exception ex)
                {
                    LogInfo("error to unlink DFGBaseComponent " + baseId + ": " + ex.Message);
                }
            }
        }

        // 只移除 DFGBaseComponent 和平台状态区域；用于核心敌人已经不存在的情况。
        private static void RemoveGroundBaseComponentOnly(PlanetFactory planetFactory, int baseId)
        {
            // 没有 enemySystem 或 baseId 无效时没有可移除组件。
            if (planetFactory?.enemySystem == null || baseId <= 0)
            {
                return;
            }

            // 平台系统里用 baseId 编码状态区域，不移除会留下暗雾基地占地区域。
            if (planetFactory.platformSystem != null)
            {
                planetFactory.platformSystem.RemoveStateArea((uint)(0x1000000uL | (ulong)baseId));
            }

            // 移除敌人系统中的地面基地组件，让 bases 对象池不再保留该基地。
            planetFactory.enemySystem.RemoveDFGBaseComponent(baseId);
        }
    }
}
