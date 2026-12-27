using AscNet.Common.Database;
using AscNet.Common.MsgPack;
using AscNet.Common.Util;
using AscNet.GameServer;
using AscNet.GameServer.Commands;
using AscNet.GameServer.Game;
using AscNet.GameServer.Handlers;
using AscNet.Table.V2.share.character;
using AscNet.Table.V2.share.dormitory.furniture;
using AscNet.Table.V2.share.equip;
using AscNet.Table.V2.share.guide;
using AscNet.Table.V2.share.headportrait;
using AscNet.Table.V2.share.medal;
using AscNet.Table.V2.share.nameplate;
using AscNet.Table.V2.share.photomode;
using MessagePack;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;

namespace AscNet.Test;

internal partial class Program
{
    // --unlockall-command-only: /unlockall unlocks collection only (no currency/item/level/gear/skill/stage changes)
    // and skips only Celica UI popups tied to collection menus while preserving novice/combat/story/mode guides.
    private static void ValidateUnlockAllCommand()
    {
        const long playerId = 99_662;
        Player player = CreateDrawCompatibilityPlayer(playerId);
        player.PlayerData.Level = 12;
        player.PlayerData.GuideData = [];
        Inventory inventory = CreateDrawCompatibilityInventory(playerId,
        [
            new Item { Id = Inventory.Coin, Count = 1234 },
            new Item { Id = Inventory.FreeGem, Count = 567 },
            new Item { Id = Inventory.ActionPoint, Count = 89 },
        ]);
        Character roster = CreateDrawCompatibilityCharacter(playerId);
        using MongoCollectionOverride mongo = MongoCollectionOverride.InstallForDailySignInCompatibility(out _, out _, out _);
        using LoopbackSessionHarness harness = new(roster, player, inventory, "unlockall-command", startClientLoop: false);
        Session session = harness.Session;

        List<(string Name, byte[] Content)> DrainPushes(bool expectPush = false)
        {
            List<(string, byte[])> pushes = [];
            for (int idle = 0, waited = 0; idle < 2;)
            {
                if (!harness.TryReadAvailablePacket("unlockall pushes", out Packet packet))
                {
                    if (expectPush && pushes.Count == 0 && ++waited < 50)
                    {
                        Thread.Sleep(50);
                        continue;
                    }
                    idle++;
                    Thread.Sleep(100);
                    continue;
                }
                idle = 0;
                if (packet.Type == Packet.ContentType.Push)
                {
                    Packet.Push push = MessagePackSerializer.Deserialize<Packet.Push>(packet.Content);
                    pushes.Add((push.Name, push.Content));
                }
            }
            return pushes;
        }
        string Run()
        {
            try { new UnlockAllCommand(session, []).Execute(); }
            catch (CommandMessageCallbackException ex) { return ex.Message; }
            throw new InvalidDataException("/unlockall: expected command feedback.");
        }

        HashSet<uint> preOwnedChars = session.character.Characters.Select(c => c.Id).ToHashSet();
        HashSet<uint> preOwnedEquips = session.character.Equips.Select(e => e.TemplateId).ToHashSet();
        DrainPushes();

        string first = Run();
        List<(string Name, byte[] Content)> pushes = DrainPushes(expectPush: true);

        // Currencies, items, level, and stages stay untouched.
        AssertEqual(3, session.inventory.Items.Count, "unlockall does not add items");
        AssertEqual(1234, session.inventory.Items.Single(i => i.Id == Inventory.Coin).Count, "cogs untouched");
        AssertEqual(567, session.inventory.Items.Single(i => i.Id == Inventory.FreeGem).Count, "black card untouched");
        AssertEqual(89, session.inventory.Items.Single(i => i.Id == Inventory.ActionPoint).Count, "serum untouched");
        AssertEqual(12, session.player.PlayerData.Level, "commandant level untouched");
        AssertEqual(0, session.stage.Stages.Count, "stage clears untouched");

        // All ownable characters unlocked at base Lv1 (newly added).
        List<uint> ownableChars = TableReaderV2.Parse<CharacterTable>()
            .Where(c => Character.IsOwnableCharacter((uint)c.Id))
            .Select(c => (uint)c.Id)
            .ToList();
        HashSet<uint> ownedChars = session.character.Characters.Select(c => c.Id).ToHashSet();
        AssertEqual(true, ownableChars.All(ownedChars.Contains), "all ownable characters unlocked");
        AssertEqual(true, session.character.Characters.Where(c => !preOwnedChars.Contains(c.Id)).All(c => c.Level == 1), "added characters stay Lv1");

        // All ownable equip templates owned at base Lv1 / Breakthrough 0 (newly added).
        List<uint> allEquipTemplates = TableReaderV2.Parse<EquipTable>()
            .Where(Character.IsOwnableEquipTemplate)
            .Select(e => (uint)e.Id)
            .ToList();
        HashSet<uint> ownedEquips = session.character.Equips.Select(e => e.TemplateId).ToHashSet();
        AssertEqual(true, allEquipTemplates.All(ownedEquips.Contains), "all equip templates unlocked");
        AssertEqual(true, session.character.Equips.Where(e => !preOwnedEquips.Contains(e.TemplateId)).All(e => e.Level == 1 && e.Breakthrough == 0), "added equips stay Lv1/BT0");

        // All addable CUBs owned at base Lv1 / BreakThrough 0.
        HashSet<int> addableCubs = PartnerBuild.AddableTemplates();
        HashSet<int> ownedCubs = session.character.Partners!.Select(p => p.TemplateId).ToHashSet();
        AssertEqual(true, addableCubs.All(ownedCubs.Contains), "all addable CUBs unlocked");
        AssertEqual(true, session.character.Partners!.All(p => p.Level == 1 && p.BreakThrough == 0), "added CUBs stay base Lv1/OC0");

        // All scenes and MainUiSkin themes owned.
        List<int> allScenes = TableReaderV2.Parse<BackgroundTable>().Where(b => b.Id > 0 && b.SceneModelId > 0).Select(b => b.Id).Distinct().ToList();
        AssertEqual(true, allScenes.All(session.player.OwnedBackgroundIds.Contains), "all scene backgrounds unlocked");
        List<int> allSkins = TableReaderV2.Parse<MainUiSkinTable>().Where(s => s.Id > 0).Select(s => s.Id).Distinct().ToList();
        List<int> haveSkins = MainUiSkinModule.BuildHaveMainUiSkinIds(session.player);
        AssertEqual(true, allSkins.All(haveSkins.Contains), "all MainUiSkin themes unlocked");

        // Cosmetics + furniture.
        AssertEqual(TableReaderV2.Parse<MedalTable>().Count, session.player.UnlockedMedals.Count, "all medals unlocked");
        int expectedPlates = TableReaderV2.Parse<NameplateTable>().Where(Character.IsGrantableNameplate).Select(r => r.Group).Distinct().Count();
        AssertEqual(expectedPlates, session.character.Nameplates.Count, "all nameplate groups unlocked");
        int expectedVisibleHeads = TableReaderV2.Parse<HeadPortraitTable>().Count(r => Convert.ToInt32(r.Expire) == 0);
        int ownedVisibleHeads = TableReaderV2.Parse<HeadPortraitTable>().Count(r => Convert.ToInt32(r.Expire) == 0 && session.player.HeadPortraits.Any(h => h.Id == r.Id));
        AssertEqual(expectedVisibleHeads, ownedVisibleHeads, "all visible portraits unlocked");
        HashSet<int> validFurnIds = TableReaderV2.Parse<FurnitureTable>().Select(f => f.Id).ToHashSet();
        int grantableFurn = TableReaderV2.Parse<FurnitureRewardTable>().Where(r => validFurnIds.Contains(r.FurnitureId)).Select(r => r.FurnitureId).Distinct().Count();
        AssertEqual(true, session.player.Dorm.Furniture.Select(f => (int)f.ConfigId).Intersect(validFurnIds).Distinct().Count() >= Math.Min(grantableFurn, Cosmetics.FurnitureCap()), "grantable furniture unlocked up to dorm cap");

        // Selective Celica UI guide skip.
        Dictionary<int, GuideGroupTable> guides = TableReaderV2.Parse<GuideGroupTable>().ToDictionary(g => g.Id);
        int[] expectedSkipped = [50301, 50501, 50612, 50804, 52961, 53401, 53404, 53501, 54031, 54032, 54101, 60721, 60722, 60741, 61211, 61212, 61213, 63220];
        HashSet<long> guideSet = session.player.PlayerData.GuideData.ToHashSet();
        AssertEqual(true, expectedSkipped.All(id => guideSet.Contains(id) && guides[id].GuideType == 1 && guides[id].Ignore == 0 && guides[id].RewardId == 0), "collection UI guides skipped");
        int[] mustKeep = [100001, 100002, 100003, 100004, 50701, 50601, 53402, 52962, 50602, 50201, 52801, 52901, 64421];
        AssertEqual(true, mustKeep.All(id => !guideSet.Contains(id)), "novice, reward, combat, story, and mode guides preserved");
        HashSet<int> pushedGuides = pushes.Where(p => p.Name == nameof(NotifyGuide))
            .Select(p => MessagePackSerializer.Deserialize<NotifyGuide>(p.Content).GuideGroupId)
            .ToHashSet();
        AssertEqual(true, expectedSkipped.All(pushedGuides.Contains), "NotifyGuide pushed for skipped guides");

        // Persistence round-trip.
        Player reloaded = BsonSerializer.Deserialize<Player>(session.player.ToBson());
        AssertEqual(expectedSkipped.Length, reloaded.PlayerData.GuideData.Count(id => expectedSkipped.Contains((int)id)), "skipped guides persisted");

        // Second run is idempotent.
        string playerBefore = session.player.ToBsonDocument().ToJson();
        string charBefore = session.character.ToBsonDocument().ToJson();
        string invBefore = session.inventory.ToBsonDocument().ToJson();
        string second = Run();
        DrainPushes();
        AssertEqual(true, second.Contains("+0 chars, +0 equips, +0 CUBs, +0 scenes, +0 cosmetics, 0 furniture", StringComparison.Ordinal)
            && second.Contains("0 Celica UI guide(s) skipped", StringComparison.Ordinal), $"second run idempotent: {second}");
        AssertEqual(playerBefore, session.player.ToBsonDocument().ToJson(), "second run leaves player unchanged");
        AssertEqual(charBefore, session.character.ToBsonDocument().ToJson(), "second run leaves character unchanged");
        AssertEqual(invBefore, session.inventory.ToBsonDocument().ToJson(), "second run leaves inventory unchanged");

        Console.WriteLine($"unlockall OK: {first}");
    }
}
