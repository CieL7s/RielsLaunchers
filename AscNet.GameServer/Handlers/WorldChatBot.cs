using AscNet.Common.Util;
using AscNet.Table.V2.share.headportrait;

namespace AscNet.GameServer.Handlers
{
    // AscNet local policy: 100% offline simulated World Chat (mixed EN/ID player-style banter).
    // Uses fictional handles and reserved synthetic SenderIds (88101..88116); never connects online.
    internal static class WorldChatBot
    {
        internal sealed record Persona(long SenderId, string NickName, int PortraitId, int HeadFrameId, string GuildName);
        internal sealed record ConvLine(int PersonaIndex, string Text);

        internal const int MinIntervalSeconds = 18;
        internal const int MaxIntervalSeconds = 55;
        private const int FirstDelayMinSeconds = 6;
        private const int FirstDelayMaxSeconds = 12;
        private const int FallbackPortraitId = 9010102;

        internal static readonly Persona[] Personas =
        [
            new(88_101, "KuroKopi",   9_011_043, 9_090_008, "KopiSusu"),
            new(88_102, "Shiroi",     9_011_018, 9_090_015, "BabylonCafe"),
            new(88_103, "Rei_99",     9_011_027, 0,         ""),
            new(88_104, "Bintang",    9_011_029, 9_090_010, "NightShift"),
            new(88_105, "Vex",        9_011_016, 9_090_012, "RavenNest"),
            new(88_106, "Natsuha",    9_010_402, 0,         "AegisID"),
            new(88_107, "Raka",       9_011_023, 9_090_009, "KopiSusu"),
            new(88_108, "Sora",       9_011_025, 9_090_016, "BabylonCafe"),
            new(88_109, "Tama",       9_011_019, 9_090_019, ""),
            new(88_110, "Mizu",       9_011_008, 0,         "NightShift"),
            new(88_111, "Cael",       9_011_031, 9_090_011, ""),
            new(88_112, "Deka",       9_011_002, 9_090_014, "AegisID"),
            new(88_113, "Yume",       9_011_037, 9_090_020, "BabylonCafe"),
            new(88_114, "Akira",      9_011_047, 9_090_013, "RavenNest"),
            new(88_115, "Hazel",      9_010_802, 0,         ""),
            new(88_116, "NekoByte",   9_010_602, 9_090_018, "KopiSusu"),
        ];

        internal static readonly string[] SoloLines =
        [
            "baru login, serum udah penuh lagi wkwk",
            "anyone done with wz yet? skor gw stuck",
            "coating baru keren parah sih, bingung mau pake yang mana",
            "man I love the lobby bgm, chill banget",
            "kelar daily tinggal rebahan",
            "ppc minggu ini bosnya lumayan rese ya",
            "just hit pity again... pain",
            "parry window di boss ini tipis banget anjir",
            "ada yang lagi baca story chapter terbaru?",
            "bruh I forgot to claim dailies before reset",
            "team lightning berasa paling enak dipake buat spam",
            "gacha hari ini lumayan lah, gak ampas amat",
            "anyone else just sit in the lobby listening to music?",
            "weapon reso slot 3 paling worth apa biasanya?",
            "serum check, jangan sampe cap",
            "ngulang stage 3x gara gara telat dodge wkwk",
            "Pyroath animations still look insane ngl",
            "malam ini sepi amat, pada push warzone ya",
            "finally cleared the challenge stage with 1 hp left",
            "memory build udah beres tinggal overclock doang",
            "lag dikit pas ulti rame, tapi masih aman",
            "story pgr emang gak ada obat sih kalau udah masuk arc berat",
            "farming cogs never ends...",
            "ganti karakter di lobby sambil dengerin voiceline dulu",
            "good morning, hope everyone's pulls go well today",
            "malem guys, baru beres kerja nih",
            "try running ice team, surprisingly smooth",
            "suka banget sama desain UI versi ini, bersih banget",
            "bro my fingers hurt after that boss rush",
            "jangan lupa cek shop mingguan sebelum reset",
        ];

        internal static readonly ConvLine[][] Conversations =
        [
            [
                new(0, "gacha hari ini ampas banget anjir"),
                new(3, "wkwk sama, 60 pull baru keluar"),
                new(1, "at least guaranteed sih, semangat"),
            ],
            [
                new(4, "anyone else stuck on PPC hell boss?"),
                new(11, "coba hafalin pola serangannya dulu, 2x retry biasanya dapet"),
                new(4, "ok noted, thanks bro"),
            ],
            [
                new(6, "coating mana yang paling bagus menurut kalian?"),
                new(12, "gw suka yang gelap sih, keliatan clean di combat"),
                new(8, "agree, efek skill nya juga lebih mantep"),
            ],
            [
                new(9, "baru kelar baca story tadi malam"),
                new(7, "gimana? aman nggak mental?"),
                new(9, "gak aman wkwk tapi bagus banget"),
            ],
            [
                new(5, "malem guys, ada yang masih aktif?"),
                new(15, "yo, lagi kelarin weekly doang"),
                new(2, "same, just chilling in lobby"),
            ],
            [
                new(10, "bro dodge button feels like a suggestion sometimes"),
                new(13, "skill issue wkwk"),
                new(10, "fair enough lmao"),
            ],
            [
                new(14, "cogs abis lagi gara gara upgrade memory"),
                new(0, "classic pgr experience"),
                new(6, "farm dulu bentar, cepet kok"),
            ],
            [
                new(1, "bgm lobby kalian pake yang mana?"),
                new(8, "yang tenang sih, enak buat afk"),
                new(12, "sama, vibes nya dapet banget"),
            ],
        ];

