using System.Text;
using System.Text.Json;
using AscNet.Common.Util;
using AscNet.Table.V2.share.chat;
using AscNet.Table.V2.share.headportrait;

namespace AscNet.GameServer.Handlers
{
    // AscNet local policy: 100% offline simulated World Chat (mixed EN/ID player-style banter + PGR stamps).
    // Uses fictional handles and reserved synthetic SenderIds (88101..88124); never connects online.
    internal static class WorldChatBot
    {
        internal sealed record Persona(long SenderId, string NickName, int PortraitId, int HeadFrameId, string GuildName);
        internal sealed record ConvStep(int PersonaIndex, string? Text = null, int EmojiId = 0);
        internal sealed record BotState(bool Enabled, string Pace);

        private const int FirstDelayMinSeconds = 4;
        private const int FirstDelayMaxSeconds = 9;
        private const int FallbackPortraitId = 9_010_102;
        private const int FallbackEmojiId = 11_000_001;
        private const string StateFileName = "Configs/chatbot_state.json";

        private static readonly UTF8Encoding Utf8NoBom = new(false);

        internal static readonly Persona[] Personas =
        [
            new(88_101, "KuroKopi",    9_011_043, 9_090_008, "KopiSusu"),
            new(88_102, "Shiroi",      9_011_018, 9_090_015, "BabylonCafe"),
            new(88_103, "Rei_99",      9_011_027, 0,         ""),
            new(88_104, "Bintang",     9_011_029, 9_090_010, "NightShift"),
            new(88_105, "Vex",         9_011_016, 9_090_012, "RavenNest"),
            new(88_106, "Natsuha",     9_010_402, 0,         "AegisID"),
            new(88_107, "Raka",        9_011_023, 9_090_009, "KopiSusu"),
            new(88_108, "Sora",        9_011_025, 9_090_016, "BabylonCafe"),
            new(88_109, "Tama",        9_011_019, 9_090_019, ""),
            new(88_110, "Mizu",        9_011_008, 0,         "NightShift"),
            new(88_111, "Cael",        9_011_031, 9_090_011, ""),
            new(88_112, "Deka",        9_011_002, 9_090_014, "AegisID"),
            new(88_113, "Yume",        9_011_037, 9_090_020, "BabylonCafe"),
            new(88_114, "Akira",       9_011_047, 9_090_013, "RavenNest"),
            new(88_115, "Hazel",       9_010_802, 0,         ""),
            new(88_116, "NekoByte",    9_010_602, 9_090_018, "KopiSusu"),
            new(88_117, "Fajar",       9_010_104, 0,         "AegisID"),
            new(88_118, "KiraMizu",    9_010_702, 9_090_008, "NightShift"),
            new(88_119, "Ocha",        9_010_202, 0,         ""),
            new(88_120, "Zeth",        9_010_302, 9_090_012, "RavenNest"),
            new(88_121, "Mikael",      9_011_005, 9_090_010, ""),
            new(88_122, "Rina_ID",     9_010_501, 9_090_015, "KopiSusu"),
            new(88_123, "AoiSen",      9_010_103, 9_090_019, "BabylonCafe"),
            new(88_124, "Daren",       9_010_901, 0,         ""),
        ];

