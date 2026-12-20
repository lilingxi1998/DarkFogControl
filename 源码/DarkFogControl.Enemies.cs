using System;
using System.Collections.Generic;

namespace DarkFogControl
{
    // 地面敌人：倒序收集、有效性校验、删除、阵型处理和延迟变更。
    internal static partial class DarkFogControl
    {
        // 批量清理时复用收集缓冲区，避免反复分配 List/HashSet。
        private static readonly List<int> groundUnitEnemyIds = new List<int>();
        private static readonly HashSet<int> groundUnitSeenEnemyIds = new HashSet<int>();
        private static readonly List<int> groundNonCoreEnemyIds = new List<int>();
        private static readonly HashSet<int> groundNonCoreSeenEnemyIds = new HashSet<int>();

        // 倒序收集当前工厂中所有有效地面基地 id。
        private static List<int> CollectGroundBaseIdsDescending(ObjectPool<DFGBaseComponent> bases)
        {
            List<int> baseIds = new List<int>();
            CollectGroundBaseIdsDescending(bases, baseIds);
            return baseIds;
        }

        private static void CollectGroundBaseIdsDescending(ObjectPool<DFGBaseComponent> bases, List<int> baseIds)
        {
            baseIds.Clear();
            // 没有对象池时返回空列表，让调用方按“无基地”处理。
            if (bases?.buffer == null)
            {
                return;
            }

            // DFGBaseComponent 对象池从 1 开始，id 必须匹配索引才是有效槽位。
            for (int i = bases.cursor - 1; i > 0; i--)
            {
                DFGBaseComponent baseComponent = bases.buffer[i];
                if (baseComponent != null && baseComponent.id == i)
                {
                    baseIds.Add(i);
                }
            }
        }

        // 手动清理始终扫描敌人池，自动清理按基地间隔兜底。两者都在删除单位后清阵型。
        private static void ClearGroundUnitsAndFormations(
            PlanetFactory planetFactory,
            List<int> baseIds,
            HashSet<int> baseIdSet,
            List<EnemyModelRef> removedModels,
            bool scanEnemyPoolFallback)
        {
            // 收集阶段和删除阶段分开，避免遍历对象池时同时删除造成索引状态变化。
            CollectGroundUnitEnemyIdsDescending(
                planetFactory,
                baseIdSet,
                groundUnitEnemyIds,
                groundUnitSeenEnemyIds,
                scanEnemyPoolFallback);
            foreach (int enemyId in groundUnitEnemyIds)
            {
                KillGroundEnemyFinally(planetFactory, enemyId, "unit", removedModels);
            }

            ClearGroundBaseFormations(planetFactory, baseIds);
        }

        // 清理目标基地的非核心建筑；多轮执行是为了处理删除后才暴露出的构建器/依赖状态。
        private static void ClearGroundNonCoreBuildings(
            PlanetFactory planetFactory,
            List<int> baseIds,
            HashSet<int> baseIdSet,
            List<EnemyModelRef> removedModels)
        {
            const int maxPasses = 8;
            // 某些暗雾建筑删除会延迟更新 enemySystem，所以用多轮加 deferred change 逐步清干净。
            for (int pass = 0; pass < maxPasses; pass++)
            {
                int killedCount = 0;
                CollectGroundNonCoreBuildingEnemyIdsDescending(
                    planetFactory,
                    baseIds,
                    baseIdSet,
                    groundNonCoreEnemyIds,
                    groundNonCoreSeenEnemyIds);
                foreach (int enemyId in groundNonCoreEnemyIds)
                {
                    if (KillGroundEnemyFinally(planetFactory, enemyId, "building", removedModels))
                    {
                        killedCount++;
                    }
                }

                // 执行游戏自己的延迟敌人变更队列，让对象池状态在下一轮收集前稳定下来。
                ExecuteDeferredGroundEnemyChanges(planetFactory);
                if (killedCount == 0)
                {
                    // 本轮没有成功删除建筑，不再重试。
                    return;
                }
            }
        }

        // 清理每个地面基地的核心敌人；核心最后删，避免先删核心导致建筑/阵型引用异常。
        private static void ClearGroundBaseCores(PlanetFactory planetFactory, List<int> baseIds, List<EnemyModelRef> removedModels)
        {
            foreach (int baseId in baseIds)
            {
                DFGBaseComponent baseComponent = GetGroundBase(planetFactory, baseId);
                int enemyId = baseComponent?.enemyId ?? 0;
                // 只有确认 enemyId 是该基地核心才调用 KillEnemyFinally。
                if (IsGroundCoreEnemy(planetFactory, enemyId, baseId))
                {
                    KillGroundEnemyFinally(planetFactory, enemyId, "core", removedModels);
                }
            }
        }

