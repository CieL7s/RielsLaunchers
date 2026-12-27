using AscNet.Common.Util;
using AscNet.Table.V2.share.headportrait;

namespace AscNet.GameServer.Handlers
{
    // AscNet local policy: 100% offline ambient World Chat NPC chatter (mixed EN/ID).
    // Uses reserved synthetic SenderIds (88101..88112) alongside Lucia's 88001.
    internal static class WorldChatBot
    {
        internal sealed record Persona(long SenderId, string NickName, int PortraitId, string[] Lines);

        internal const int MinIntervalSeconds = 30;
        internal const int MaxIntervalSeconds = 90;
        private const int FirstDelayMinSeconds = 8;
        private const int FirstDelayMaxSeconds = 15;
        private const int FallbackPortraitId = 9010102;

        internal static readonly Persona[] Personas =
        [
            new(88_101, "Lucia [NPC]", 9_011_043,
            [
                "Commandant, sudah istirahat hari ini? Remember to pace yourself.",
                "Just finished checking the Gray Raven gear. Ready whenever you are.",
                "Kalau ada stage susah, coba bawa tim elemen yang cocok ya.",
                "Babylonia feels quieter than usual today. Good time to run some dailies.",
                "Aku lagi latihan pedang di simulasi, ikut kalau sempat.",
            ]),
            new(88_102, "Liv [NPC]", 9_011_018,
            [
                "Jangan lupa jaga kesehatan ya, Commandant. Don't stay up too late.",
                "Serum check done! Kalau butuh heal, tinggal panggil aku.",
                "The garden on deck looks really calm right now.",
                "Semoga hari ini pull kamu wangi semua, Commandant.",
                "I brewed some warm tea if you're taking a break between battles.",
            ]),
            new(88_103, "Lee [NPC]", 9_011_027,
            [
                "Calibrating weapons again. Kenapa yang lain selalu lupa bersihin gear?",
                "If you're stuck on timing, try watching the dodge flash instead of guessing.",
                "Data simulasi baru selesai kuolah. Not bad, Commandant.",
                "Lagi santai di lounge, tapi tolong jangan ajak Nanami bikin keributan.",
                "Efficiency first. Clear the stage clean, then celebrate.",
            ]),
            new(88_104, "Alpha [NPC]", 9_011_029,
            [
                "Terlalu tenang hari ini... show me something stronger.",
                "If you want a real fight, don't hold back.",
                "Anginnya enak. Cocok buat latihan di luar sebentar.",
                "Still sharpening my blade. Jangan bikin aku nunggu terlalu lama.",
                "Hmph. You're actually getting better at dodging.",
            ]),
            new(88_105, "Vera [NPC]", 9_011_016,
            [
                "Oh, sudah online lagi? Let's see how long you last today.",
                "Cerberus baru selesai misi. Yang lain sudah tepar duluan.",
                "Jangan cuma nongkrong di lobi, turun ke medan perang sana.",
                "Boring day... unless you've got something fun planned, Commandant.",
                "Senyum dulu dong, baru mulai grinding lagi.",
            ]),
            new(88_106, "Nanami [NPC]", 9_010_402,
            [
                "Wohoo! Halo semuanya! Siapa mau main bareng Nanami?",
                "Nanami just had a super awesome idea! Probably safe!",
                "Commandant, jangan serius banget dong, santai dikit hehe.",
                "Do you think Constructs dream of electric sheep? Nanami mau coba!",
                "Kalau bosen, ganti coating baru biar makin keren!",
            ]),
            new(88_107, "Karenina [NPC]", 9_011_023,
            [
                "Bukan berarti aku nungguin kamu online ya! I was just fixing drones!",
                "Kalau senjata meledak dikit ya wajar, namanya juga prototipe.",
                "Focus! You missed half the orbs in the last run!",
                "Drones upgraded. Sekarang tinggal tes di lapangan.",
                "Jangan lupa cek Shop, kadang ada barang berguna di sana.",
            ]),
            new(88_108, "Bianca [NPC]", 9_011_025,
            [
                "May peace guide your steps today, Commandant.",
                "Aku baru selesai merapikan arsip Purifying Force. Sedikit teh dulu?",
                "Tetap tenang di tengah pertempuran; terburu-buru cuma bikin celah.",
                "A calm heart strikes truer than a hurried blade.",
                "Kalau butuh waktu menikmati cerita, silakan. Tidak ada yang memburu.",
            ]),
            new(88_109, "Selena [NPC]", 9_011_019,
            [
                "Aku baru menulis sedikit melodi sambil melihat bintang dari observatorium.",
                "Every quiet night in Babylonia feels like a prelude to something gentle.",
                "Kalau lagi capek, dengarkan BGM lobi sebentar saja.",
                "Words fail sometimes, so I left a verse in the melody instead.",
                "Semoga cerita berikutnya membawa akhir yang hangat ya.",
            ]),
            new(88_110, "Luna [NPC]", 9_011_008,
            [
                "The night feels strangely soft today... don't you think?",
                "Jangan terlalu dekat dengan bahaya kalau belum siap.",
                "I'll stay here for a moment. Just watching.",
                "Lucia selalu sibuk, padahal sesekali istirahat tidak salah.",
                "Even down here, your signal still reaches us.",
            ]),
            new(88_111, "No. 21 [NPC]", 9_011_031,
            [
                "21 lagi lihat-lihat lampu lorong. Silau tapi lucu.",
                "Buddy says hi. Or maybe he's hungry.",
                "Vera bilang jangan gigit kabel lagi... padahal enak.",
                "Commandant, kamu masih di sini kan? Good.",
                "Suara hujan di simulasi bikin ngantuk...",
            ]),
            new(88_112, "Chrome [NPC]", 9_011_002,
            [
                "Laporan patroli sektor aman. How's your schedule today, Commandant?",
                "Jangan lupa cek stamina dan persiapan tim sebelum masuk Warzone.",
                "Strike Hawk standby. Let us know if you need backup.",
                "Aku sudah catat strategi minggu ini; kalau mau lihat tinggal bilang.",
                "Balance between training and rest keeps the squad sharp.",
            ]),
        ];

