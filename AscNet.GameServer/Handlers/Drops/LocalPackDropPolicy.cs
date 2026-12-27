using AscNet.Common.Database;
using AscNet.Common.Util;
using AscNet.Table.V2.share.equip;
using AscNet.Table.V2.share.item;
using AscNet.Table.V2.share.reward;

namespace AscNet.GameServer.Handlers.Drops
{
    // Local fork policy (user-approved, not recovered retail drop weights) for subtype-2
    // packs whose retail DropGroup rows are absent from the client dump. Pools are derived
    // dynamically from authoritative tables matching each item's description; equal chance.
    internal static class LocalPackDropPolicy
    {
        private readonly record struct PackPool(IReadOnlyList<int> TemplateIds, int CountPerBox, bool IsEquipment);

        private static readonly Lazy<Dictionary<int, PackPool>> Pools = new(() =>
        {
            Dictionary<int, PackPool> result = new();
            List<ItemTable> items = TableReaderV2.Parse<ItemTable>();
            List<EquipTable> equips = TableReaderV2.Parse<EquipTable>();
            HashSet<int> overclockIds = LoadOverclockMaterialIds();

            foreach (LocalPackDropPolicyTable row in TableReaderV2.Parse<LocalPackDropPolicyTable>())
            {
                if (row.Id <= 0 || row.Count <= 0 || result.ContainsKey(row.Id))
                    continue;

                (int[] ids, bool isEquip) = row.PoolKind switch
                {
                    "ChristmasBlueprint" => (
                        items.Where(x => x.Name.StartsWith("Christmas ", StringComparison.Ordinal)
                                && x.Name.EndsWith(" Blueprint", StringComparison.Ordinal))
                            .Select(x => x.Id).OrderBy(x => x).ToArray(),
                        false),
                    "OverclockMaterial" => (
                        items.Where(x => overclockIds.Contains(x.Id)
                                && x.Quality >= row.MinQuality && x.Quality <= row.MaxQuality)
                            .Select(x => x.Id).OrderBy(x => x).ToArray(),
                        false),
                    "MemoryExpMaterial" => (
                        items.Where(x => x.Name.StartsWith("Memory Enhancer ", StringComparison.Ordinal)
                                && x.Quality >= row.MinQuality && x.Quality <= row.MaxQuality)
                            .Select(x => x.Id).OrderBy(x => x).ToArray(),
                        false),
                    "Memory" => (
                        equips.Where(x => x.Type == 0
                                && x.Quality >= row.MinQuality && x.Quality <= row.MaxQuality
                                && Character.IsOwnableEquipTemplate(x))
                            .Select(x => x.Id).OrderBy(x => x).ToArray(),
                        true),
                    "Weapon" => (
                        equips.Where(x => x.Type > 0
                                && x.Quality >= row.MinQuality && x.Quality <= row.MaxQuality
                                && Character.IsOwnableEquipTemplate(x))
                            .Select(x => x.Id).OrderBy(x => x).ToArray(),
                        true),
                    _ => ([], false)
                };

                if (ids.Length > 0)
                    result[row.Id] = new PackPool(ids, row.Count, isEquip);
            }
            return result;
        });

        internal static bool Applies(int itemId) => Pools.Value.ContainsKey(itemId);

        internal static bool TryGetPool(int itemId, out IReadOnlyList<int> templateIds, out bool isEquipment)
        {
            if (Pools.Value.TryGetValue(itemId, out PackPool pool))
            {
                templateIds = pool.TemplateIds;
                isEquipment = pool.IsEquipment;
                return true;
            }
            templateIds = Array.Empty<int>();
            isEquipment = false;
            return false;
        }

        internal static bool TryGrant(int itemId, int boxCount, out List<RewardGoodsTable> goods)
        {
            goods = [];
            if (!Pools.Value.TryGetValue(itemId, out PackPool pool)
                || boxCount <= 0 || (long)boxCount * pool.CountPerBox > int.MaxValue)
                return false;

            if (pool.IsEquipment)
            {
                // Keep equipment grants unstacked so each box awards its own record.
                for (int index = 0; index < boxCount; index++)
                {
                    int templateId = pool.TemplateIds[Random.Shared.Next(pool.TemplateIds.Count)];
                    for (int n = 0; n < pool.CountPerBox; n++)
                        goods.Add(new RewardGoodsTable { TemplateId = templateId, Count = 1, Params = [] });
                }
                return goods.Count > 0;
            }

            Dictionary<int, int> counts = new();
            for (int index = 0; index < boxCount; index++)
            {
                int templateId = pool.TemplateIds[Random.Shared.Next(pool.TemplateIds.Count)];
                counts[templateId] = counts.GetValueOrDefault(templateId) + pool.CountPerBox;
            }
            goods.AddRange(counts.Select(entry => new RewardGoodsTable
            {
                TemplateId = entry.Key, Count = entry.Value, Params = []
            }));
            return goods.Count > 0;
        }

        private static HashSet<int> LoadOverclockMaterialIds()
        {
            HashSet<int> ids = new();
            foreach (EquipBreakThroughTable row in TableReaderV2.Parse<EquipBreakThroughTable>())
            {
                if (row.ItemId is null || row.ItemCount is null || row.ItemId.Count != row.ItemCount.Count)
                    continue;
                for (int index = 0; index < row.ItemId.Count; index++)
                {
                    if (row.ItemId[index] > 0 && row.ItemCount[index] > 0)
                        ids.Add(row.ItemId[index]);
                }
            }
            return ids;
        }
    }
}
