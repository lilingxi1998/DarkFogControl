using System.Collections.Generic;
using BepInEx.Logging;
using HarmonyLib;

namespace DarkFogControl
{
    // 地热废墟建造模式：进入原版地热电站连续建造状态，只由本模式内部放宽地热资源条件；
    // 地基条件不在此处理，仍按游戏原有检测。
    [HarmonyPatch]
    internal static partial class GeothermalRuinBuildMode
    {
        private const string PatchGuid = "lilingxi1998.plugin.DarkFogControl.GeothermalRuinBuildMode";
        private const int MaxRuinLifeTime = -31;

        private static readonly List<PendingRuin> pendingRuins = new List<PendingRuin>();

        // 记录本次预建新建的废墟，供后置补丁按预建结果回收。
        private struct PendingRuin
        {
            public BuildPreview Preview;
            public int RuinId;
        }

        private static Harmony harmony;
        private static ManualLogSource Log;
        private static int geothermalItemId;
        private static bool modeActive;

        internal static bool IsActive => modeActive;

        internal static void Init(ManualLogSource log)
        {
            Log = log;

            if (harmony != null)
            {
                return;
            }

            harmony = Harmony.CreateAndPatchAll(typeof(GeothermalRuinBuildMode), PatchGuid);
        }

        internal static void Uninit()
        {
            EndMode("plugin unload");

            if (harmony != null)
            {
                harmony.UnpatchSelf();
                harmony = null;
            }

            Log = null;
        }

        // 按钮入口：直接切换手持物品到地热电站，由原版建造控制器自动进入建造模式。
        internal static void StartBuildMode()
        {
            Player player = GameMain.mainPlayer;
            if (player == null || GameMain.localPlanet == null)
            {
                Log?.LogWarning("Geothermal ruin build mode: no player or planet.");
                return;
            }

            ItemProto item = FindGeothermalPowerItem();
            if (item == null)
            {
                Log?.LogWarning("Geothermal ruin build mode: geothermal power item not found.");
                return;
            }

            geothermalItemId = item.ID;
            modeActive = true;
            pendingRuins.Clear();

            PlayerAction_Build actionBuild = player.controller?.actionBuild;
            if (actionBuild != null)
            {
                actionBuild.reformTool.reformMode = 0;
                actionBuild.blueprintMode = EBlueprintMode.None;
            }

            player.SetHandItems(item.ID, 0);
            Log?.LogInfo("Geothermal ruin build mode started, itemId=" + item.ID);
        }

        private static void EndMode(string reason)
        {
            if (!modeActive)
            {
                return;
            }

            modeActive = false;
            pendingRuins.Clear();
            Log?.LogInfo("Geothermal ruin build mode ended: " + reason);
        }

        private static bool IsModeActive(BuildTool_Click tool)
        {
            if (!modeActive || tool == null)
            {
                return false;
            }

            if (GameMain.mainPlayer == null)
            {
                EndMode("no player");
                return false;
            }

            if (tool.handItem == null || tool.handItem.ID != geothermalItemId)
            {
                EndMode("build item changed");
                return false;
            }

            return true;
        }

        private static ItemProto FindGeothermalPowerItem()
        {
            if (LDB.items?.dataArray == null)
            {
                return null;
            }

            ItemProto[] items = LDB.items.dataArray;
            for (int i = 0; i < items.Length; i++)
            {
                ItemProto item = items[i];
                if (item?.prefabDesc == null || !item.CanBuild || !item.IsEntity)
                {
                    continue;
                }

                if (item.prefabDesc.isPowerGen && item.prefabDesc.geothermal)
                {
                    return item;
                }
            }

            return null;
        }

        // 建造工具真正关闭时退出模式；非激活状态的 _Close 不能误退出模式。
        [HarmonyPatch(typeof(BuildTool), "_Close")]
        [HarmonyPrefix]
        private static void BuildToolClosePrefix(BuildTool __instance)
        {
            if (modeActive && __instance is BuildTool_Click && __instance.active)
            {
                EndMode("build tool closed");
            }
        }