        private static readonly Lazy<HashSet<int>> ValidPortraits = new(() =>
            TableReaderV2.Parse<HeadPortraitTable>().Select(row => row.Id).ToHashSet());

        private static readonly object StateLock = new();
        private static readonly Dictionary<int, int> LastLineByPersona = new();
        private static int _lastPersonaIndex = -1;
        private static volatile bool _enabled = Common.Common.config.WorldChatBot;
        private static CancellationTokenSource? _cts;
        private static Task? _loopTask;

        public static bool Enabled
        {
            get => _enabled;
            set => _enabled = value;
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
                LastLineByPersona.Clear();
            }
            _enabled = true;
        }

        internal static int ResolveIcon(int portraitId) =>
            ValidPortraits.Value.Contains(portraitId) ? portraitId : FallbackPortraitId;

        internal static NotifyChatMessage BuildMessage(Random? rng = null)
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

                int lineIdx = rng.Next(persona.Lines.Length);
                if (persona.Lines.Length > 1 && LastLineByPersona.TryGetValue(personaIdx, out int prevLine) && lineIdx == prevLine)
                    lineIdx = (lineIdx + 1 + rng.Next(persona.Lines.Length - 1)) % persona.Lines.Length;
                LastLineByPersona[personaIdx] = lineIdx;
                line = persona.Lines[lineIdx];
            }

            return new NotifyChatMessage
            {
                MessageId = 0,
                ChannelType = ChatChannelType.World,
                MsgType = ChatMsgType.Normal,
                SenderId = persona.SenderId,
                Icon = ResolveIcon(persona.PortraitId),
                HeadFrameId = 0,
                CreateTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                NickName = persona.NickName,
                Content = line
            };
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

            NotifyChatMessage message = BuildMessage(rng);
            foreach (int ch in channels)
                ChatModule.PublishBotWorldChat(ch, message);
            return message;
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
                        SendOnce();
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