        private static readonly int[] MoodGreeting = [11_000_016, 11_000_026, 11_000_084, 11_000_353, 11_000_365];
        private static readonly int[] MoodHappy = [11_000_016, 11_000_027, 11_000_081, 11_000_082, 11_000_088, 11_000_355, 11_000_359];
        private static readonly int[] MoodSad = [11_000_010, 11_000_018, 11_000_089, 11_000_090, 11_000_101, 11_000_108, 11_000_113];
        private static readonly int[] MoodBattle = [11_000_009, 11_000_104, 11_000_105, 11_000_106, 11_000_111, 11_000_112, 11_000_362];
        private static readonly int[] MoodSleepy = [11_000_024, 11_000_094, 11_000_109, 11_000_110, 11_000_363];
        private static readonly int[] MoodMeme = [11_000_017, 11_000_079, 11_000_091, 11_000_093, 11_000_348, 11_000_358, 11_000_364];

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
            "try running ice team, surprisingly smooth",
            "suka banget sama desain UI versi ini, bersih banget",
            "bro my fingers hurt after that boss rush",
            "jangan lupa cek shop mingguan sebelum reset",
            "baru sadar dorm belum di-pat hari ini",
            "Babylonia cafe music hits different while afk",
            "norman cloud island is brutal if you forget buffs",
            "semangat yang lagi nabung bc, tahan godaan banner",
            "Crimson Weave sfx never gets old fr",
            "paling males kalo orb merah gak keluar pas butuh burst",
            "is it just me or are the new boss telegraphs way cleaner?",
            "gw cuma niat buka game 5 menit, tau-tau udah sejam",
            "anyone tried the new affix team rotation yet?",
            "abis baca chapter kemaren masih kepikiran sampe sekarang",
            "kadang lebih seru foto-foto di lobby daripada grinding",
            "weapon banner pity feels so much kinder than debut sometimes",
            "jangan lupa tuker voucher minggu ini sebelum hangus",
            "finally rolled a clean 15 atk resonance, today is good",
            "kalau lagi bosen biasanya muterin Kuroro Cafe bentar",
            "dark team burst window is so satisfying when it clicks",
            "tangan pegel banget abis retry PPC biar naik bracket",
            "lowkey want more slice-of-life events between heavy chapters",
            "baru ganti bgm lobby, langsung betah diem doang",
            "inget istirahat mata guys kalau udah main kelamaan",
            "RNG memory resonance beneran nguji kesabaran",
            "salah pencet ulti pas boss lagi invuln, classic moment",
            "Stigmata coat physics still go crazy",
            "habis beres story rasanya butuh secangkir teh anget",
            "anyone still running older frames just for fun?",
            "Alpha's dodge timing finally clicked for me today",
            "semoga pull berikutnya gak nyentuh hard pity lagi",
            "clash reflection lumayan santai buat pemanasan jari",
            "gw suka banget detail ekspresi karakter pas ngobrol di lobi",
            "kalo boss udah mulai fase 2 langsung mode serius",
            "reminder: check your guild check-in too",
            "nyobain build aneh tapi ternyata lumayan kenceng clear-nya",
            "this game's soundtrack has zero skips ngl",
            "udah lama gak mampir ke Babylonia, ternyata banyak yang baru",
            "kadang cuma login buat dengerin voiceline favorit terus cabut",
            "selesai overclock 1 set rasanya lega parah",
            "hope everyone's runs are smooth today",
        ];

        private static readonly string[] MorningLines =
        [
            "pagi guys, jangan lupa ngopi dulu sebelum daily",
            "morning! serum check before heading out",
            "baru bangun langsung cek game, udah kebiasaan wkwk",
            "good morning, hope today's pulls go well",
        ];

        private static readonly string[] AfternoonLines =
        [
            "siang semuanya, panas banget di luar mending ngadem di Babylonia",
            "lunch break quick dailies check",
            "siang guys, udah kelar makan siang belum?",
            "quick afternoon wz run before getting back to work",
        ];

        private static readonly string[] EveningLines =
        [
            "sore guys, santai bentar habis aktivitas",
            "evening vibes in the lobby feel so calm",
            "pulang langsung rebahan sambil buka PGR",
            "sore-sore enak nih lanjut baca story pelan-pelan",
        ];

        private static readonly string[] NightLines =
        [
            "malem guys, baru beres kerja nih",
            "night shift PGR crew checking in",
            "malem ini vibes BGM lobby cocok banget buat santai",
            "late evening boss practice before bed",
        ];

        private static readonly string[] LateNightLines =
        [
            "belum tidur juga nih? sama wkwk",
            "3am Babylonia hits different ngl",
            "begadang dikit kelarin chapter sebelum bobok",
            "mata udah sepet tapi tanggung 1 stage lagi",
        ];

        private static readonly string[] TplOpeners =
            ["", "", "btw ", "eh ", "ngl ", "bruh ", "jir ", "serius deh ", "lowkey ", "tbh "];
        private static readonly string[] TplSubjects =
            ["Warzone", "PPC", "Norman", "Clash Reflection", "Recitativo", "story chapter ini", "boss fase 2", "weapon banner", "memory reso", "overclock", "serum", "coating baru", "Babylonia Cafe", "BGM lobi", "tim lightning", "tim ice", "tim fire", "tim dark", "tim physical"];
        private static readonly string[] TplVerbs =
            ["hari ini berasa seru banget", "bikin nagih parah", "lumayan bikin keringet dingin", "clean banget kalau rotasinya pas", "emang butuh sabar sih", "feels so smooth today", "is actually super fun", "hits different tonight", "bikin lupa waktu terus", "lumayan ngeselin kalau salah timing", "worth it banget buat dicoba"];
        private static readonly string[] TplTails =
            ["", "", " wkwk", " fr", " ngl", " sih", " siapa sama?", " sumpah", " haha", " tbh"];

