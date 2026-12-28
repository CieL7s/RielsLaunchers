using AscNet.GameServer.Handlers;

namespace AscNet.GameServer.Commands
{
    [CommandName("chatbot")]
    internal sealed class ChatBotCommand : Command
    {
        public ChatBotCommand(Session session, string[] args, bool validate = true) : base(session, args, validate) { }

        public override string Help =>
            "Control the offline simulated World Chat (status|on|off|now|emoji|pace <chill|normal|lively>).";

        [Argument(0, @"^(status|on|off|now|emoji|pace)$", "Operation: status, on, off, now, emoji, or pace", ArgumentFlags.Optional | ArgumentFlags.IgnoreCase)]
        string Op { get; set; } = "status";

        [Argument(1, @"^(chill|normal|lively)$", "Pace: chill, normal, or lively (for pace)", ArgumentFlags.Optional | ArgumentFlags.IgnoreCase)]
        string? Value { get; set; }

        public override void Execute()
        {
            string op = string.IsNullOrWhiteSpace(Op) ? "status" : Op.ToLowerInvariant();
            switch (op)
            {
                case "on":
                {
                    WorldChatBot.Enabled = true;
                    (int min, int max) = WorldChatBot.GetIntervalRange();
                    throw new CommandMessageCallbackException(
                        $"Simulated World Chat enabled (pace: {WorldChatBot.Pace}, {min}-{max}s, saved).");
                }
                case "off":
                    WorldChatBot.Enabled = false;
                    throw new CommandMessageCallbackException("Simulated World Chat disabled (saved).");
                case "pace":
                {
                    if (string.IsNullOrWhiteSpace(Value))
                        throw new CommandMessageCallbackException("Usage: /chatbot pace <chill|normal|lively>");
                    WorldChatBot.Pace = Value;
                    (int min, int max) = WorldChatBot.GetIntervalRange();
                    throw new CommandMessageCallbackException(
                        $"Simulated World Chat pace set to {WorldChatBot.Pace} ({min}-{max}s, saved).");
                }
                case "now":
                {
                    int channelId = ChatModule.GetSelectedWorldChannel(session.player.PlayerData.Id);
                    NotifyChatMessage? sent = WorldChatBot.SendOnce(channelId, ignoreEnabled: true);
                    throw new CommandMessageCallbackException(
                        sent is null
                            ? "No active World channel to send to."
                            : $"Sent message from {sent.NickName} to World channel {channelId}.");
                }
                case "emoji":
                {
                    int channelId = ChatModule.GetSelectedWorldChannel(session.player.PlayerData.Id);
                    NotifyChatMessage? sent = WorldChatBot.SendEmojiOnce(channelId, ignoreEnabled: true);
                    throw new CommandMessageCallbackException(
                        sent is null
                            ? "No active World channel to send to."
                            : $"Sent stamp #{sent.Content} from {sent.NickName} to World channel {channelId}.");
                }
                default:
                {
                    (int min, int max) = WorldChatBot.GetIntervalRange();
                    throw new CommandMessageCallbackException(
                        $"Simulated World Chat is {(WorldChatBot.Enabled ? "ON" : "OFF")} | {WorldChatBotAi.StatusLabel} | pace: {WorldChatBot.Pace} ({min}-{max}s) | {WorldChatBot.Personas.Length} handles, {WorldChatBot.SafeEmojiCount} stamps.");
                }
            }
        }
    }
}
