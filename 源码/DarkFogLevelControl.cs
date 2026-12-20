using BepInEx.Logging;

namespace DarkFogControl
{
    // 黑雾满级控制器：将当前恒星系巢穴或当前星球地面基地的等级直接提升到上限。
    internal static class DarkFogLevelControl
    {
        private const int MaxDarkFogLevel = 30;

        // DarkFogControlPlugin 注入日志；这里是按钮型模块，不需要单独 Init。
        internal static ManualLogSource Log;

        // UI 按钮入口：将当前恒星系所有存活的巢穴提升到满级。
        internal static void MaximizeHivesOnCurrentStar()
        {
            StarData star = GameMain.localStar;
            if (star == null || GameMain.spaceSector?.dfHives == null)
            {
                Feedback.Report("黑雾满级：当前没有可用的恒星系。", Log);
                return;
            }

            if (star.index < 0 || star.index >= GameMain.spaceSector.dfHives.Length)
            {
                Feedback.Report("黑雾满级：当前恒星系索引超出范围。", Log);
                return;
            }

            EnemyDFHiveSystem hive = GameMain.spaceSector.dfHives[star.index];
            int hivesUpdated = 0;
            int unitsUpdated = 0;
            while (hive != null)
            {
                if (hive.isAlive)
                {
                    MaximizeEvolve(ref hive.evolve);
                    SyncUnitLevels(hive.units, ref unitsUpdated);
                    hivesUpdated++;
                }

                hive = hive.nextSibling;
            }

            Feedback.Report($"黑雾满级：已将 {star.displayName ?? star.name} 的 {hivesUpdated} 个太空巢穴升到 {MaxDarkFogLevel} 级，并同步 {unitsUpdated} 个太空单位等级。", Log);
        }

        // UI 按钮入口：将当前星球所有地面黑雾基地提升到满级。
        internal static void MaximizeGroundBasesOnCurrentPlanet()
        {
            PlanetData planet = GameMain.localPlanet;
            PlanetFactory factory = planet?.factory;
            if (planet == null || factory?.enemySystem?.bases == null)
            {
                Feedback.Report("黑雾满级：当前星球工厂未加载。", Log);
                return;
            }

            ObjectPool<DFGBaseComponent> bases = factory.enemySystem.bases;
            int basesUpdated = 0;
            int limit = bases.cursor < bases.buffer.Length ? bases.cursor : bases.buffer.Length;
            for (int i = 1; i < limit; i++)
            {
                DFGBaseComponent baseComponent = bases.buffer[i];
                if (baseComponent == null || baseComponent.id != i)
                {
                    continue;
                }

                MaximizeEvolve(ref baseComponent.evolve);
                basesUpdated++;
            }

            int unitsUpdated = 0;
            SyncUnitLevels(factory.enemySystem.units, ref unitsUpdated);
            Feedback.Report($"黑雾满级：已将 {planet.displayName ?? planet.name} 的 {basesUpdated} 个地面基地升到 {MaxDarkFogLevel} 级，并同步 {unitsUpdated} 个地面单位等级。", Log);
        }

        // 同步等级和累计经验，供 UI 和后续生成的单位读取。
        private static void MaximizeEvolve(ref EvolveData evolve)
        {
            evolve.level = MaxDarkFogLevel;
            evolve.expl = EvolveData.LevelCummulativeExp(MaxDarkFogLevel);
            evolve.expf = 0;
            evolve.expp = 0;
        }

        // 现有单位在创建时保存了等级；同步它们，避免只有后续新单位获得满级属性。
        private static void SyncUnitLevels(DataPool<EnemyUnitComponent> units, ref int updatedCount)
        {
            if (units?.buffer == null)
            {
                return;
            }

            int limit = units.cursor < units.buffer.Length ? units.cursor : units.buffer.Length;
            for (int i = 1; i < limit; i++)
            {
                ref EnemyUnitComponent unit = ref units.buffer[i];
                if (unit.id == i && unit.level != MaxDarkFogLevel)
                {
                    unit.level = MaxDarkFogLevel;
                    updatedCount++;
                }
            }
        }
    }
}