        internal static readonly ConvStep[][] Conversations =
        [
            [
                new(0, "gacha hari ini ampas banget anjir"),
                new(3, "wkwk sama, 60 pull baru keluar"),
                new(1, "at least guaranteed sih, semangat"),
                new(1, EmojiId: 11_000_088),
            ],
            [
                new(4, "anyone else stuck on PPC hell boss?"),
                new(11, "coba hafalin pola serangannya dulu, 2x retry biasanya dapet"),
                new(4, "ok noted, thanks bro"),
                new(11, EmojiId: 11_000_009),
            ],
            [
                new(6, "coating mana yang paling bagus menurut kalian?"),
                new(12, "gw suka yang gelap sih, keliatan clean di combat"),
                new(8, "agree, efek skill nya juga lebih mantep"),
                new(6, EmojiId: 11_000_355),
            ],
            [
                new(9, "baru kelar baca story tadi malam"),
                new(7, "gimana? aman nggak mental?"),
                new(9, "gak aman wkwk tapi bagus banget"),
                new(7, EmojiId: 11_000_101),
            ],
            [
                new(5, "malem guys, ada yang masih aktif?"),
                new(15, "yo, lagi kelarin weekly doang"),
                new(2, "same, just chilling in lobby"),
                new(5, EmojiId: 11_000_353),
            ],
            [
                new(10, "bro dodge button feels like a suggestion sometimes"),
                new(13, "skill issue wkwk"),
                new(10, "fair enough lmao"),
                new(13, EmojiId: 11_000_111),
            ],
            [
                new(14, "cogs abis lagi gara gara upgrade memory"),
                new(0, "classic pgr experience"),
                new(6, "farm dulu bentar, cepet kok"),
                new(14, EmojiId: 11_000_017),
            ],
            [
                new(1, "bgm lobby kalian pake yang mana?"),
                new(8, "yang tenang sih, enak buat afk"),
                new(12, "sama, vibes nya dapet banget"),
                new(1, EmojiId: 11_000_094),
            ],
            [
                new(16, "tadi ulti kepencet pas boss lagi lari jauh"),
                new(17, "pain paling nyata di pgr"),
                new(19, "langsung restart aja daripada malu sendiri wkwk"),
                new(16, EmojiId: 11_000_090),
            ],
            [
                new(20, "who's your favorite frame to play solo?"),
                new(21, "Alpha Crimson Weave sih, berasa cepet banget"),
                new(22, "Pyroath atau Hyperreal buat gw, efeknya gila"),
                new(20, EmojiId: 11_000_104),
            ],
            [
                new(18, "udah pada makan belum?"),
                new(23, "baru mau cari makan nih, laper banget"),
                new(18, "jangan lupa minum air juga ya"),
                new(18, EmojiId: 11_000_359),
            ],
            [
                new(2, "trying to roll one last atk reso slot"),
                new(14, "famous last words"),
                new(2, "welp... def +15 again"),
                new(14, EmojiId: 11_000_018),
            ],
            [
                new(11, "ada yang nyadar detail hujan di lobi baru nggak?"),
                new(1, "iyaa! keren banget buat screenshot"),
                new(22, "bisa diem 10 menit cuma lihatin animasinya"),
            ],
            [
                new(17, "is it just me or time flies when doing story?"),
                new(9, "bener banget, tau-tau udah tengah malam"),
                new(17, EmojiId: 11_000_024),
            ],
            [
                new(7, "jangan lupa klaim dorm gift hari ini"),
                new(5, "eh bener juga, hampir lupa"),
                new(7, EmojiId: 11_000_084),
            ],
            [
                new(13, "siapa yang lagi push warzone hari ini?"),
                new(21, "gw lagi coba naik skor dikit, kurang 50k"),
                new(13, "gas, rotasi qte rapi pasti tembus"),
                new(21, EmojiId: 11_000_112),
            ],
            [
                new(15, "baru selesai overclock, dompet langsung nangis"),
                new(0, "pgr ekonomi simulasi wkwk"),
                new(15, EmojiId: 11_000_101),
            ],
            [
                new(23, "halo semua, baru masuk nih"),
                new(19, "yo welcome, santai aja"),
                new(12, EmojiId: 11_000_026),
            ],
        ];

