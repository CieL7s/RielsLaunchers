using AscNet.Common.Database;
using AscNet.Common.MsgPack;
using AscNet.Common.Util;
using AscNet.GameServer;
using AscNet.GameServer.Commands;
using AscNet.GameServer.Handlers;
using AscNet.Table.V2.share.guide;
using MessagePack;

namespace AscNet.Test;

internal partial class Program
{
    // --skipguide-command-only: verifies /skipguide skips only targeted mode UI guides (preserving novice,
    // reward-bearing, story, and combat guides) and verifies local-policy shops 4008/4009 serve their goods.
    private static void ValidateSkipGuideCommand()
    {
        const long playerId = 99_663;
        Player player = CreateDrawCompatibilityPlayer(playerId);
        player.PlayerData.GuideData = [];
        Inventory inventory = CreateDrawCompatibilityInventory(playerId,
        [
            new Item { Id = 97007, Count = 500 },
            new Item { Id = 97008, Count = 500 },
        ]);
        Character roster = CreateDrawCompatibilityCharacter(playerId);
        using MongoCollectionOverride mongo = MongoCollectionOverride.InstallForDailySignInCompatibility(out _, out _, out _);
        using LoopbackSessionHarness harness = new(roster, player, inventory, "skipguide-command", startClientLoop: false);
        Session session = harness.Session;

        string Run(string mode)
        {
            try { new SkipGuideCommand(session, [mode]).Execute(); }
            catch (CommandMessageCallbackException ex) { return ex.Message; }
            throw new InvalidDataException($"/skipguide {mode}: expected command feedback.");
        }

        Dictionary<int, GuideGroupTable> guides = TableReaderV2.Parse<GuideGroupTable>().ToDictionary(g => g.Id);
        string wz = Run("warzone");
        AssertEqual(true, wz.Contains("Skipped 3 warzone", StringComparison.Ordinal), $"warzone skipped 3: {wz}");
        AssertEqual(true, session.player.PlayerData.GuideData.Contains(52801)
            && session.player.PlayerData.GuideData.Contains(52802)
            && session.player.PlayerData.GuideData.Contains(52803), "warzone guides added");
        AssertEqual(true, !session.player.PlayerData.GuideData.Contains(52901), "ppc not touched by warzone");

        string wzAgain = Run("warzone");
        AssertEqual(true, wzAgain.Contains("No remaining warzone", StringComparison.Ordinal), "warzone idempotent");

        Run("ppc");
        AssertEqual(true, session.player.PlayerData.GuideData.Contains(52901)
            && session.player.PlayerData.GuideData.Contains(52902), "ppc guides added");

        Run("all");
        HashSet<long> set = session.player.PlayerData.GuideData.ToHashSet();
        AssertEqual(true, set.All(id => guides[(int)id].GuideType == 1 && guides[(int)id].Ignore == 0 && guides[(int)id].RewardId == 0), "only eligible type-1 zero-reward guides skipped");
        int[] preserved = [100001, 100002, 100003, 100004, 50701, 50601, 53402, 50201, 52962, 64421];
        AssertEqual(true, preserved.All(id => !set.Contains(id)), "novice, reward, story, and combat guides preserved");

        // Verify local-policy shops 4008 & 4009 serve their expected catalogs.
        Packet.Request req4008 = new() { Name = "GetShopInfoRequest", Id = 1, Content = MessagePackSerializer.Serialize(new GetShopInfoRequest { Id = 4008 }) };
        ShopModule.GetShopInfoRequestHandler(session, req4008);
        GetShopInfoResponse resp4008 = ReadShopInfo(harness, "shop 4008");
        AssertEqual(0, resp4008.Code, "shop 4008 open");
        AssertEqual(3, resp4008.ClientShop.GoodsList.Count, "shop 4008 has 3 goods");
        AssertEqual(true, resp4008.ClientShop.GoodsList.All(g => g.ConsumeList.Single().Id == 97007), "shop 4008 spends 97007");

        Packet.Request req4009 = new() { Name = "GetShopInfoRequest", Id = 2, Content = MessagePackSerializer.Serialize(new GetShopInfoRequest { Id = 4009 }) };
        ShopModule.GetShopInfoRequestHandler(session, req4009);
        GetShopInfoResponse resp4009 = ReadShopInfo(harness, "shop 4009");
        AssertEqual(0, resp4009.Code, "shop 4009 open");
        AssertEqual(2, resp4009.ClientShop.GoodsList.Count, "shop 4009 has 2 goods");
        AssertEqual(true, resp4009.ClientShop.GoodsList.All(g => g.ConsumeList.Single().Id == 97008), "shop 4009 spends 97008");

        Console.WriteLine("skipguide + shops 4008/4009 OK");
    }

    private static GetShopInfoResponse ReadShopInfo(LoopbackSessionHarness harness, string label)
    {
        for (int idle = 0; idle < 40;)
        {
            if (harness.TryReadAvailablePacket(label, out Packet packet))
            {
                idle = 0;
                if (packet.Type == Packet.ContentType.Response)
                {
                    Packet.Response response = MessagePackSerializer.Deserialize<Packet.Response>(packet.Content);
                    return MessagePackSerializer.Deserialize<GetShopInfoResponse>(response.Content);
                }
                continue;
            }
            idle++;
            Thread.Sleep(50);
        }
        throw new TimeoutException($"No response for {label}.");
    }
}