        // 收集目标基地的地面移动单位 enemyId，并补充 enemyPool 中可能未在 units 池里登记的动态敌人。
        private static void CollectGroundUnitEnemyIdsDescending(
            PlanetFactory planetFactory,
            HashSet<int> baseIds,
            List<int> enemyIds,
            HashSet<int> seenEnemyIds,
            bool scanEnemyPoolFallback)
        {
            enemyIds.Clear();
            seenEnemyIds.Clear();
            DataPool<EnemyUnitComponent> units = planetFactory?.enemySystem?.units;
            if (planetFactory?.enemyPool == null || baseIds == null || baseIds.Count <= 0)
            {
                return;
            }

            // 优先从 EnemyUnitComponent 池收集，因为它明确记录单位所属 baseId。
            if (units?.buffer != null)
            {
                for (int i = units.cursor - 1; i > 0; i--)
                {
                    ref EnemyUnitComponent unit = ref units.buffer[i];
                    // id 匹配说明单位槽有效；再确认 enemyData 仍是该基地的动态地面单位。
                    if (unit.id == i && baseIds.Contains(unit.baseId) && IsGroundUnitEnemy(planetFactory, unit.enemyId, unit.baseId))
                    {
                        enemyIds.Add(unit.enemyId);
                        seenEnemyIds.Add(unit.enemyId);
                    }
                }
            }

            if (!scanEnemyPoolFallback)
            {
                return;
            }

            // 再从 enemyPool 兜底收集动态地面敌人，覆盖 units 池缺登记或状态不同步的情况。
            for (int i = planetFactory.enemyCursor - 1; i > 0; i--)
            {
                ref EnemyData enemyData = ref planetFactory.enemyPool[i];
                if (enemyData.id == i && enemyData.dynamic && !enemyData.isSpace && baseIds.Contains(enemyData.owner) && seenEnemyIds.Add(i))
                {
                    enemyIds.Add(i);
                }
            }
        }

        // 收集全部目标基地的非核心建筑 enemyId，并补充 enemyPool 中未被 pbuilders 覆盖的建筑。
        private static void CollectGroundNonCoreBuildingEnemyIdsDescending(
            PlanetFactory planetFactory,
            List<int> baseIds,
            HashSet<int> baseIdSet,
            List<int> enemyIds,
            HashSet<int> seenEnemyIds)
        {
            enemyIds.Clear();
            seenEnemyIds.Clear();
            // 没有 enemyPool、基地列表或目标集合时没有可收集对象。
            if (planetFactory?.enemyPool == null || baseIds == null || baseIdSet == null || baseIdSet.Count <= 0)
            {
                return;
            }

            // pbuilders 里记录各基地的建筑槽；每个基地从高索引倒序遍历。
            foreach (int baseId in baseIds)
            {
                DFGBaseComponent baseComponent = GetGroundBase(planetFactory, baseId);
                GrowthPattern_DFGround.Builder[] pbuilders = baseComponent?.pbuilders;
                if (pbuilders == null)
                {
                    continue;
                }

                for (int i = pbuilders.Length - 1; i > 1; i--)
                {
                    int enemyId = pbuilders[i].instId;
                    if (IsGroundNonCoreBuildingEnemy(planetFactory, enemyId, baseId) && seenEnemyIds.Add(enemyId))
                    {
                        enemyIds.Add(enemyId);
                    }
                }
            }

            // 兜底扫描一遍 enemyPool 中的静态地面敌人；dfGBaseId != owner 排除基地核心。
            for (int i = planetFactory.enemyCursor - 1; i > 0; i--)
            {
                ref EnemyData enemyData = ref planetFactory.enemyPool[i];
                if (enemyData.id == i
                    && !enemyData.dynamic
                    && !enemyData.isSpace
                    && baseIdSet.Contains(enemyData.owner)
                    && enemyData.dfGBaseId != enemyData.owner
                    && seenEnemyIds.Add(i))
                {
                    enemyIds.Add(i);
                }
            }
        }

        // 判断 enemyId 是否是指定基地的动态地面单位。
        private static bool IsGroundUnitEnemy(PlanetFactory planetFactory, int enemyId, int baseId)
        {
            // 先做通用有效性检查，避免 ref 访问 enemyPool 越界或读到已释放槽位。
            if (!IsLiveGroundEnemy(planetFactory, enemyId))
            {
                return false;
            }

            ref EnemyData enemyData = ref planetFactory.enemyPool[enemyId];
            // dynamic 表示移动单位，owner 对应所属地面基地。
            return enemyData.dynamic && enemyData.owner == baseId;
        }

        // 判断 enemyId 是否是指定基地的非核心静态建筑。
        private static bool IsGroundNonCoreBuildingEnemy(PlanetFactory planetFactory, int enemyId, int baseId)
        {
            if (!IsLiveGroundEnemy(planetFactory, enemyId))
            {
                return false;
            }

            ref EnemyData enemyData = ref planetFactory.enemyPool[enemyId];
            // 非动态是建筑；dfGBaseId == baseId 的是基地核心，所以这里排除核心。
            return !enemyData.dynamic && enemyData.owner == baseId && enemyData.dfGBaseId != baseId;
        }

