using AscNet.GameServer.Handlers;

namespace AscNet.GameServer.Commands
{
    [CommandName("skipguide")]
    internal sealed class SkipGuideCommand : Command
    {
        public SkipGuideCommand(Session session, string[] args, bool validate = true) : base(session, args, validate) { }

        public override string Help =>
            "Skip UI tutorials for a specific game mode (warzone, ppc, theatre, stronghold, dorm, guild, or all). " +
            "Leaves novice, reward-bearing, BigWorld, story, and combat tutorials untouched.";

        [Argument(0, @"^(warzone|ppc|theatre|stronghold|dorm|guild|all)$", "Mode: warzone, ppc, theatre, stronghold, dorm, guild, or all", ArgumentFlags.IgnoreCase)]
        string Mode { get; set; } = string.Empty;

        public override void Execute()
        {
            string mode = Mode.ToLowerInvariant();
            List<int> added = GuideModule.SkipModeGuides(session.player, mode);
            if (added.Count > 0)
            {
                session.player.SaveChecked();
                foreach (int id in added)
                    session.SendPush(new NotifyGuide { GuideGroupId = id });
            }
            throw new CommandMessageCallbackException(
                added.Count == 0
                    ? $"No remaining {mode} UI tutorials to skip."
                    : $"Skipped {added.Count} {mode} UI tutorial(s). Story, combat, novice, and reward guides untouched.");
        }
    }
}
