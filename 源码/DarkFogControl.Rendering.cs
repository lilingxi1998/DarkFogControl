using System;
using System.Collections.Generic;

namespace DarkFogControl
{
    // 本地渲染：删除前记录模型，删除后按操作范围清理模型、车辆和阵型缓存。
    internal static partial class DarkFogControl
    {
        private static readonly HashSet<int> removedModelIdSet = new HashSet<int>();

        // 记录被删除敌人的 GPUI 模型引用；KillEnemyFinally 不总能立即清干净本地渲染缓存。
        private struct EnemyModelRef
        {
            public int ModelIndex;
            public int ModelId;
        }

        // 保存敌人的模型索引和模型 id，后续可以从本地 GPUI 渲染器中主动移除。
        private static void RememberEnemyModel(PlanetFactory planetFactory, int enemyId, List<EnemyModelRef> removedModels)
        {
            // 没有收集列表或敌人已经无效时不记录。
            if (removedModels == null || !IsLiveGroundEnemy(planetFactory, enemyId))
            {
                return;
            }

            ref EnemyData enemyData = ref planetFactory.enemyPool[enemyId];
            // modelId <= 0 表示没有本地模型或模型尚未创建。
            if (enemyData.modelId <= 0)
            {
                return;
            }

            // 记录值类型快照，避免后续 enemyData 被清空后丢失模型引用。
            removedModels.Add(new EnemyModelRef
            {
                ModelIndex = enemyData.modelIndex,
                ModelId = enemyData.modelId
            });
        }

        private static bool ShouldSkipLocalRender(PlanetData planet, PlanetFactory planetFactory)
        {
            return planet?.factoryModel == null || planetFactory == null || planet != GameMain.localPlanet || !planet.factoryLoaded;
        }

        // 清理当前本地星球的渲染残留；非本地或未加载星球只需要数据层删除。
        private static void ClearLocalDarkFogRenderResidue(
            PlanetData planet,
            PlanetFactory planetFactory,
            List<int> baseIds,
            List<EnemyModelRef> removedModels)
        {
            // 只有当前玩家所在且已加载的星球才存在需要立即清理的本地模型/渲染器。
            if (ShouldSkipLocalRender(planet, planetFactory))
            {
                return;
            }

            // 先移除具体敌人模型，再清理地面渲染器和阵型渲染器缓存。
            RemoveRememberedEnemyModels(planetFactory, removedModels);
            ClearLocalGroundRenderer(planet.factoryModel, planetFactory, baseIds);
            ClearLocalFormationRenderers(planet.factoryModel);
        }

        // 只清理被删除建筑的本地渲染残留，保留仍存在的单位、阵型和基地核心模型。
        private static void ClearLocalDarkFogBuildingRenderResidue(
            PlanetData planet,
            PlanetFactory planetFactory,
            List<EnemyModelRef> removedModels)
        {
            if (ShouldSkipLocalRender(planet, planetFactory))
            {
                return;
            }

            RemoveRememberedEnemyModels(planetFactory, removedModels);
            ClearLocalTruckRendererResidue(planet, planetFactory);
        }

        // 主动从 GPUI 移除已经删除的敌人模型，防止屏幕上短时间残留暗雾模型。
        private static void RemoveRememberedEnemyModels(PlanetFactory planetFactory, List<EnemyModelRef> removedModels)
        {
            // 只有当前激活工厂的模型需要手动移除；非激活工厂没有可见 GPUI 残留。
            if (removedModels == null || removedModels.Count <= 0 || GameMain.gpuiManager?.activeFactory != planetFactory)
            {
                return;
            }

            removedModelIdSet.Clear();
            foreach (EnemyModelRef modelRef in removedModels)
            {
                // 去重 modelId，避免同一个模型被重复 RemoveModel。
                if (modelRef.ModelId <= 0 || !removedModelIdSet.Add(modelRef.ModelId))
                {
                    continue;
                }

                try
                {
                    // GPUI 需要 modelIndex + modelId 才能定位并移除实例。
                    GameMain.gpuiManager.RemoveModel(modelRef.ModelIndex, modelRef.ModelId);
                }
                catch (Exception ex)
                {
                    LogInfo("error to remove remembered enemy model " + modelRef.ModelId + ": " + ex.Message);
                }
            }
        }

        // 清理地面暗雾渲染器中按基地索引缓存的 builder/truck 数据。
        private static void ClearLocalGroundRenderer(FactoryModel factoryModel, PlanetFactory planetFactory, List<int> baseIds)
        {
            EnemyDFGroundRenderer renderer = factoryModel.dfGroundRenderer;
            // 没有地面暗雾渲染器时不需要处理。
            if (renderer == null)
            {
                return;
            }

            try
            {
                // 确保渲染器引用当前 enemySystem，避免后续渲染 tick 使用旧引用。
                renderer.enemySystem = planetFactory.enemySystem;

                if (renderer.builderArr != null && baseIds != null)
                {
                    foreach (int baseId in baseIds)
                    {
                        // builderArr 按 baseId * 80 分段存储该基地 builder 渲染状态。
                        const int buildersPerBase = 80;
                        int start = baseId * buildersPerBase;
                        int end = Math.Min(start + buildersPerBase, renderer.builderArr.Length);
                        for (int i = start; i < end; i++)
                        {
                            // instId 清零能让渲染器不再尝试绘制已删除的建筑 builder。
                            renderer.builderArr[i].instId = 0;
                        }
                    }
                }

                // 运输车段和索引是临时渲染缓存，整体清零防止残留路径/车辆显示。
                ClearTruckBuffers(renderer);
            }
            catch (Exception ex)
            {
                LogInfo("error to clear local ground renderer residue: " + ex.Message);
            }
        }

        // 清理导轨/建筑相关的本地车辆渲染缓存；只清 truck 缓存，不影响其他建筑的 builder 缓存。
        private static void ClearLocalTruckRendererResidue(PlanetData planet, PlanetFactory planetFactory)
        {
            if (ShouldSkipLocalRender(planet, planetFactory))
            {
                return;
            }

            EnemyDFGroundRenderer renderer = planet.factoryModel.dfGroundRenderer;
            if (renderer == null)
            {
                return;
            }

            try
            {
                ClearTruckBuffers(renderer);
            }
            catch (Exception ex)
            {
                LogInfo("error to clear local truck renderer residue: " + ex.Message);
            }
        }

        // 清空所有阵型渲染器计数，避免已清除阵型仍在本地画出单位群。
        private static void ClearLocalFormationRenderers(FactoryModel factoryModel)
        {
            EnemyFormationRenderer[] renderers = factoryModel.dfFormRenderers;
            // 没有阵型渲染器时直接返回。
            if (renderers == null)
            {
                return;
            }

            foreach (EnemyFormationRenderer renderer in renderers)
            {
                // 某些槽位可能没有实例。
                if (renderer == null)
                {
                    continue;
                }

                // 清三个 cursor/计数，让渲染器下一帧认为没有单位、状态和组可画。
                renderer.unitCount = 0;
                renderer.stateCursor = 0;
                renderer.groupCursor = 0;
            }
        }

        private static void ClearTruckBuffers(EnemyDFGroundRenderer renderer)
        {
            if (renderer.truckSegments != null)
            {
                Array.Clear(renderer.truckSegments, 0, renderer.truckSegments.Length);
            }

            if (renderer.truckBuilderIndices != null)
            {
                Array.Clear(renderer.truckBuilderIndices, 0, renderer.truckBuilderIndices.Length);
            }
        }
    }
}