        private static readonly string[] ReplyGreeting =
        [
            "halo! lagi push apa nih?",
            "yo, welcome back",
            "hai hai, santai aja di sini",
            "hey, baru login juga?",
        ];

        private static readonly string[] ReplyGacha =
        [
            "semoga wangi ya pull nya",
            "gacha emang gitu, tahan sampai pity wkwk",
            "good luck! jangan lupa sisain bc",
            "udah keluar belum? kalau belum sabar dikit",
        ];

        private static readonly string[] ReplyCombat =
        [
            "coba rotasi qte lebih rapet, biasanya langsung naik skornya",
            "stage itu lumayan ngeselin emang, hafalin animasi parry nya",
            "nah relatable, retry bentar pasti dapet",
            "nice, keep pushing!",
        ];

        private static readonly string[] ReplyStory =
        [
            "enjoy story nya, arc nya makin mantep ke belakang",
            "siapin tisu dikit wkwk",
            "lore nya dalem banget sih, worth dibaca pelan-pelan",
        ];

        private static readonly string[] ReplyCoating =
        [
            "drip check passed",
            "coating itu emang susah milih, keren semua",
            "nice pick, efek skill nya juga oke",
        ];

        private static readonly string[] ReplyGeneric =
        [
            "wkwk bener juga",
            "relate sih",
            "fair enough",
            "mantap",
            "nice, have fun!",
            "iyalah gas aja",
        ];

        private static readonly Lazy<HashSet<int>> ValidPortraits = new(() =>
            TableReaderV2.Parse<HeadPortraitTable>().Select(row => row.Id).ToHashSet());

        private static readonly object StateLock = new();
        private static int _lastPersonaIndex = -1;
        private static int _lastSoloIndex = -1;
        private static int _lastConvIndex = -1;
        private static long _lastReplyTickMs;
        private static volatile bool _enabled = Common.Common.config.WorldChatBot;
        private static CancellationTokenSource? _cts;
        private static Task? _loopTask;

        public static bool Enabled
        {
            get => _enabled;
            set => _enabled = value;
        }

        public static bool IsRunning
        {
            get
            {
                lock (StateLock)
                    return _cts is not null;
            }
        }

        public static void Start()
        {
            lock (StateLock)
            {
                if (_cts is not null)
                    return;
                _enabled = Common.Common.config.WorldChatBot;
                CancellationTokenSource cts = new();
                _cts = cts;
                _loopTask = Task.Run(() => RunLoopAsync(cts.Token));
            }
        }

        public static void Stop()
        {
            CancellationTokenSource? cts;
            lock (StateLock)
            {
                cts = _cts;
                _cts = null;
                _loopTask = null;
            }
            if (cts is null)
                return;
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
            cts.Dispose();
        }

        internal static void ResetForTests()
        {
            Stop();
            lock (StateLock)
            {
                _lastPersonaIndex = -1;
                _lastSoloIndex = -1;
                _lastConvIndex = -1;
                _lastReplyTickMs = 0;
            }
            _enabled = true;
        }

        internal static int ResolveIcon(int portraitId) =>
            ValidPortraits.Value.Contains(portraitId) ? portraitId : FallbackPortraitId;

        internal static int ResolveFrame(int frameId) =>
            frameId > 0 && ValidPortraits.Value.Contains(frameId) ? frameId : 0;

        internal static NotifyChatMessage CreatePacket(Persona persona, string content) => new()
        {
            MessageId = 0,
            ChannelType = ChatChannelType.World,
            MsgType = ChatMsgType.Normal,
            SenderId = persona.SenderId,
            Icon = ResolveIcon(persona.PortraitId),
            HeadFrameId = ResolveFrame(persona.HeadFrameId),
            CreateTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            NickName = persona.NickName,
            GuildName = persona.GuildName,
            Content = content
        };

        internal static NotifyChatMessage BuildSoloMessage(Random? rng = null)
        {
            rng ??= Random.Shared;
            Persona persona;
            string line;
            lock (StateLock)
            {
                int personaIdx = rng.Next(Personas.Length);
                if (Personas.Length > 1 && personaIdx == _lastPersonaIndex)
                    personaIdx = (personaIdx + 1 + rng.Next(Personas.Length - 1)) % Personas.Length;
                _lastPersonaIndex = personaIdx;
                persona = Personas[personaIdx];

                int lineIdx = rng.Next(SoloLines.Length);
                if (SoloLines.Length > 1 && lineIdx == _lastSoloIndex)
                    lineIdx = (lineIdx + 1 + rng.Next(SoloLines.Length - 1)) % SoloLines.Length;
                _lastSoloIndex = lineIdx;
                line = SoloLines[lineIdx];
            }
            return CreatePacket(persona, line);
        }

