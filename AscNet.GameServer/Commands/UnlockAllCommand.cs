using AscNet.Common;
using AscNet.Common.Database;
using AscNet.Common.MsgPack;
using AscNet.Common.Util;
using AscNet.GameServer.Game;
using AscNet.GameServer.Handlers;
using AscNet.Table.V2.share.dormitory.furniture;
using AscNet.Table.V2.share.photomode;

namespace AscNet.GameServer.Commands
{
    [CommandName("unlockall")]
    internal sealed class UnlockAllCommand : Command
    {
        public UnlockAllCommand(Session session, string[] args, bool validate = true) : base(session, args, validate) { }

        public override string Help =>
            "Unlocks collection only (characters, weapons, memories, CUBs, coatings, home scenes/themes, " +
            "medals, nameplates, emojis, titles, chat boards, portraits, and 1 copy of each grantable dorm furniture) " +
            "without maxing currencies, items, levels, gear, skills, or story stages. " +
            "Skips only Celica UI popups for unlocked collection menus; keeps combat, story, novice, and mode tutorials.";

        public override void Execute()
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            // 1. Characters (base Lv1, no MaxProgress / MaxSkills).
            RewardApplicationResult charResult = PlayerBuild.AddMissingCharacters(session);
            int addedChars = charResult.CharacterData.CharacterDataList.Count;

            // 2. Weapons & memories (1 Lv1 copy of each missing template).
            List<EquipData> addedEquips = PlayerBuild.AddMissingEquips(session);

            // 3. CUBs (partners, base state).
            session.character.Partners ??= [];
            HashSet<int> ownedPartners = session.character.Partners.Select(p => p.TemplateId).ToHashSet();
            List<PartnerData> addedPartners = [];
            foreach (int templateId in PartnerBuild.AddableTemplates().Where(id => !ownedPartners.Contains(id)).Order())
                addedPartners.Add(PartnerBuild.Add(session, templateId));

            // 4. Home scene backgrounds + linked MainUiSkin themes.
            List<int> sceneCatalog = TableReaderV2.Parse<BackgroundTable>()
                .Where(bg => bg.Id > 0 && bg.SceneModelId > 0)
                .Select(bg => bg.Id)
                .Distinct()
                .Order()
                .ToList();
            List<int> ownedScenes = session.player.OwnedBackgroundIds ?? [];
            List<int> addedScenes = sceneCatalog.Where(id => !ownedScenes.Contains(id)).ToList();
            if (addedScenes.Count > 0)
                session.player.OwnedBackgroundIds = ownedScenes.Union(sceneCatalog).Distinct().Order().ToList();
            int prevSkinCount = session.player.OwnedMainUiSkinIds?.Count ?? 0;
            MainUiSkinModule.BackfillFromOwnedBackgrounds(session.player, persist: false);
            int addedSkins = Math.Max(0, (session.player.OwnedMainUiSkinIds?.Count ?? 0) - prevSkinCount);

            // 5. Cosmetics (same rules as /unlock; skip retired/unawardable entries).
            Cosmetics.MedalResult medals = Cosmetics.Medals(session, all: true, 0, now);
            Cosmetics.Plan portraitPlan = Cosmetics.Portraits(session, all: true, 0, now);
            Cosmetics.GrantResult nameplates = Cosmetics.Grant(session, Cosmetics.Nameplates(session, all: true, 0, now));
            Cosmetics.GrantResult emojis = Cosmetics.Grant(session, Cosmetics.Emojis(session, all: true, 0, now));
            Cosmetics.GrantResult titles = Cosmetics.Grant(session, Cosmetics.Titles(session, all: true, 0));
            Cosmetics.GrantResult chatboards = Cosmetics.Grant(session, Cosmetics.ChatBoards(session, all: true, 0, now));
            Cosmetics.GrantResult portraits = Cosmetics.Grant(session, portraitPlan);

            // 6. Dorm furniture: 1 copy of each grantable furniture not already stored, respecting the dorm cap.
            (int addedFurniture, int skippedFurniture, bool dormDirty) = UnlockMissingFurniture();

            // 7. Skip only Celica UI popups tied to collection menus (never novice/combat/story/mode guides).
            List<int> skippedGuides = GuideModule.SkipCollectionUiGuides(session.player);

            // Reconcile portraits and persist before sending pushes.
            List<HeadPortraitList> evolvedHeads = [];
            bool evolutionHeadsChanged = EvolutionHeadPortraitModule.ReconcileOwnedCharacters(session, evolvedHeads);
            bool inventoryDirty = charResult.ItemData.ItemDataList.Count > 0
                || nameplates.Pushes.ItemData.ItemDataList.Count > 0
                || emojis.Pushes.ItemData.ItemDataList.Count > 0
                || titles.Pushes.ItemData.ItemDataList.Count > 0
                || chatboards.Pushes.ItemData.ItemDataList.Count > 0
                || portraits.Pushes.ItemData.ItemDataList.Count > 0;
            if (inventoryDirty)
                session.inventory.SaveChecked();
            session.character.SaveChecked();
            session.player.SaveChecked();

