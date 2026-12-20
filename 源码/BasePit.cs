namespace DarkFogControl
{
    // 地热绑定和废墟清理共用模型编号。占用与可移除性由各自的操作判定。
    internal static class BasePit
    {
        internal const short ModelIndex = 406;

        internal static bool TryGet(PlanetFactory factory, int ruinId, out RuinData ruin)
        {
            if (ruinId <= 0 || ruinId >= factory.ruinCursor || ruinId >= factory.ruinPool.Length)
            {
                ruin = default;
                return false;
            }

            ruin = factory.ruinPool[ruinId];
            return ruin.id == ruinId && ruin.modelIndex == ModelIndex;
        }
    }
}
