using AscNet.Common.Database;
using AscNet.Common.Util;
using AscNet.GameServer;
using AscNet.GameServer.Commands;
using AscNet.GameServer.Handlers;
using AscNet.Table.V2.share.headportrait;
using MessagePack;

namespace AscNet.Test;

internal partial class Program
{
    // --chatbot-only: verifies the offline mixed EN/ID player-style simulated World Chat, portrait/frame validity,
    // mini-conversations, keyword replies, channel isolation, history replay, and /chatbot command controls.
    private static void ValidateWorldChatBot()
    {
        WorldChatBot.ResetForTests();
        ChatModule.ClearWorldChatHistoryForTests();

        HashSet<int> portraits = TableReaderV2.Parse<HeadPortraitTable>().Select(r => r.Id).ToHashSet();
        HashSet<long> senderIds = [];
        HashSet<string> names = [];
        bool sawFrame = false;
        bool sawGuild = false;
        foreach (WorldChatBot.Persona persona in WorldChatBot.Personas)
        {
            AssertEqual(true, persona.SenderId >= 88_101, $"synthetic senderId >= 88101: {persona.NickName}");
            AssertEqual(true, senderIds.Add(persona.SenderId), $"unique senderId: {persona.SenderId}");
            AssertEqual(true, names.Add(persona.NickName), $"unique handle: {persona.NickName}");
            AssertEqual(false, persona.NickName.Contains("[NPC]", StringComparison.OrdinalIgnoreCase), $"no [NPC] tag: {persona.NickName}");
            AssertEqual(true, portraits.Contains(persona.PortraitId), $"portrait exists in HeadPortrait.tsv: {persona.PortraitId} ({persona.NickName})");
            if (persona.HeadFrameId > 0)
            {
                sawFrame = true;
                AssertEqual(true, portraits.Contains(persona.HeadFrameId), $"frame exists in HeadPortrait.tsv: {persona.HeadFrameId} ({persona.NickName})");
            }
            if (!string.IsNullOrEmpty(persona.GuildName))
                sawGuild = true;
        }
        AssertEqual(true, sawFrame && sawGuild, "variety of frames and guilds");
        AssertEqual(true, WorldChatBot.SoloLines.All(l => !string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith('/')), "solo lines valid");
        AssertEqual(true, WorldChatBot.SoloLines.Any(l => l.Contains("wkwk", StringComparison.OrdinalIgnoreCase)), "ID lines present");
        AssertEqual(true, WorldChatBot.SoloLines.Any(l => l.Contains("anyone", StringComparison.OrdinalIgnoreCase)), "EN lines present");
        AssertEqual(true, WorldChatBot.Conversations.All(c => c.Length >= 2 && c.All(s => s.PersonaIndex >= 0 && s.PersonaIndex < WorldChatBot.Personas.Length)), "conversations valid");

        // Reply keyword routing produces topic-aware replies across distinct inputs.
        NotifyChatMessage greet = WorldChatBot.BuildReplyMessage("halo semua", new Random(1));
        NotifyChatMessage gacha = WorldChatBot.BuildReplyMessage("pity gw ampas", new Random(2));
        AssertEqual(true, greet.Content != gacha.Content, "distinct keyword replies");

        const long playerId = 99_771;
        Player player = CreateDrawCompatibilityPlayer(playerId);
        Inventory inventory = CreateDrawCompatibilityInventory(playerId, []);
        Character roster = CreateDrawCompatibilityCharacter(playerId);
        using MongoCollectionOverride mongo = MongoCollectionOverride.InstallForDailySignInCompatibility(out _, out _, out _);
        using LoopbackSessionHarness harness = new(roster, player, inventory, "world-chatbot", startClientLoop: false);
        Session session = harness.Session;
        Server.Instance.Sessions.TryAdd(session.id, session);
        try
        {
            string Run(params string[] args)
            {
                try { new ChatBotCommand(session, args).Execute(); }
                catch (CommandMessageCallbackException ex) { return ex.Message; }
                throw new InvalidDataException($"/chatbot {string.Join(' ', args)}: expected callback message.");
            }

            AssertEqual(true, Run("status").Contains("ON", StringComparison.Ordinal), "default status ON");
            AssertEqual(true, Run("off").Contains("disabled", StringComparison.Ordinal), "/chatbot off disables");
            AssertEqual(true, WorldChatBot.SendOnce(1) is null, "disabled chat skips ambient send");

            string nowReply = Run("now");
            AssertEqual(true, nowReply.Contains("World channel 1", StringComparison.Ordinal), $"now reply: {nowReply}");
            NotifyChatMessage firstPush = ReadNextChatPush(harness, "chatbot now push");
            AssertEqual(ChatChannelType.World, firstPush.ChannelType, "channel type is World");
            AssertEqual(true, firstPush.SenderId >= 88_101 && firstPush.SenderId != playerId, "SenderId distinct from player");
            AssertEqual(false, firstPush.NickName?.Contains("[NPC]", StringComparison.OrdinalIgnoreCase) ?? true, "no [NPC] tag in push");
            AssertEqual(true, portraits.Contains(firstPush.Icon), "push icon resolves in HeadPortrait.tsv");

            NotifyChatMessage? otherChannel = WorldChatBot.SendOnce(2, ignoreEnabled: true, rng: new Random(7));
            AssertEqual(true, otherChannel is not null, "channel 2 send created");
            AssertEqual(false, harness.TryReadAvailablePacket("no ch2 leak", out _), "ch2 message did not leak to ch1");

            AssertEqual(true, Run("on").Contains("enabled", StringComparison.Ordinal), "/chatbot on enables");
            NotifyChatMessage? second = WorldChatBot.SendOnce(1, rng: new Random(13));
            AssertEqual(true, second is not null && second.SenderId != otherChannel!.SenderId, "consecutive sends rotate handle");
            NotifyChatMessage secondPush = ReadNextChatPush(harness, "chatbot enabled push");
            AssertEqual(second!.Content, secondPush.Content, "pushed content matches generated line");

            List<ChatData> replay = ChatModule.BuildLoginWorldChatHistory(session);
            AssertEqual(2, replay.Count, "history contains both channel 1 messages");
            AssertEqual(true, replay.All(m => m.SenderId >= 88_101 && !m.NickName.Contains("[NPC]", StringComparison.OrdinalIgnoreCase)), "history preserves player-style metadata");
        }
        finally
        {
            Server.Instance.Sessions.TryRemove(KeyValuePair.Create(session.id, session));
            ChatModule.ClearChannelSelection(playerId);
            ChatModule.ClearWorldChatHistoryForTests();
            WorldChatBot.ResetForTests();
        }

        Console.WriteLine($"Simulated World Chat OK ({WorldChatBot.Personas.Length} handles, {WorldChatBot.SoloLines.Length} lines, {WorldChatBot.Conversations.Length} convs).");
    }

    private static NotifyChatMessage ReadNextChatPush(LoopbackSessionHarness harness, string label)
    {
        for (int idle = 0; idle < 40;)
        {
            if (harness.TryReadAvailablePacket(label, out Packet packet))
            {
                idle = 0;
                if (packet.Type == Packet.ContentType.Push)
                {
                    Packet.Push push = MessagePackSerializer.Deserialize<Packet.Push>(packet.Content);
                    if (push.Name == nameof(NotifyChatMessage))
                        return MessagePackSerializer.Deserialize<NotifyChatMessage>(push.Content);
                }
                continue;
            }
            Thread.Sleep(25);
            idle++;
        }
        throw new TimeoutException($"No NotifyChatMessage push received for {label}.");
    }
}
