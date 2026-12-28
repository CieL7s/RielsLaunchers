using AscNet.Common.Database;
using AscNet.Common.Util;
using AscNet.GameServer;
using AscNet.GameServer.Commands;
using AscNet.GameServer.Handlers;
using AscNet.Table.V2.share.chat;
using AscNet.Table.V2.share.headportrait;
using MessagePack;

namespace AscNet.Test;

internal partial class Program
{
    // --chatbot-only: verifies offline mixed EN/ID player-style simulated World Chat v2:
    // handles/portraits/frames/guilds, dynamic non-static lines, time-of-day lines, emoji stamps,
    // multi-turn convs, keyword/emoji replies, pace settings, channel isolation, history, and /chatbot.
    private static void ValidateWorldChatBot()
    {
        WorldChatBot.ResetForTests();
        ChatModule.ClearWorldChatHistoryForTests();

        HashSet<int> portraits = TableReaderV2.Parse<HeadPortraitTable>().Select(r => r.Id).ToHashSet();
        HashSet<int> emojis = TableReaderV2.Parse<EmojiTable>().Where(r => r.TimeLimitType == 1).Select(r => r.Id).ToHashSet();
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
            AssertEqual(true, portraits.Contains(persona.PortraitId), $"portrait exists: {persona.PortraitId} ({persona.NickName})");
            if (persona.HeadFrameId > 0)
            {
                sawFrame = true;
                AssertEqual(true, portraits.Contains(persona.HeadFrameId), $"frame exists: {persona.HeadFrameId} ({persona.NickName})");
            }
            if (!string.IsNullOrEmpty(persona.GuildName))
                sawGuild = true;
        }
        AssertEqual(true, sawFrame && sawGuild, "variety of frames and guilds");
        AssertEqual(true, WorldChatBot.SafeEmojiCount >= 100, $"rich emoji pool: {WorldChatBot.SafeEmojiCount}");
        AssertEqual(true, WorldChatBot.SoloLines.Length >= 60, $"rich solo pool: {WorldChatBot.SoloLines.Length}");
        AssertEqual(true, WorldChatBot.Conversations.Length >= 15, $"rich conv pool: {WorldChatBot.Conversations.Length}");
        AssertEqual(true, WorldChatBot.Conversations.Any(c => c.Any(s => s.EmojiId > 0)), "conversations include emoji stamps");
        foreach (WorldChatBot.ConvStep[] conv in WorldChatBot.Conversations)
        {
            AssertEqual(true, conv.Length >= 2, "conv has >= 2 turns");
            foreach (WorldChatBot.ConvStep step in conv)
            {
                AssertEqual(true, step.PersonaIndex >= 0 && step.PersonaIndex < WorldChatBot.Personas.Length, "valid conv persona");
                if (step.EmojiId > 0)
                    AssertEqual(true, emojis.Contains(step.EmojiId), $"conv emoji valid in Emoji.tsv: {step.EmojiId}");
                else
                    AssertEqual(true, !string.IsNullOrWhiteSpace(step.Text) && !step.Text.TrimStart().StartsWith('/'), "valid conv text");
            }
        }

        // Dynamic generator produces varied non-repeating messages across distinct calls.
        HashSet<string> generated = [];
        for (int i = 0; i < 20; i++)
            generated.Add(WorldChatBot.BuildSoloMessage(new Random(100 + i), localHour: i % 24).Content ?? string.Empty);
        AssertEqual(true, generated.Count >= 12, $"dynamic variety across 20 calls: {generated.Count}");

        // Keyword & emoji reply routing produces appropriate responses.
        NotifyChatMessage greet = WorldChatBot.BuildReplyMessage("halo semua", ChatMsgType.Normal, new Random(1));
        NotifyChatMessage gacha = WorldChatBot.BuildReplyMessage("pity gw ampas", ChatMsgType.Normal, new Random(2));
        NotifyChatMessage sleep = WorldChatBot.BuildReplyMessage("ngantuk banget mau bobok", ChatMsgType.Normal, new Random(3));
        NotifyChatMessage stampReply = WorldChatBot.BuildReplyMessage("11000016", ChatMsgType.Emoji, new Random(4));
        AssertEqual(true, greet.Content != gacha.Content && gacha.Content != sleep.Content, "distinct keyword replies");
        AssertEqual(ChatMsgType.Emoji, stampReply.MsgType, "emoji input triggers emoji reply");
        AssertEqual(true, int.TryParse(stampReply.Content, out int replyEid) && emojis.Contains(replyEid), "emoji reply id exists in Emoji.tsv");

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
            AssertEqual(true, Run("pace", "lively").Contains("lively", StringComparison.Ordinal), "/chatbot pace lively");
            AssertEqual((8, 22), WorldChatBot.GetIntervalRange(), "lively pace interval");
            AssertEqual(true, Run("pace", "chill").Contains("chill", StringComparison.Ordinal), "/chatbot pace chill");
            AssertEqual((45, 110), WorldChatBot.GetIntervalRange(), "chill pace interval");
            AssertEqual(true, Run("off").Contains("disabled", StringComparison.Ordinal), "/chatbot off disables");
            AssertEqual(true, WorldChatBot.SendOnce(1) is null, "disabled chat skips ambient send");

