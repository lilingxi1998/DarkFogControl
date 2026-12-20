using System;
using System.Collections.Generic;
using BepInEx.Logging;
using HarmonyLib;

namespace DarkFogControl
{
    // 黑雾召唤控制器：为当前星系所有处于召唤状态的信标各创建并发射一个中继站。
    [HarmonyPatch]
    internal static class DarkFogSummonControl
    {
        private const string PatchGuid = "lilingxi1998.plugin.DarkFogControl.DarkFogSummon";
        private const int RelayEnemyProtoId = 8116;
        private const int HiveAstroIdOffset = 1000000;
        private const string NoAliveHiveMessage = "本星系没有黑雾巢穴，无法发射中继站";

        private struct PendingSummon
        {
            public PlanetFactory Factory;
            public int MarkerId;
        }

        private static readonly Queue<PendingSummon> pendingSummons = new Queue<PendingSummon>();
        private static Harmony harmony;
        internal static ManualLogSource Log;

        // 补丁生命周期

        internal static void Init(ManualLogSource log)
        {
            Log = log;
            if (harmony == null)
            {
                harmony = Harmony.CreateAndPatchAll(typeof(DarkFogSummonControl), PatchGuid);
            }
        }

        internal static void Uninit()
        {
            pendingSummons.Clear();
            if (harmony != null)
            {
                harmony.UnpatchSelf();
                harmony = null;
            }

            Log = null;
        }

        // 信标入队：按钮点击后立即处理队首，后续任务由 Update 继续处理。
        internal static void LaunchToAllSummoningBeacons()
        {
            try
            {
                QueueAllSummoningBeacons();
            }
            catch (Exception ex)
            {
                Feedback.Report("黑雾召唤异常：" + ex.Message, Log);
                Log?.LogError("Dark fog summon failed: " + ex);
            }
        }

        private static void QueueAllSummoningBeacons()
        {
            StarData star = GameMain.localStar ?? GameMain.localPlanet?.star;
            if (!TryGetHiveList(star, out EnemyDFHiveSystem firstHive))
            {
                Feedback.Report("黑雾召唤：当前星系不可用。", Log);
                return;
            }

            if (!HasAliveHive(firstHive))
            {
                Feedback.Report(NoAliveHiveMessage, Log);
                return;
            }

            int queued = 0;
            PlanetData[] planets = star.planets;
            if (planets != null)
            {
                for (int i = 0; i < planets.Length; i++)
                {
                    PlanetData planet = planets[i];
                    if (planet == null || planet.type == EPlanetType.Gas)
                    {
                        continue;
                    }

                    PlanetFactory factory = planet.factory;
                    if (factory?.digitalSystem?.markers?.buffer == null)
                    {
                        continue;
                    }

                    ObjectPool<MarkerComponent> markers = factory.digitalSystem.markers;
                    int limit = Math.Min(markers.cursor, markers.buffer.Length);
                    for (int j = 1; j < limit; j++)
                    {
                        if (ShouldSkipBeacon(markers.buffer[j], j))
                        {
                            continue;
                        }

                        pendingSummons.Enqueue(new PendingSummon
                        {
                            Factory = factory,
                            MarkerId = j
                        });
                        queued++;
                    }
                }
            }

            if (queued <= 0)
            {
                Feedback.Report("当前星系没有处于召唤状态的信标。", Log);
                return;
            }

            Feedback.Report($"检测到 {queued} 个召唤信标，开始发射中继器。", Log);
            ProcessNextPendingSummon();
        }

        // 每次 Update 后置补丁最多处理一个任务。
        [HarmonyPostfix]
        [HarmonyPatch(typeof(GameMain), "Update")]
        private static void GameMainUpdatePostfix()
        {
            if (pendingSummons.Count == 0)
            {
                return;
            }

            if (GameMain.mainPlayer == null)
            {
                // 回到主菜单或重新读档时丢弃旧工厂引用，避免处理失效的待发射任务。
                pendingSummons.Clear();
                return;
            }

            ProcessNextPendingSummon();
        }

        private static void ProcessNextPendingSummon()
        {
            if (pendingSummons.Count == 0)
            {
                return;
            }

            PendingSummon task = pendingSummons.Dequeue();
            PlanetFactory factory = task.Factory;
            if (factory?.digitalSystem?.markers?.buffer == null)
            {
                return;
            }

            PlanetData planet = factory.planet;
            if (planet == null)
            {
                return;
            }

            ObjectPool<MarkerComponent> markers = factory.digitalSystem.markers;
            int markerId = task.MarkerId;
            if (markerId <= 0 || markerId >= markers.cursor || markerId >= markers.buffer.Length)
            {
                return;
            }

            // 排队期间信标可能被移除或停止召唤，发射前重新检查。
            if (ShouldSkipBeacon(markers.buffer[markerId], markerId))
            {
                return;
            }

            if (!TryGetHiveList(planet.star, out EnemyDFHiveSystem firstHive))
            {
                return;
            }

            if (!HasAliveHive(firstHive))
            {
                pendingSummons.Clear();
                Feedback.Report(NoAliveHiveMessage, Log);
                return;
            }

            EnemyDFHiveSystem hive = FindNearestHiveForBeacon(firstHive, planet);
            if (hive == null)
            {
                Feedback.Report("本星系的黑雾巢穴没有可用的中继船坞，无法生成中继器。", Log);
                return;
            }

            DFRelayComponent relay = CreateRelay(hive);
            if (relay == null)
            {
                Feedback.Report("黑雾召唤：生成中继器失败。", Log);
                return;
            }

            if (!FillRelayResources(hive, relay))
            {
                Feedback.Report("黑雾召唤：中继器组件数据无效。", Log);
                return;
            }

            if (!relay.TryDispatchFromHive())
            {
                Feedback.Report("黑雾召唤：发射中继器失败。", Log);
                return;
            }

            relay.SetTargetedMarker(factory, markerId);
            Log?.LogInfo($"Dark fog summon: relay {relay.id} dispatched to marker {markerId} on {planet.displayName ?? planet.name}.");
        }