        // 地热废墟模式内部只清除地热资源条件；地基、物品不足、碰撞、间距等原版检查保持不变。
        [HarmonyPatch(typeof(BuildTool_Click), "CheckBuildConditions")]
        [HarmonyPostfix]
        private static void CheckBuildConditionsPostfix(BuildTool_Click __instance, ref bool __result)
        {
            if (!IsModeActive(__instance))
            {
                return;
            }

            List<BuildPreview> previews = __instance.buildPreviews;
            if (previews == null || previews.Count <= 0)
            {
                return;
            }

            PlanetFactory factory = __instance.factory;
            bool allowed = true;
            for (int i = 0; i < previews.Count; i++)
            {
                BuildPreview preview = previews[i];
                if (preview == null)
                {
                    continue;
                }

                if (preview.desc != null && preview.desc.geothermal)
                {
                    bool cleared = preview.condition == EBuildCondition.NeedGeothermalResource;
                    if (cleared)
                    {
                        preview.condition = EBuildCondition.Ok;
                        ClearRuinParameter(preview);
                    }

                    if (preview.condition == EBuildCondition.Ok
                        && (cleared || !HasValidRuinParameter(factory, preview)))
                    {
                        RefreshRuinBinding(__instance, preview);
                    }
                }

                if (IsBlocking(preview))
                {
                    allowed = false;
                }
            }

            __result = allowed;
            RefreshCursor(__instance, allowed);
        }

        // 创建预建前，为没有有效绑定且不覆盖现有对象的地热预览创建满级无主废墟。
        [HarmonyPatch(typeof(BuildTool_Click), "CreatePrebuilds")]
        [HarmonyPrefix]
        private static void CreatePrebuildsPrefix(BuildTool_Click __instance)
        {
            if (!IsModeActive(__instance))
            {
                return;
            }

            pendingRuins.Clear();
            List<BuildPreview> previews = __instance.buildPreviews;
            PlanetFactory factory = __instance.factory;
            if (previews == null || factory == null)
            {
                return;
            }

            for (int i = 0; i < previews.Count; i++)
            {
                BuildPreview preview = previews[i];
                if (preview == null
                    || preview.desc == null
                    || !preview.desc.geothermal
                    || preview.condition != EBuildCondition.Ok
                    || preview.coverObjId != 0
                    || HasValidRuinParameter(factory, preview))
                {
                    continue;
                }

                RuinData ruin = new RuinData
                {
                    modelIndex = BasePit.ModelIndex,
                    lifeTime = MaxRuinLifeTime,
                    pos = preview.lpos,
                    rot = preview.lrot
                };

                int ruinId = factory.AddRuinDataWithComponent(ruin);
                if (ruinId <= 0)
                {
                    continue;
                }

                SetRuinParameter(preview, ruinId);
                pendingRuins.Add(new PendingRuin
                {
                    Preview = preview,
                    RuinId = ruinId
                });
            }
        }

        // 如果预建没有成功生成，删除刚创建的新废墟，避免留下孤立废墟。
        [HarmonyPatch(typeof(BuildTool_Click), "CreatePrebuilds")]
        [HarmonyPostfix]
        private static void CreatePrebuildsPostfix(BuildTool_Click __instance)
        {
            if (pendingRuins.Count <= 0)
            {
                return;
            }

            PlanetFactory factory = __instance?.factory;
            for (int i = 0; i < pendingRuins.Count; i++)
            {
                PendingRuin pending = pendingRuins[i];
                if (pending.RuinId <= 0 || pending.Preview == null)
                {
                    continue;
                }

                if (pending.Preview.objId >= 0 && factory?.ruinPool != null)
                {
                    factory.RemoveRuinWithComponet(pending.RuinId);
                }
            }

            pendingRuins.Clear();
        }

        private static bool IsBlocking(BuildPreview preview)
        {
            return preview.condition != EBuildCondition.Ok && preview.condition != EBuildCondition.NeedConn;
        }

        // 建造受阻时显示首个阻塞条件；NeedConn 与上面的预览判定保持一致。
        private static void RefreshCursor(BuildTool_Click tool, bool allowed)
        {
            if (tool.actionBuild?.model == null)
            {
                return;
            }

            if (allowed)
            {
                tool.actionBuild.model.cursorState = 0;
                tool.actionBuild.model.cursorText = BuildPreview.GetConditionText(EBuildCondition.Ok);
                return;
            }

            List<BuildPreview> previews = tool.buildPreviews;
            if (previews == null)
            {
                return;
            }

            for (int i = 0; i < previews.Count; i++)
            {
                BuildPreview preview = previews[i];
                if (preview == null || !IsBlocking(preview))
                {
                    continue;
                }

                tool.actionBuild.model.cursorState = -1;
                tool.actionBuild.model.cursorText = preview.conditionText;
                return;
            }
        }
    }
}
