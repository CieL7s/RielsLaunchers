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
    // --chatbot-only: verifies the offline mixed EN/ID World Chat NPC bot, portrait validity,
    // channel isolation, history replay, non-repeating sends, and /chatbot command controls.
    private static void ValidateWorldChatBot()
    {
        WorldChatBot.ResetForTests();
        ChatModule.ClearWorldChatHistoryForTests();

        HashSet<int> portraits = TableReaderV2.Parse<HeadPortraitTable>().Select(r => r.Id).ToHashSet();
        HashSet<long> senderIds = [];
        bool sawIndonesian = false;
        bool sawEnglish = false;
        foreach (WorldChatBot.Persona persona in WorldChatBot.Personas)
        {
            AssertEqual(true, persona.SenderId >= 88_101, $"synthetic senderId >= 88101: {persona.NickName}");
            AssertEqual(true, senderIds.Add(persona.SenderId), $"unique senderId: {persona.SenderId}");
            AssertEqual(true, persona.NickName.Contains("[NPC]", StringComparison.Ordinal), $"NPC tag present: {persona.NickName}");
            AssertEqual(true, portraits.Contains(persona.PortraitId), $"portrait exists in HeadPortrait.tsv: {persona.PortraitId} ({persona.NickName})");
            AssertEqual(true, persona.Lines.Length >= 3, $"persona has lines: {persona.NickName}");
            foreach (string line in persona.Lines)
            {
                AssertEqual(true, !string.IsNullOrWhiteSpace(line) && !line.TrimStart().StartsWith('/'), $"valid chat line: {line}");
                if (line.Contains("Commandant", StringComparison.Ordinal) && line.Contains("today", StringComparison.OrdinalIgnoreCase))
                    sawEnglish = true;
                if (line.Contains("jangan", StringComparison.OrdinalIgnoreCase) || line.Contains("lagi", StringComparison.OrdinalIgnoreCase))
                    sawIndonesian = true;
            }
        }
        AssertEqual(true, sawEnglish && sawIndonesian, "mixed EN/ID line pool present");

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
            AssertEqual(true, WorldChatBot.SendOnce(1) is null, "disabled bot skips ambient send");

            // /chatbot now sends immediately even while ambient loop is off, and stays on channel 1.
            string nowReply = Run("now");
            AssertEqual(true, nowReply.Contains("World channel 1", StringComparison.Ordinal), $"now reply: {nowReply}");
            NotifyChatMessage firstPush = ReadNextChatPush(harness, "chatbot now push");
            AssertEqual(ChatChannelType.World, firstPush.ChannelType, "channel type is World");
            AssertEqual(true, firstPush.SenderId >= 88_101 && firstPush.SenderId != playerId, "NPC SenderId distinct from player");
            AssertEqual(true, portraits.Contains(firstPush.Icon), "push icon resolves in HeadPortrait.tsv");

            // Sending to channel 2 must not push to a player sitting in channel 1.
            NotifyChatMessage? otherChannel = WorldChatBot.SendOnce(2, ignoreEnabled: true, rng: new Random(7));
            AssertEqual(true, otherChannel is not null, "channel 2 send created");
            AssertEqual(false, harness.TryReadAvailablePacket("no ch2 leak", out _), "ch2 message did not leak to ch1");

            // Re-enable and verify consecutive sends pick distinct personas.
            AssertEqual(true, Run("on").Contains("enabled", StringComparison.Ordinal), "/chatbot on enables");
            NotifyChatMessage? second = WorldChatBot.SendOnce(1, rng: new Random(13));
            AssertEqual(true, second is not null && second.SenderId != otherChannel!.SenderId, "consecutive sends rotate persona");
            NotifyChatMessage secondPush = ReadNextChatPush(harness, "chatbot enabled push");
            AssertEqual(second!.Content, secondPush.Content, "pushed content matches generated line");

            // History preserves synthetic SenderId on replay (BuildLoginWorldChatHistory).
            List<ChatData> replay = ChatModule.BuildLoginWorldChatHistory(session);
            AssertEqual(2, replay.Count, "history contains both channel 1 NPC messages");
            AssertEqual(true, replay.All(m => m.SenderId >= 88_101 && m.NickName.Contains("[NPC]", StringComparison.Ordinal)), "history preserves NPC metadata");
        }
        finally
        {
            Server.Instance.Sessions.TryRemove(KeyValuePair.Create(session.id, session));
            ChatModule.ClearChannelSelection(playerId);
            ChatModule.ClearWorldChatHistoryForTests();
            WorldChatBot.ResetForTests();
        }

        Console.WriteLine($"World Chat NPC bot OK ({WorldChatBot.Personas.Length} NPCs, mixed EN/ID, channel-isolated).");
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