        // 信标与巢穴筛选

        private static bool ShouldSkipBeacon(MarkerComponent marker, int markerId)
        {
            return marker == null || marker.id != markerId || !marker.attractsDFRelay;
        }

        // 星系可用时链表也可能为空；由调用方区分星系不可用和没有存活巢穴。
        private static bool TryGetHiveList(StarData star, out EnemyDFHiveSystem firstHive)
        {
            if (star == null || GameMain.spaceSector?.dfHives == null
                || star.index < 0 || star.index >= GameMain.spaceSector.dfHives.Length)
            {
                firstHive = null;
                return false;
            }

            firstHive = GameMain.spaceSector.dfHives[star.index];
            return true;
        }

        private static bool HasAliveHive(EnemyDFHiveSystem firstHive)
        {
            for (EnemyDFHiveSystem hive = firstHive; hive != null; hive = hive.nextSibling)
            {
                if (hive.isAlive)
                {
                    return true;
                }
            }

            return false;
        }

        // 选择距离信标所在星球最近的、拥有中继船坞的存活巢穴。
        private static EnemyDFHiveSystem FindNearestHiveForBeacon(EnemyDFHiveSystem firstHive, PlanetData planet)
        {
            if (GameMain.spaceSector?.astros == null)
            {
                return null;
            }

            EnemyDFHiveSystem best = null;
            double bestSqr = double.MaxValue;
            for (EnemyDFHiveSystem hive = firstHive; hive != null; hive = hive.nextSibling)
            {
                if (!hive.isAlive || hive.relayDocks == null || hive.relayDocks.Length == 0)
                {
                    continue;
                }

                int astroIndex = hive.hiveAstroId - HiveAstroIdOffset;
                if (astroIndex < 0 || astroIndex >= GameMain.spaceSector.astros.Length)
                {
                    continue;
                }

                VectorLF3 hivePos = GameMain.spaceSector.astros[astroIndex].uPos;
                double dx = hivePos.x - planet.uPosition.x;
                double dy = hivePos.y - planet.uPosition.y;
                double dz = hivePos.z - planet.uPosition.z;
                double sqr = dx * dx + dy * dy + dz * dz;
                if (sqr < bestSqr)
                {
                    bestSqr = sqr;
                    best = hive;
                }
            }

            return best;
        }

        // 不经过巢穴核心和闲置列表，直接创建一个新的中继站并放到巢穴船坞。
        private static DFRelayComponent CreateRelay(EnemyDFHiveSystem hive)
        {
            if (hive?.sector?.enemyPool == null || hive.relays?.buffer == null
                || hive.relayDocks == null || hive.relayDocks.Length == 0)
            {
                return null;
            }

            int dockIndex = hive.relayCount % hive.relayDocks.Length;
            DFDock dock = hive.relayDocks[dockIndex];
            int enemyId = hive.sector.CreateEnemyFinal(hive, RelayEnemyProtoId, hive.hiveAstroId, dock.pos, dock.rot);
            if (enemyId <= 0 || enemyId >= hive.sector.enemyPool.Length)
            {
                return null;
            }

            int relayId = hive.sector.enemyPool[enemyId].dfRelayId;
            if (relayId <= 0 || relayId >= hive.relays.buffer.Length)
            {
                return null;
            }

            DFRelayComponent relay = hive.relays.buffer[relayId];
            if (relay == null || relay.id != relayId || relay.stage != -2 || relay.direction != 0)
            {
                return null;
            }

            relay.SetDockIndex(dockIndex);
            return relay;
        }

        // 直接补齐中继站自己的物质和能量，不扣除巢穴的库存。
        private static bool FillRelayResources(EnemyDFHiveSystem hive, DFRelayComponent relay)
        {
            if (hive?.builders?.buffer == null || relay.builderId <= 0)
            {
                return false;
            }

            int builderId = relay.builderId;
            if (builderId >= hive.builders.cursor || builderId >= hive.builders.buffer.Length)
            {
                return false;
            }

            ref EnemyBuilderComponent builder = ref hive.builders.buffer[builderId];
            if (builder.id != builderId)
            {
                return false;
            }

            if (builder.matter < builder.minMatter)
            {
                builder.matter = builder.minMatter;
            }

            if (builder.energy < builder.maxEnergy)
            {
                builder.energy = builder.maxEnergy;
            }

            return true;
        }
    }
}
