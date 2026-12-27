using AscNet.GameServer.Handlers;

namespace AscNet.GameServer.Commands
{
    [CommandName("chatbot")]
    internal sealed class ChatBotCommand : Command
    {
        public ChatBotCommand(Session session, string[] args, bool validate = true) : base(session, args, validate) { }

        public override string Help =>
            "Control the offline local World Chat NPC bot (status|on|off|now).";

        [Argument(0, @"^(status|on|off|now)$", "Operation: status, on, off, or now", ArgumentFlags.Optional | ArgumentFlags.IgnoreCase)]
        string Op { get; set; } = "status";

        public override void Execute()
        {
            string op = string.IsNullOrWhiteSpace(Op) ? "status" : Op.ToLowerInvariant();
            switch (op)
            {
                case "on":
                    WorldChatBot.Enabled = true;
                    throw new CommandMessageCallbackException(
                        $"World Chat NPC bot enabled (every {WorldChatBot.MinIntervalSeconds}-{WorldChatBot.MaxIntervalSeconds}s, offline only).");
                case "off":
                    WorldChatBot.Enabled = false;
                    throw new CommandMessageCallbackException("World Chat NPC bot disabled.");
                case "now":
                {
                    int channelId = ChatModule.GetSelectedWorldChannel(session.player.PlayerData.Id);
                    NotifyChatMessage? sent = WorldChatBot.SendOnce(channelId, ignoreEnabled: true);
                    throw new CommandMessageCallbackException(
                        sent is null
                            ? "No active World channel to send to."
                            : $"Sent NPC line from {sent.NickName} to World channel {channelId}.");
                }
                default:
                    throw new CommandMessageCallbackException(
                        $"World Chat NPC bot is {(WorldChatBot.Enabled ? "ON" : "OFF")} ({WorldChatBot.Personas.Length} NPCs, {WorldChatBot.MinIntervalSeconds}-{WorldChatBot.MaxIntervalSeconds}s, EN/ID mixed, offline only).");
            }
        }
    }
}