        internal static NotifyChatMessage BuildReplyMessage(string? playerContent, Random? rng = null)
        {
            rng ??= Random.Shared;
            string lower = (playerContent ?? string.Empty).ToLowerInvariant();
            string[] pool =
                ContainsAny(lower, "halo", "hai", "hi", "hello", "yo", "pagi", "siang", "sore", "malem", "malam", "sup")
                    ? ReplyGreeting
                : ContainsAny(lower, "gacha", "pull", "pity", "banner", "draw", "bc", "ampas", "wangi", "rate")
                    ? ReplyGacha
                : ContainsAny(lower, "wz", "warzone", "ppc", "boss", "stage", "parry", "dodge", "build", "mem", "weapon", "hard", "susah", "lag")
                    ? ReplyCombat
                : ContainsAny(lower, "story", "lore", "chapter", "arc", "cerita")
                    ? ReplyStory
                : ContainsAny(lower, "coating", "skin", "outfit", "drip")
                    ? ReplyCoating
                : ReplyGeneric;

            Persona persona;
            lock (StateLock)
            {
                int personaIdx = rng.Next(Personas.Length);
                if (Personas.Length > 1 && personaIdx == _lastPersonaIndex)
                    personaIdx = (personaIdx + 1 + rng.Next(Personas.Length - 1)) % Personas.Length;
                _lastPersonaIndex = personaIdx;
                persona = Personas[personaIdx];
            }
            return CreatePacket(persona, pool[rng.Next(pool.Length)]);
        }

        private static bool ContainsAny(string text, params string[] terms)
        {
            foreach (string term in terms)
            {
                if (text.Contains(term, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        internal static void OnPlayerWorldMessage(int channelId, string? content)
        {
            CancellationToken? token;
            lock (StateLock)
            {
                if (_cts is null || !_enabled)
                    return;
                long now = Environment.TickCount64;
                if (_lastReplyTickMs != 0 && now - _lastReplyTickMs < 4_000)
                    return;
                _lastReplyTickMs = now;
                token = _cts.Token;
            }

            if (string.IsNullOrWhiteSpace(content) || content.TrimStart().StartsWith('/'))
                return;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(Random.Shared.Next(2, 6)), token.Value);
                    if (!_enabled || token.Value.IsCancellationRequested)
                        return;
                    ChatModule.PublishBotWorldChat(channelId, BuildReplyMessage(content));
                }
                catch
                {
                }
            });
        }

        internal static NotifyChatMessage? SendOnce(int? channelId = null, bool ignoreEnabled = false, Random? rng = null)
        {
            if (!ignoreEnabled && !_enabled)
                return null;

            List<int> channels = channelId is int target
                ? [target]
                : ChatModule.GetActiveWorldChannels();
            if (channels.Count == 0)
                return null;

            NotifyChatMessage message = BuildSoloMessage(rng);
            foreach (int ch in channels)
                ChatModule.PublishBotWorldChat(ch, message);
            return message;
        }

        private static async Task SendConversationAsync(CancellationToken token)
        {
            List<int> channels = ChatModule.GetActiveWorldChannels();
            if (channels.Count == 0)
                return;

            ConvLine[] script;
            lock (StateLock)
            {
                int idx = Random.Shared.Next(Conversations.Length);
                if (Conversations.Length > 1 && idx == _lastConvIndex)
                    idx = (idx + 1 + Random.Shared.Next(Conversations.Length - 1)) % Conversations.Length;
                _lastConvIndex = idx;
                script = Conversations[idx];
            }

            for (int i = 0; i < script.Length; i++)
            {
                if (i > 0)
                    await Task.Delay(TimeSpan.FromSeconds(Random.Shared.Next(3, 8)), token);
                if (!_enabled || token.IsCancellationRequested)
                    return;
                ConvLine step = script[i];
                NotifyChatMessage message = CreatePacket(Personas[step.PersonaIndex], step.Text);
                foreach (int ch in channels)
                    ChatModule.PublishBotWorldChat(ch, message);
            }
        }

        private static async Task RunLoopAsync(CancellationToken token)
        {
            int nextDelay = Random.Shared.Next(FirstDelayMinSeconds, FirstDelayMaxSeconds + 1);
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(nextDelay), token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                try
                {
                    if (_enabled)
                    {
                        if (Random.Shared.Next(100) < 45)
                            await SendConversationAsync(token);
                        else
                            SendOnce();
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    // Keep the ambient loop alive if a session drops mid-push.
                }

                nextDelay = Random.Shared.Next(MinIntervalSeconds, MaxIntervalSeconds + 1);
            }
        }
    }
}