            string nowReply = Run("now");
            AssertEqual(true, nowReply.Contains("World channel 1", StringComparison.Ordinal), $"now reply: {nowReply}");
            NotifyChatMessage firstPush = ReadNextChatPush(harness, "chatbot now push");
            AssertEqual(ChatMsgType.Normal, firstPush.MsgType, "text msg type");
            AssertEqual(true, portraits.Contains(firstPush.Icon), "push icon valid");

            string emojiReply = Run("emoji");
            AssertEqual(true, emojiReply.Contains("stamp #", StringComparison.Ordinal), $"emoji reply: {emojiReply}");
            NotifyChatMessage emojiPush = ReadNextChatPush(harness, "chatbot emoji push");
            AssertEqual(ChatMsgType.Emoji, emojiPush.MsgType, "emoji msg type");
            AssertEqual(true, int.TryParse(emojiPush.Content, out int sentEid) && emojis.Contains(sentEid), "sent stamp valid in Emoji.tsv");

            NotifyChatMessage? otherChannel = WorldChatBot.SendOnce(2, ignoreEnabled: true, rng: new Random(7));
            AssertEqual(true, otherChannel is not null, "channel 2 send created");
            AssertEqual(false, harness.TryReadAvailablePacket("no ch2 leak", out _), "ch2 message did not leak to ch1");

            AssertEqual(true, Run("on").Contains("enabled", StringComparison.Ordinal), "/chatbot on enables");
            NotifyChatMessage? second = WorldChatBot.SendOnce(1, rng: new Random(13));
            AssertEqual(true, second is not null && second.SenderId != otherChannel!.SenderId, "recent persona avoided");
            NotifyChatMessage secondPush = ReadNextChatPush(harness, "chatbot enabled push");
            AssertEqual(second!.Content, secondPush.Content, "pushed content matches generated line");

            List<ChatData> replay = ChatModule.BuildLoginWorldChatHistory(session);
            AssertEqual(3, replay.Count, "history contains text, emoji, and second text");
            AssertEqual(true, replay.Any(m => m.MsgType == ChatMsgType.Emoji), "history preserves emoji message");
            AssertEqual(true, replay.All(m => m.SenderId >= 88_101), "history preserves synthetic SenderIds");

            AssertEqual(false, WorldChatBotAi.IsEnabled, "AI backend stays off without ASCNET_AI_CHAT=1");
            AssertEqual(
                "halo juga!",
                WorldChatBotAi.ExtractContent("{\"choices\":[{\"message\":{\"content\":\"halo juga!\"}}]}data: [DONE]"),
                "ExtractContent strips trailing SSE DONE marker");
            AssertEqual(
                "gas wz",
                WorldChatBotAi.ExtractContent("data: {\"choices\":[{\"delta\":{\"content\":\"gas \"}}]}\ndata: {\"choices\":[{\"delta\":{\"content\":\"wz\"}}]}\ndata: [DONE]"),
                "ExtractContent joins SSE delta chunks");
            AssertEqual("clean text", WorldChatBotAi.SanitizeSingleLine("  \"**clean\ntext**\"  "), "SanitizeSingleLine cleans markdown and quotes");
            AssertEqual("halo!", WorldChatBotAi.ExtractContent("{\"choices\":[{\"message\":{\"content\":\"<think>hmm</think>halo!\"}}]}"), "ExtractContent strips think tags");
            AssertEqual(WorldChatBot.Personas.Length, WorldChatBotAi.PersonaProfileCount, "every persona has a profile");
        }
        finally
        {
            Server.Instance.Sessions.TryRemove(KeyValuePair.Create(session.id, session));
            ChatModule.ClearChannelSelection(playerId);
            ChatModule.ClearWorldChatHistoryForTests();
            WorldChatBot.ResetForTests();
        }

        Console.WriteLine($"Simulated World Chat v2 OK ({WorldChatBot.Personas.Length} handles, {WorldChatBot.SoloLines.Length} lines, {WorldChatBot.Conversations.Length} convs, {WorldChatBot.SafeEmojiCount} stamps).");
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