        // 判断 enemyId 是否是指定基地的核心建筑。
        private static bool IsGroundCoreEnemy(PlanetFactory planetFactory, int enemyId, int baseId)
        {
            if (!IsLiveGroundEnemy(planetFactory, enemyId))
            {
                return false;
            }

            ref EnemyData enemyData = ref planetFactory.enemyPool[enemyId];
            // 核心是静态敌人，并用 dfGBaseId 绑定回自己的基地 id。
            return !enemyData.dynamic && enemyData.dfGBaseId == baseId;
        }

        // 调用游戏最终删除敌人的 API，并记录模型信息供本地渲染残留清理。
        private static bool KillGroundEnemyFinally(PlanetFactory planetFactory, int enemyId, string kind, List<EnemyModelRef> removedModels)
        {
            // 删除前再次确认敌人仍然有效，因为前一轮删除可能已经清掉同一个 id。
            if (!IsLiveGroundEnemy(planetFactory, enemyId))
            {
                return false;
            }

            try
            {
                // KillEnemyFinally 后 enemyData 可能清空，所以先记住 GPUI 模型 id。
                RememberEnemyModel(planetFactory, enemyId, removedModels);
                // 使用 CombatStat.empty 表示不是由真实战斗造成的击杀，只要求游戏执行最终移除流程。
                planetFactory.KillEnemyFinally(enemyId, ref CombatStat.empty);
                return true;
            }
            catch (Exception ex)
            {
                // 单个敌人删除失败不应该中断整个清理按钮，记录日志后继续处理其他对象。
                LogInfo("error to kill ground " + kind + " " + enemyId + ": " + ex.Message);
                return false;
            }
        }

        // 通用地面敌人有效性检查，保护所有 enemyPool ref 访问。
        private static bool IsLiveGroundEnemy(PlanetFactory planetFactory, int enemyId)
        {
            return planetFactory?.enemyPool != null
                && enemyId > 0
                && enemyId < planetFactory.enemyCursor
                && enemyId < planetFactory.enemyPool.Length
                && planetFactory.enemyPool[enemyId].id == enemyId
                && !planetFactory.enemyPool[enemyId].isSpace;
        }

        // 清空目标基地的阵型对象；阵型里可能还持有已经被删除的单位引用。
        private static void ClearGroundBaseFormations(PlanetFactory planetFactory, List<int> baseIds)
        {
            foreach (int baseId in baseIds)
            {
                DFGBaseComponent baseComponent = GetGroundBase(planetFactory, baseId);
                // 基地或阵型数组不存在时跳过。
                if (baseComponent == null || baseComponent.forms == null)
                {
                    continue;
                }

                // 倒序清理阵型，和其他对象池删除顺序保持一致。
                for (int i = baseComponent.forms.Length - 1; i >= 0; i--)
                {
                    EnemyFormation formation = baseComponent.forms[i];
                    // 空阵型无需处理。
                    if (formation == null || formation.unitCount <= 0)
                    {
                        continue;
                    }

                    try
                    {
                        // Clear 会重置阵型内部单位列表，避免后续 AI/渲染访问已删除单位。
                        formation.Clear();
                    }
                    catch (Exception ex)
                    {
                        LogInfo("error to clear form " + i + " for base " + baseId + ": " + ex.Message);
                    }
                }
            }
        }

        // 按 id 从基地对象池取有效 DFGBaseComponent。
        private static DFGBaseComponent GetGroundBase(PlanetFactory planetFactory, int baseId)
        {
            ObjectPool<DFGBaseComponent> bases = planetFactory?.enemySystem?.bases;
            return GetGroundBase(bases, baseId);
        }

        private static DFGBaseComponent GetGroundBase(ObjectPool<DFGBaseComponent> bases, int baseId)
        {
            // 对象池范围检查，避免 baseId 越界。
            if (baseId <= 0 || bases?.buffer == null || baseId >= bases.cursor)
            {
                return null;
            }

            DFGBaseComponent baseComponent = bases.buffer[baseId];
            // id 必须和索引匹配才算当前有效组件。
            return baseComponent != null && baseComponent.id == baseId ? baseComponent : null;
        }

        // 执行敌人系统延迟变更队列，让前面 KillEnemyFinally 排入的修改落地。
        private static void ExecuteDeferredGroundEnemyChanges(PlanetFactory planetFactory)
        {
            try
            {
                planetFactory?.enemySystem?.ExecuteDeferredEnemyChange();
            }
            catch (Exception ex)
            {
                LogInfo("error to execute deferred ground enemy changes: " + ex.Message);
            }
        }
    }
}