        private static readonly string[] ReplyGreeting =
        [
            "halo! lagi push apa nih?",
            "yo, welcome back",
            "hai hai, santai aja di sini",
            "hey, baru login juga?",
            "haloo, semangat mainnya hari ini!",
            "yo! good to see someone around",
        ];

        private static readonly string[] ReplyGacha =
        [
            "semoga wangi ya pull nya",
            "gacha emang gitu, tahan sampai pity wkwk",
            "good luck! jangan lupa sisain bc",
            "udah keluar belum? kalau belum sabar dikit",
            "manifesting early S-rank buat kamu",
            "classic banner luck, besok pasti hoki",
        ];

        private static readonly string[] ReplyCombat =
        [
            "coba rotasi qte lebih rapet, biasanya langsung naik skornya",
            "stage itu lumayan ngeselin emang, hafalin animasi parry nya",
            "nah relatable, retry bentar pasti dapet",
            "nice, keep pushing!",
            "kalau bos udah fase 2 sabar tunggu flash dodge aja",
            "gas terus, dikit lagi pasti tembus!",
        ];

        private static readonly string[] ReplyBuild =
        [
            "memory reso emang paling makan waktu, pelan-pelan aja",
            "fokusin atk/crit di slot bawah dulu biasanya paling kerasa",
            "cub yang cocok lumayan bantu dps juga tuh",
            "build bebas yang penting enak dipake rotasinya",
        ];

        private static readonly string[] ReplyStory =
        [
            "enjoy story nya, arc nya makin mantep ke belakang",
            "siapin tisu dikit wkwk",
            "lore nya dalem banget sih, worth dibaca pelan-pelan",
            "jangan skip cutscene nya, BGM sama dialognya top banget",
        ];

        private static readonly string[] ReplyCoating =
        [
            "drip check passed",
            "coating itu emang susah milih, keren semua",
            "nice pick, efek skill nya juga oke",
            "visual lobby langsung naik level tuh",
        ];

        private static readonly string[] ReplySleepBreak =
        [
            "istirahat dulu sana, jangan dipaksa",
            "selamat istirahat! lanjut lagi besok",
            "gas makan/ngopi dulu biar seger lagi",
            "good night / have a good rest!",
        ];

        private static readonly string[] ReplyTech =
        [
            "coba cek setting grafik atau restart sebentar kalau kerasa patah",
            "iya kadang habis ganti menu suka loading sebentar",
            "mudah-mudahan lancar lagi abis ini",
        ];

        private static readonly string[] ReplyMeme =
        [
            "wkwk bener banget",
            "lmao relatable parah",
            "gg nice!",
            "mantap jiwa",
            "anjir beneran tuh?",
        ];

        private static readonly string[] ReplyGeneric =
        [
            "wkwk bener juga",
            "relate sih",
            "fair enough",
            "mantap",
            "nice, have fun!",
            "iyalah gas aja",
            "setuju sih sama itu",
            "interesting take tbh",
        ];

        private static readonly Lazy<HashSet<int>> ValidPortraits = new(() =>
            TableReaderV2.Parse<HeadPortraitTable>().Select(row => row.Id).ToHashSet());

        private static readonly Lazy<int[]> ValidEmojis = new(() =>
            TableReaderV2.Parse<EmojiTable>()
                .Where(row => row.TimeLimitType == 1
                    && !string.IsNullOrWhiteSpace(row.Path)
                    && row.Id >= 11_000_001 && row.Id < 11_100_000
                    && row.Id is not (>= 11_000_011 and <= 11_000_015)
                    && !(row.Name ?? string.Empty).Contains("Achievement", StringComparison.OrdinalIgnoreCase))
                .Select(row => row.Id)
                .Distinct()
                .ToArray());

        private static readonly object StateLock = new();
        private static readonly Queue<int> RecentPersonas = new();
        private static readonly Queue<string> RecentLines = new();
        private static readonly Queue<int> RecentEmojis = new();
        private static int _lastConvIndex = -1;
        private static long _lastReplyTickMs;
        private static bool _persistEnabled = true;
        private static volatile bool _enabled = true;
        private static volatile string _pace = "normal";
        private static CancellationTokenSource? _cts;
        private static Task? _loopTask;

        static WorldChatBot()
        {
            LoadPersistedState();
        }

        public static bool Enabled
        {
            get => _enabled;
            set
            {
                _enabled = value;
                SavePersistedState();
            }
        }

