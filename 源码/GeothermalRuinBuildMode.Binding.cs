using UnityEngine;

namespace DarkFogControl
{
    // 预览的基地坑绑定与占用查询。工具生命周期和 Harmony 入口在主文件。
    internal static partial class GeothermalRuinBuildMode
    {
        private const float RuinSearchRadius = 10f;

        private static readonly int[] ruinSearchIds = new int[2048];

        // 原版条件检查结束后，尝试为缺少有效绑定的预览吸附附近的基地坑。
        private static void RefreshRuinBinding(BuildTool_Click tool, BuildPreview preview)
        {
            PlanetFactory factory = tool.factory;
            PlanetData planet = tool.planet ?? factory?.planet;
            if (factory?.ruinPool == null || planet == null)
            {
                return;
            }

            PlayerAction_Build actionBuild = GameMain.mainPlayer?.controller?.actionBuild;
            NearColliderLogic near = actionBuild?.nearcdLogic;
            if (near == null)
            {
                return;
            }

            // 当前原版查询会先清空结果数组；这里只读取返回数量以内的槽位。
            int count = near.GetRuinsInAreaNonAlloc(preview.lpos, RuinSearchRadius, ruinSearchIds);
            for (int i = 0; i < count; i++)
            {
                int ruinId = ruinSearchIds[i];
                if (!BasePit.TryGet(factory, ruinId, out RuinData ruin))
                {
                    continue;
                }

                // 原版遇到第一处 406 废墟就停止查找；如果被占用或基地不可移除，则显示碰撞错误。
                if (IsRuinOccupied(factory, ruinId) || GetBaseRemovalState(factory, ruinId) != 0)
                {
                    preview.condition = EBuildCondition.Collide;
                    return;
                }

                Vector3 snapPos = planet.aux != null ? planet.aux.Snap(ruin.pos, onTerrain: true) : ruin.pos;
                Quaternion snapRot = Maths.SphericalRotation(snapPos, tool.yaw);
                preview.lpos = preview.lpos2 = snapPos;
                preview.lrot = preview.lrot2 = snapRot;
                SetRuinParameter(preview, ruinId);
                return;
            }
        }

        // 预览的首个参数保存基地坑 ID；槽位有效性与占用状态分开检查。
        private static bool HasValidRuinParameter(PlanetFactory factory, BuildPreview preview)
        {
            if (factory?.ruinPool == null
                || preview == null
                || preview.paramCount <= 0
                || preview.parameters == null
                || preview.parameters.Length <= 0)
            {
                return false;
            }

            return BasePit.TryGet(factory, preview.parameters[0], out _);
        }

        private static void SetRuinParameter(BuildPreview preview, int ruinId)
        {
            if (preview.parameters == null || preview.parameters.Length <= 0)
            {
                preview.parameters = new int[1];
            }

            preview.paramCount = 1;
            preview.parameters[0] = ruinId;
        }

        private static void ClearRuinParameter(BuildPreview preview)
        {
            preview.paramCount = 0;

            if (preview.parameters != null && preview.parameters.Length > 0)
            {
                preview.parameters[0] = 0;
            }
        }

        // 吸附时先查已建地热站，再按预建模型检查同一废墟是否已被占用。
        private static bool IsRuinOccupied(PlanetFactory factory, int ruinId)
        {
            if (factory?.powerSystem != null)
            {
                PowerGeneratorComponent[] genPool = factory.powerSystem.genPool;
                int genCursor = factory.powerSystem.genCursor;
                for (int i = 1; i < genCursor; i++)
                {
                    ref PowerGeneratorComponent gen = ref genPool[i];
                    if (gen.id == i && gen.geothermal && gen.baseRuinId == ruinId)
                    {
                        return true;
                    }
                }
            }

            if (factory?.prebuildPool != null)
            {
                PrebuildData[] prebuildPool = factory.prebuildPool;
                int prebuildCursor = factory.prebuildCursor;
                for (int i = 1; i < prebuildCursor; i++)
                {
                    ref PrebuildData prebuild = ref prebuildPool[i];
                    if (prebuild.id != i
                        || prebuild.paramCount <= 0
                        || prebuild.parameters == null
                        || prebuild.parameters.Length <= 0)
                    {
                        continue;
                    }

                    if (prebuild.parameters[0] != ruinId)
                    {
                        continue;
                    }

                    if (prebuild.modelIndex >= 0
                        && prebuild.modelIndex < PlanetFactory.PrefabDescByModelIndex.Length
                        && PlanetFactory.PrefabDescByModelIndex[prebuild.modelIndex].geothermal)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static int GetBaseRemovalState(PlanetFactory factory, int ruinId)
        {
            ObjectPool<DFGBaseComponent> bases = factory?.enemySystem?.bases;
            if (bases?.buffer == null)
            {
                return 0;
            }

            int state = 0;
            for (int i = 1; i < bases.cursor; i++)
            {
                DFGBaseComponent baseComponent = bases.buffer[i];
                if (baseComponent != null && baseComponent.id == i && baseComponent.ruinId == ruinId)
                {
                    state = factory.enemySystem.CheckBaseCanRemoved(baseComponent.id);
                }
            }

            return state;
        }
    }
}
