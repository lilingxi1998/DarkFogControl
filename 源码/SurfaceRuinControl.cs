using System;
using System.Collections.Generic;
using BepInEx.Logging;

namespace DarkFogControl
{
    // 地表废墟控制器：清理无主暗雾基地坑废墟。
    internal static class SurfaceRuinControl
    {
        // DarkFogControlPlugin 注入日志；这里是按钮型模块，不需要单独 Init。
        internal static ManualLogSource Log;

        // UI 按钮入口：清理当前星球上没有基地组件和地热占用的无主基地坑废墟。
        internal static void DeleteOwnerlessRuinsOnCurrentPlanet()
        {
            PlanetData planet = GameMain.localPlanet;
            if (planet == null)
            {
                Feedback.Report("删除无主废墟：当前没有可用星球。", Log);
                return;
            }

            PlanetFactory factory = planet.factory;
            if (factory == null || factory.ruinPool == null)
            {
                Feedback.Report($"删除无主废墟：星球 {planet.displayName ?? planet.name} 的工厂未加载。", Log);
                return;
            }

            if (!TryCollectGeothermalRuinIds(factory, out HashSet<int> geothermalRuinIds))
            {
                return;
            }

            HashSet<int> boundBaseRuinIds = CollectBoundBaseRuinIds(factory);

            int deleted = 0;
            int skippedNotPit = 0;
            int skippedBase = 0;
            int skippedGeothermal = 0;

            RuinData[] ruinPool = factory.ruinPool;
            int ruinCursor = factory.ruinCursor;

            // 倒序删除，避免移除废墟后影响尚未检查的槽位。
            for (int i = ruinCursor - 1; i > 0; i--)
            {
                if (ruinPool[i].id != i)
                {
                    continue;
                }

                if (ruinPool[i].modelIndex != BasePit.ModelIndex)
                {
                    skippedNotPit++;
                    continue;
                }

                // 同时绑定地热和基地时，只计入地热跳过数。
                if (geothermalRuinIds.Contains(i))
                {
                    skippedGeothermal++;
                    continue;
                }

                if (boundBaseRuinIds.Contains(i))
                {
                    skippedBase++;
                    continue;
                }

                try
                {
                    factory.RemoveRuinWithComponet(i);
                    deleted++;
                }
                catch (Exception ex)
                {
                    Log?.LogWarning($"Failed to remove ruin {i}: {ex.Message}");
                }
            }

            Feedback.Report($"删除无主废墟：已在 {planet.displayName ?? planet.name} 删除 {deleted} 个无主废墟（跳过 {skippedBase} 个仍有基地、{skippedGeothermal} 个有地热、{skippedNotPit} 个非基地坑）。", Log);
        }

        // 收集所有已被地热站或地热预建占用的基地坑废墟 id。
        private static bool TryCollectGeothermalRuinIds(PlanetFactory factory, out HashSet<int> ruinIds)
        {
            ruinIds = new HashSet<int>();

            // 已完成建筑的地热组件会记录 baseRuinId，可直接检查电力发电机池。
            if (factory.powerSystem != null)
            {
                PowerGeneratorComponent[] genPool = factory.powerSystem.genPool;
                int genCursor = factory.powerSystem.genCursor;
                for (int i = 1; i < genCursor; i++)
                {
                    ref PowerGeneratorComponent gen = ref genPool[i];
                    if (gen.id == i && gen.geothermal && gen.baseRuinId > 0)
                    {
                        ruinIds.Add(gen.baseRuinId);
                    }
                }
            }

            // 清理时按物品原型识别地热预建，首个参数记录其绑定的废墟 ID。
            PrebuildData[] prebuildPool = factory.prebuildPool;
            if (prebuildPool == null)
            {
                return true;
            }

            int prebuildCursor = factory.prebuildCursor;
            for (int i = 1; i < prebuildCursor; i++)
            {
                ref PrebuildData prebuild = ref prebuildPool[i];
                if (prebuild.id != i || prebuild.paramCount <= 0)
                {
                    continue;
                }

                // 占用清单不完整时不能继续删除，否则可能误删已绑定的基地坑。
                int[] parameters = prebuild.parameters;
                if (parameters == null || parameters.Length == 0)
                {
                    Feedback.Report($"删除无主废墟：预建 {i} 的参数缺失，无法确认占用情况，已中止，未删除任何废墟。", Log);
                    return false;
                }

                int ruinId = parameters[0];
                if (ruinId <= 0)
                {
                    continue;
                }

                ItemProto item = LDB.items?.Select(prebuild.protoId);
                if (item?.prefabDesc != null && item.prefabDesc.geothermal)
                {
                    ruinIds.Add(ruinId);
                }
            }

            return true;
        }

        // 收集仍绑定地面暗雾基地的废墟 id，活跃基地坑不能被清理。
        // 停靠中继站（stage == 2）的基地也有基地组件；只要其 ruinId 仍存在，就会在这里被跳过。
        private static HashSet<int> CollectBoundBaseRuinIds(PlanetFactory factory)
        {
            HashSet<int> ruinIds = new HashSet<int>();
            ObjectPool<DFGBaseComponent> bases = factory?.enemySystem?.bases;
            if (bases?.buffer == null)
            {
                return ruinIds;
            }

            for (int i = 1; i < bases.cursor; i++)
            {
                DFGBaseComponent baseComponent = bases.buffer[i];
                if (baseComponent != null && baseComponent.id == i && baseComponent.ruinId > 0)
                {
                    ruinIds.Add(baseComponent.ruinId);
                }
            }

            return ruinIds;
        }
    }
}