        public static string Pace
        {
            get => _pace;
            set
            {
                string normalized = NormalizePace(value);
                _pace = normalized;
                SavePersistedState();
            }
        }

        public static bool IsRunning
        {
            get
            {
                lock (StateLock)
                    return _cts is not null;
            }
        }

        public static (int MinSeconds, int MaxSeconds) GetIntervalRange(string? pace = null) =>
            NormalizePace(pace ?? _pace) switch
            {
                "chill" => (45, 110),
                "lively" => (8, 22),
                _ => (14, 42),
            };

        private static string NormalizePace(string? pace) =>
            (pace ?? string.Empty).Trim().ToLowerInvariant() switch
            {
                "chill" => "chill",
                "lively" => "lively",
                _ => "normal",
            };

        private static string ResolveStatePath()
        {
            try { return JsonSnapshot.ResolvePath(StateFileName); }
            catch { return Path.Combine(AppContext.BaseDirectory, StateFileName); }
        }

        private static void LoadPersistedState()
        {
            try
            {
                string path = ResolveStatePath();
                if (File.Exists(path))
                {
                    BotState? state = JsonSerializer.Deserialize<BotState>(File.ReadAllText(path, Utf8NoBom));
                    if (state is not null)
                    {
                        _enabled = state.Enabled;
                        _pace = NormalizePace(state.Pace);
                        return;
                    }
                }
            }
            catch
            {
            }
            try { _enabled = Common.Common.config.WorldChatBot; }
            catch { _enabled = true; }
            _pace = "normal";
        }