            // Pushes for collection updates.
            charResult.SendPushes(session);
            if (addedEquips.Count > 0)
                session.SendPush(new NotifyEquipDataList { EquipDataList = addedEquips });
            if (addedPartners.Count > 0)
            {
                session.SendPush(new NotifyPartnerDataList
                {
                    PartnerDataList = addedPartners,
                    OperateTypes = Enumerable.Repeat(1, addedPartners.Count).ToList()
                });
                PartnerModule.SyncArchive(session);
            }
            foreach (int id in addedScenes)
                session.SendPush(new NotifyAddBackground { BackgroundId = id });
            if (medals.Changed.Count > 0)
            {
                session.SendPush(new NotifyMedalData
                {
                    MedalInfos = medals.Changed.Select(medal => new NotifyMedalData.NotifyMedalDataMedalInfo
                    {
                        Id = medal.Id,
                        Time = medal.Time,
                        KeepTime = medal.KeepTime
                    }).ToList()
                });
            }
            if (portraitPlan.RefreshedHeads.Count > 0)
                session.SendPush(new NotifyHeadPortraitInfos { Heads = portraitPlan.RefreshedHeads });
            nameplates.Pushes.SendPushes(session);
            emojis.Pushes.SendPushes(session);
            titles.Pushes.SendPushes(session);
            chatboards.Pushes.SendPushes(session);
            portraits.Pushes.SendPushes(session);
            if (evolvedHeads.Count > 0)
                session.SendPush(new NotifyHeadPortraitInfos { Heads = evolvedHeads });
            if (evolutionHeadsChanged)
                session.SendPush(EvolutionHeadPortraitModule.BuildNotify(session.player));
            if (dormDirty)
                session.SendPush(DormModule.BuildLoginData(session));
            foreach (int guideId in skippedGuides)
                session.SendPush(new NotifyGuide { GuideGroupId = guideId });

            // 8. Unlock coatings, color variants, and weapon coatings for all characters (after step 1).
            CoatingCommand.UnlockAll(session);

            int cosmeticsAdded = medals.Changed.Count
                + nameplates.Granted
                + emojis.Granted
                + titles.Granted
                + chatboards.Granted
                + portraits.Granted
                + portraitPlan.Refreshed;

            string furnitureNote = skippedFurniture > 0
                ? $", {addedFurniture} furniture ({skippedFurniture} skipped at dorm cap)"
                : $", {addedFurniture} furniture";
            string skinNote = addedSkins > 0 ? $" (+{addedSkins} UI themes, relog to refresh selector)" : "";

            throw new CommandMessageCallbackException(
                $"Collection unlocked: +{addedChars} chars, +{addedEquips.Count} equips, +{addedPartners.Count} CUBs, " +
                $"+{addedScenes.Count} scenes{skinNote}, +{cosmeticsAdded} cosmetics{furnitureNote}, " +
                $"all coatings synced, {skippedGuides.Count} Celica UI guide(s) skipped. " +
                "Currencies, items, levels, gear, skills, and story/combat guides untouched.");
        }

        private (int Added, int SkippedAtCap, bool Dirty) UnlockMissingFurniture()
        {
            int cap = Cosmetics.FurnitureCap();
            int stored = session.player.Dorm.Furniture.Count;
            int remaining = Math.Max(0, cap - stored);

            HashSet<uint> ownedFurniture = session.player.Dorm.Furniture
                .Select(entry => entry.ConfigId)
                .ToHashSet();
            HashSet<int> validFurnitureIds = TableReaderV2.Parse<FurnitureTable>()
                .Select(row => row.Id)
                .ToHashSet();
            Dictionary<int, int> rewardByFurnitureId = [];
            foreach (FurnitureRewardTable row in TableReaderV2.Parse<FurnitureRewardTable>())
            {
                if (row.FurnitureId > 0 && validFurnitureIds.Contains(row.FurnitureId))
                    rewardByFurnitureId.TryAdd(row.FurnitureId, row.Id);
            }

            int added = 0;
            int skippedAtCap = 0;
            foreach ((int furnitureId, int rewardId) in rewardByFurnitureId.OrderBy(pair => pair.Key))
            {
                if (ownedFurniture.Contains((uint)furnitureId))
                    continue;
                if (remaining <= 0)
                {
                    skippedAtCap++;
                    continue;
                }
                if (DormModule.TryGrantFurnitureReward(session, rewardId, 1))
                {
                    ownedFurniture.Add((uint)furnitureId);
                    remaining--;
                    added++;
                }
            }
            return (added, skippedAtCap, added > 0);
        }
    }
}