        private static void SavePersistedState()
        {
            if (!_persistEnabled)
                return;
            try
            {
                string path = ResolveStatePath();
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                string json = JsonSerializer.Serialize(new BotState(_enabled, _pace), new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(path, json, Utf8NoBom);
            }
            catch
            {
            }
        }

        public static void Start()
        {
            lock (StateLock)
            {
                if (_cts is not null)
                    return;
                _persistEnabled = true;
                LoadPersistedState();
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
            WorldChatBotAi.ResetForTests();
            lock (StateLock)
            {
                RecentPersonas.Clear();
                RecentLines.Clear();
                RecentEmojis.Clear();
                _lastConvIndex = -1;
                _lastReplyTickMs = 0;
                _persistEnabled = false;
            }
            _enabled = true;
            _pace = "normal";
        }

        internal static int ResolveIcon(int portraitId) =>
            ValidPortraits.Value.Contains(portraitId) ? portraitId : FallbackPortraitId;

        internal static int ResolveFrame(int frameId) =>
            frameId > 0 && ValidPortraits.Value.Contains(frameId) ? frameId : 0;

        internal static int ResolveEmoji(int emojiId, Random? rng = null)
        {
            int[] all = ValidEmojis.Value;
            if (emojiId > 0 && Array.IndexOf(all, emojiId) >= 0)
                return emojiId;
            return all.Length > 0 ? all[(rng ?? Random.Shared).Next(all.Length)] : FallbackEmojiId;
        }

        internal static int SafeEmojiCount => ValidEmojis.Value.Length;

        private static Persona PickPersonaLocked(Random rng)
        {
            for (int attempt = 0; attempt < 10; attempt++)
            {
                int idx = rng.Next(Personas.Length);
                if (!RecentPersonas.Contains(idx))
                {
                    RecentPersonas.Enqueue(idx);
                    while (RecentPersonas.Count > 6) RecentPersonas.Dequeue();
                    return Personas[idx];
                }
            }
            int fallback = rng.Next(Personas.Length);
            RecentPersonas.Enqueue(fallback);
            while (RecentPersonas.Count > 6) RecentPersonas.Dequeue();
            return Personas[fallback];
        }

        private static void RememberLineLocked(string line)
        {
            RecentLines.Enqueue(line);
            while (RecentLines.Count > 24) RecentLines.Dequeue();
        }

        private static int PickEmojiLocked(Random rng, int[]? moodPool = null)
        {
            int[] all = ValidEmojis.Value;
            int[] source = moodPool is { Length: > 0 } ? moodPool : all;
            if (source.Length == 0)
                return FallbackEmojiId;

            for (int attempt = 0; attempt < 10; attempt++)
            {
                int candidate = ResolveEmoji(source[rng.Next(source.Length)], rng);
                if (!RecentEmojis.Contains(candidate))
                {
                    RecentEmojis.Enqueue(candidate);
                    while (RecentEmojis.Count > 10) RecentEmojis.Dequeue();
                    return candidate;
                }
            }
            int pick = ResolveEmoji(source[rng.Next(source.Length)], rng);
            RecentEmojis.Enqueue(pick);
            while (RecentEmojis.Count > 10) RecentEmojis.Dequeue();
            return pick;
        }

        private static string BuildDynamicLine(Random rng) =>
            $"{TplOpeners[rng.Next(TplOpeners.Length)]}{TplSubjects[rng.Next(TplSubjects.Length)]} {TplVerbs[rng.Next(TplVerbs.Length)]}{TplTails[rng.Next(TplTails.Length)]}".Trim();

        private static string[] TimeAwareLines(int hour) => hour switch
        {
            >= 5 and <= 10 => MorningLines,
            >= 11 and <= 14 => AfternoonLines,
            >= 15 and <= 18 => EveningLines,
            >= 19 and <= 22 => NightLines,
            _ => LateNightLines,
        };

        internal static NotifyChatMessage CreateTextPacket(Persona persona, string content) => new()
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

        internal static NotifyChatMessage CreateEmojiPacket(Persona persona, int emojiId) => new()
        {
            MessageId = 0,
            ChannelType = ChatChannelType.World,
            MsgType = ChatMsgType.Emoji,
            SenderId = persona.SenderId,
            Icon = ResolveIcon(persona.PortraitId),
            HeadFrameId = ResolveFrame(persona.HeadFrameId),
            CreateTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            NickName = persona.NickName,
            GuildName = persona.GuildName,
            Content = ResolveEmoji(emojiId).ToString()
        };

        internal static NotifyChatMessage BuildSoloMessage(Random? rng = null, int? localHour = null)
        {
            rng ??= Random.Shared;
            Persona persona;
            string line;
            lock (StateLock)
            {
                persona = PickPersonaLocked(rng);
                line = string.Empty;
                for (int attempt = 0; attempt < 12; attempt++)
                {
                    int roll = rng.Next(100);
                    string candidate = roll < 15
                        ? TimeAwareLines(localHour ?? DateTime.Now.Hour)[rng.Next(TimeAwareLines(localHour ?? DateTime.Now.Hour).Length)]
                        : roll < 50
                            ? BuildDynamicLine(rng)
                            : SoloLines[rng.Next(SoloLines.Length)];
                    if (!RecentLines.Contains(candidate))
                    {
                        line = candidate;
                        break;
                    }
                    line = candidate;
                }
                RememberLineLocked(line);
            }
            return CreateTextPacket(persona, line);
        }

        internal static NotifyChatMessage BuildEmojiMessage(Random? rng = null, int[]? moodPool = null)
        {
            rng ??= Random.Shared;
            Persona persona;
            int emojiId;
            lock (StateLock)
            {
                persona = PickPersonaLocked(rng);
                emojiId = PickEmojiLocked(rng, moodPool);
            }
            return CreateEmojiPacket(persona, emojiId);
        }

        internal static NotifyChatMessage BuildReplyMessage(string? playerContent, ChatMsgType msgType = ChatMsgType.Normal, Random? rng = null)
        {
            rng ??= Random.Shared;
            if (msgType == ChatMsgType.Emoji)
                return BuildEmojiMessage(rng, rng.Next(100) < 60 ? [.. MoodGreeting, .. MoodHappy, .. MoodMeme] : null);

            string lower = (playerContent ?? string.Empty).ToLowerInvariant();
            string[] pool =
                ContainsAny(lower, "halo", "hai", "hi", "hello", "yo", "pagi", "siang", "sore", "malem", "malam", "sup", "tes", "test")
                    ? ReplyGreeting
                : ContainsAny(lower, "gacha", "pull", "pity", "banner", "draw", "bc", "ampas", "wangi", "rate", "spook", "s-rank")
                    ? ReplyGacha
                : ContainsAny(lower, "wz", "warzone", "ppc", "boss", "norman", "babel", "stage", "parry", "dodge", "hard", "susah", "mati", "kalah")
                    ? ReplyCombat
                : ContainsAny(lower, "build", "mem", "memory", "weapon", "sig", "reso", "overclock", "team", "cub", "kuat")
                    ? ReplyBuild
                : ContainsAny(lower, "story", "lore", "chapter", "arc", "cerita", "sedih", "nangis", "ending")
                    ? ReplyStory
                : ContainsAny(lower, "coating", "skin", "outfit", "drip", "bgm", "lobby", "theme", "scene")
                    ? ReplyCoating
                : ContainsAny(lower, "ngantuk", "tidur", "bobok", "capek", "makan", "kopi", "lapar", "afk", "brb", "bye", "dadah")
                    ? ReplySleepBreak
                : ContainsAny(lower, "lag", "freeze", "fps", "bug", "error", "kecil", "suara")
                    ? ReplyTech
                : ContainsAny(lower, "wkwk", "haha", "lmao", "lol", "anjir", "gila", "mantap", "keren", "gg", "nice", "sip")
                    ? ReplyMeme
                : ReplyGeneric;

            Persona persona;
            lock (StateLock)
            {
                persona = PickPersonaLocked(rng);
            }
            return CreateTextPacket(persona, pool[rng.Next(pool.Length)]);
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

        internal static void OnPlayerWorldMessage(int channelId, string? content, ChatMsgType msgType = ChatMsgType.Normal, string? playerName = null)
        {
            CancellationToken? token;
            lock (StateLock)
            {
                if (_cts is null || !_enabled)
                    return;
                long now = Environment.TickCount64;
                if (_lastReplyTickMs != 0 && now - _lastReplyTickMs < 3_500)
                    return;
                _lastReplyTickMs = now;
                token = _cts.Token;
            }

            if (msgType == ChatMsgType.Normal && (string.IsNullOrWhiteSpace(content) || content.TrimStart().StartsWith('/')))
                return;
            if (msgType is not (ChatMsgType.Normal or ChatMsgType.Emoji))
                return;

            string speaker = string.IsNullOrWhiteSpace(playerName) ? "Player" : playerName.Trim();
            if (msgType == ChatMsgType.Normal && !string.IsNullOrWhiteSpace(content))
                WorldChatBotAi.RecordLine(speaker, content);

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(Random.Shared.Next(2, 5)), token.Value);
                    if (!_enabled || token.Value.IsCancellationRequested)
                        return;
                    NotifyChatMessage reply;
                    if (msgType == ChatMsgType.Normal && !string.IsNullOrWhiteSpace(content) && WorldChatBotAi.IsEnabled)
                    {
                        Persona persona;
                        lock (StateLock)
                            persona = PickPersonaLocked(Random.Shared);
                        string? aiText = await WorldChatBotAi.GenerateReplyAsync(persona.NickName, speaker, content, token.Value);
                        reply = aiText is not null
                            ? CreateTextPacket(persona, aiText)
                            : BuildReplyMessage(content, msgType);
                    }
                    else
                    {
                        reply = BuildReplyMessage(content, msgType);
                    }
                    if (reply.MsgType == ChatMsgType.Normal && !string.IsNullOrWhiteSpace(reply.Content))
                        WorldChatBotAi.RecordLine(reply.NickName ?? string.Empty, reply.Content);
                    ChatModule.PublishBotWorldChat(channelId, reply);
                    if (msgType == ChatMsgType.Normal && Random.Shared.Next(100) < 30)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(Random.Shared.Next(2, 4)), token.Value);
                        if (!_enabled || token.Value.IsCancellationRequested)
                            return;
                        int[] mood = PickMoodEmoji(content);
                        ChatModule.PublishBotWorldChat(channelId, BuildEmojiMessage(moodPool: mood));
                    }
                }
                catch
                {
                }
            });
        }

        private static int[] PickMoodEmoji(string? text)
        {
            string lower = (text ?? string.Empty).ToLowerInvariant();
            if (ContainsAny(lower, "ngantuk", "tidur", "bobok", "capek")) return MoodSleepy;
            if (ContainsAny(lower, "ampas", "pity", "sedih", "nangis", "kalah", "mati")) return MoodSad;
            if (ContainsAny(lower, "boss", "wz", "ppc", "parry", "fight")) return MoodBattle;
            if (ContainsAny(lower, "halo", "hai", "hi", "pagi", "malem")) return MoodGreeting;
            if (ContainsAny(lower, "wkwk", "haha", "lmao", "lol")) return MoodMeme;
            return MoodHappy;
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
            if (!string.IsNullOrWhiteSpace(message.Content))
                WorldChatBotAi.RecordLine(message.NickName ?? string.Empty, message.Content);
            foreach (int ch in channels)
                ChatModule.PublishBotWorldChat(ch, message);
            return message;
        }

        internal static NotifyChatMessage? SendEmojiOnce(int? channelId = null, bool ignoreEnabled = false, Random? rng = null)
        {
            if (!ignoreEnabled && !_enabled)
                return null;

            List<int> channels = channelId is int target
                ? [target]
                : ChatModule.GetActiveWorldChannels();
            if (channels.Count == 0)
                return null;

            NotifyChatMessage message = BuildEmojiMessage(rng);
            foreach (int ch in channels)
                ChatModule.PublishBotWorldChat(ch, message);
            return message;
        }

        private static async Task SendConversationAsync(CancellationToken token)
        {
            List<int> channels = ChatModule.GetActiveWorldChannels();
            if (channels.Count == 0)
                return;

            ConvStep[] script;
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
                    await Task.Delay(TimeSpan.FromSeconds(Random.Shared.Next(2, 6)), token);
                if (!_enabled || token.IsCancellationRequested)
                    return;
                ConvStep step = script[i];
                Persona persona = Personas[step.PersonaIndex % Personas.Length];
                NotifyChatMessage message = step.EmojiId > 0
                    ? CreateEmojiPacket(persona, step.EmojiId)
                    : CreateTextPacket(persona, step.Text ?? string.Empty);
                if (step.EmojiId == 0 && !string.IsNullOrWhiteSpace(message.Content))
                    WorldChatBotAi.RecordLine(message.NickName ?? string.Empty, message.Content);
                foreach (int ch in channels)
                    ChatModule.PublishBotWorldChat(ch, message);
            }
        }

        private static async Task<bool> SendAiBanterAsync(CancellationToken token)
        {
            if (!WorldChatBotAi.IsEnabled)
                return false;
            List<int> channels = ChatModule.GetActiveWorldChannels();
            if (channels.Count == 0)
                return false;

            Persona[] picked = new Persona[3];
            lock (StateLock)
            {
                for (int i = 0; i < picked.Length; i++)
                    picked[i] = PickPersonaLocked(Random.Shared);
            }
            Dictionary<string, Persona> byName = new(StringComparer.OrdinalIgnoreCase);
            foreach (Persona p in picked)
                byName.TryAdd(p.NickName, p);

            List<(string Nick, string Text)>? lines = await WorldChatBotAi.GenerateBanterAsync(
                byName.Keys.ToArray(), DateTime.Now.Hour, token);
            if (lines is null || lines.Count == 0)
                return false;

            for (int i = 0; i < lines.Count; i++)
            {
                if (i > 0)
                    await Task.Delay(TimeSpan.FromSeconds(Random.Shared.Next(2, 5)), token);
                if (!_enabled || token.IsCancellationRequested)
                    return true;
                (string nick, string text) = lines[i];
                if (!byName.TryGetValue(nick, out Persona? persona))
                    continue;
                NotifyChatMessage msg = CreateTextPacket(persona, text);
                WorldChatBotAi.RecordLine(msg.NickName ?? string.Empty, msg.Content ?? string.Empty);
                foreach (int ch in channels)
                    ChatModule.PublishBotWorldChat(ch, msg);
            }
            if (Random.Shared.Next(100) < 25)
            {
                await Task.Delay(TimeSpan.FromSeconds(Random.Shared.Next(2, 4)), token);
                if (_enabled && !token.IsCancellationRequested)
                {
                    Persona last = picked[Random.Shared.Next(picked.Length)];
                    int emojiId;
                    lock (StateLock)
                        emojiId = PickEmojiLocked(Random.Shared);
                    NotifyChatMessage stamp = CreateEmojiPacket(last, emojiId);
                    foreach (int ch in channels)
                        ChatModule.PublishBotWorldChat(ch, stamp);
                }
            }
            return true;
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
                        bool sentAi = false;
                        if (WorldChatBotAi.IsEnabled && Random.Shared.Next(100) < 60)
                            sentAi = await SendAiBanterAsync(token);
                        if (!sentAi)
                        {
                            int roll = Random.Shared.Next(100);
                            if (roll < 42)
                                await SendConversationAsync(token);
                            else if (roll < 62)
                                SendEmojiOnce();
                            else
                            {
                                SendOnce();
                                if (Random.Shared.Next(100) < 22)
                                {
                                    await Task.Delay(TimeSpan.FromSeconds(Random.Shared.Next(2, 4)), token);
                                    if (_enabled && !token.IsCancellationRequested)
                                        SendEmojiOnce();
                                }
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                }

                (int min, int max) = GetIntervalRange();
                nextDelay = Random.Shared.Next(min, max + 1);
            }
        }
    }
}
