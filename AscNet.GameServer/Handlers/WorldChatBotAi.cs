using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace AscNet.GameServer.Handlers
{
    // Opt-in OpenAI-compatible World Chat backend. Reads endpoint/model/key solely from a local
    // untracked JSON file pointed to by ASCNET_AI_CHAT_CONFIG (or Configs/chatbot_ai.local.json)
    // and stays completely disabled unless ASCNET_AI_CHAT=1.
    internal static class WorldChatBotAi
    {
        internal sealed record AiConfig(string BaseUrl, string Model, string ApiKey);
        internal sealed record ChatLine(string NickName, string Text);

        private const int MaxHistory = 16;
        private const int RequestTimeoutSeconds = 20;
        private const string FallbackConfigPath = "Configs/chatbot_ai.local.json";

        private static readonly Dictionary<string, string> PersonaProfiles = new(StringComparer.OrdinalIgnoreCase)
        {
            ["KuroKopi"] = "ID santai, ngopi addict, veteran chill. Suka ngobrolin serum, dorm, bgm lobby, dan pull tipis. Ketikan lowercase pendek, jarang pake tanda seru.",
            ["Shiroi"] = "Mixed ID-EN, cozy aesthetic player. Fokus ke coating, foto lobby, soundtrack, dan arc story sedih. Ramah tapi kalem, gak heboh.",
            ["Rei_99"] = "Pure casual EN, lurker singkat (2-8 words). Sering nyaut dry humor atau one-liner soal RNG, lag, atau dodge miss.",
            ["Bintang"] = "ID santai anak malam, pekerja yang main buat lepas stres. Suka keluhan serum cap, ngantuk, dan daily mepet reset.",
            ["Vex"] = "Mixed EN-ID, competitive WZ/PPC sweat. Bahas rotasi QTE, orb rng, affix, dan timing parry. Singkat, to the point, agak blak-blakan.",
            ["Natsuha"] = "ID ceria tapi natural (bukan alay). Suka lore, karakter Lucia/Liv/Vera, kadang nanya santai atau nyautin obrolan orang.",
            ["Raka"] = "ID kasual cowok tongkrongan. Suka becanda soal cogs habis, overclock gagal, pity ampas, pake wkwk/jir secukupnya.",
            ["Sora"] = "Pure casual EN, story & music enjoyer. Loves discussing chapters, boss themes, and Babylonia vibes. Laid back, lowercase.",
            ["Tama"] = "Mixed ID-EN, meme-y tapi hemat kata. Sering nyeletuk relatable atau reaction singkat 'real', 'pain', 'klasik kuro'.",
            ["Mizu"] = "ID kalem, suka bantu teori build (memory reso, sig weapon, CUB) kalau ada yg nanya, santai gak menggurui.",
            ["Cael"] = "Pure casual EN, sarcastic veteran who still loves the game. Dry jokes about hard pity, bad orb RNG, and skill issue.",
            ["Deka"] = "ID santai gamer mekanik. Bahas boss fase 2, parry window, Babel/Norman, dan retry berkali-kali biar clean run.",
            ["Yume"] = "Mixed ID-EN, coating collector & screenshot hunter. Seneng detail animasi ulti, efek skin, cuaca/hujan lobby.",
            ["Akira"] = "ID singkat agak tsundere/deadpan. Suka roasting ringan ('skill issue wkwk') tapi tetep asik diajak ngobrol.",
            ["Hazel"] = "Pure casual EN, comfy casual player. Rarely sweats scores, plays older frames just because they look cool.",
            ["NekoByte"] = "Mixed ID-EN, night owl techy player. Suka bahas grafik, fps, UI, update baru, atau iseng afk dengerin Kuroro Cafe.",
            ["Fajar"] = "ID santai logis, suka diskusi strategi tim (lightning/ice/fire/dark/physical) dan prioritas hemat BC.",
            ["KiraMizu"] = "Mixed ID-EN, emotional lore reader. Gampang baper sama story berat, suka ngobrolin karakter favorit dan ending.",
            ["Ocha"] = "ID hangat & normal (kayak temen discord). Sesekali ngingetin makan/minum/istirahat kalau udah larut malam.",
            ["Zeth"] = "Pure casual EN, hype on combat animations and boss fights. Talks about Crimson Weave, Pyroath, Hyperreal, Stigmata, Lee.",
            ["Mikael"] = "ID santai agak random. Kadang mulai topik ringan soal aktivitas, ngantuk, atau iseng nanya build aneh.",
            ["Rina_ID"] = "ID santai cewek gamer, suka ngobrolin banner planning, gacha lucky/sial, dan event mini game.",
            ["AoiSen"] = "Mixed EN-ID, relaxed longtime player. Nostalgia soal frame lama, appreciate small details, tone tenang.",
            ["Daren"] = "ID to-the-point, jarang panjang. Suka bilang 'gas', 'relatable', 'tahan bc dulu', atau komentar tajam singkat.",
        };

        internal static int PersonaProfileCount => PersonaProfiles.Count;

        private static string GetProfile(string nickName) =>
            PersonaProfiles.TryGetValue(nickName, out string? profile)
                ? profile
                : "Casual PGR player, mixed ID-EN, lowercase short natural chat.";

        private static string TimeVibe(int hour) => hour switch
        {
            >= 5 and <= 10 => "pagi (baru bangun/ngopi/daily sebelum aktivitas)",
            >= 11 and <= 14 => "siang (istirahat makan siang/mampir bentar)",
            >= 15 and <= 18 => "sore (santai habis aktivitas)",
            >= 19 and <= 22 => "malam (jam rame main/push weekly)",
            _ => "dini hari (begadang, ngantuk, sepi santai, vibes 3am)",
        };

        private static readonly HttpClient Client = new()
        {
            Timeout = TimeSpan.FromSeconds(RequestTimeoutSeconds),
        };

        private static readonly UTF8Encoding Utf8NoBom = new(false);
        private static readonly object HistoryLock = new();
        private static readonly Queue<ChatLine> History = new();
        private static readonly ConcurrentDictionary<string, byte> SeenCache = new();
        private static AiConfig? _cachedConfig;
        private static bool _configLoaded;
        private static bool? _overrideEnabled;

        internal static bool IsEnabled
        {
            get
            {
                if (_overrideEnabled is bool forced)
                    return forced;
                string? env = Environment.GetEnvironmentVariable("ASCNET_AI_CHAT");
                if (env is not ("1" or "true" or "TRUE" or "on" or "ON"))
                    return false;
                return LoadConfig() is not null;
            }
        }

        internal static string StatusLabel =>
            IsEnabled ? $"AI ON ({LoadConfig()?.Model ?? "?"})" : "AI OFF (local)";

        internal static void ResetForTests()
        {
            lock (HistoryLock)
                History.Clear();
            SeenCache.Clear();
            _cachedConfig = null;
            _configLoaded = false;
            _overrideEnabled = null;
        }

        internal static void RecordLine(string nickName, string text)
        {
            if (string.IsNullOrWhiteSpace(nickName) || string.IsNullOrWhiteSpace(text))
                return;
            string clean = SanitizeSingleLine(text, 160);
            if (clean.Length == 0)
                return;
            lock (HistoryLock)
            {
                History.Enqueue(new ChatLine(nickName.Trim(), clean));
                while (History.Count > MaxHistory)
                    History.Dequeue();
            }
        }

        internal static ChatLine[] SnapshotHistory()
        {
            lock (HistoryLock)
                return History.ToArray();
        }

        internal static AiConfig? LoadConfig()
        {
            if (_configLoaded)
                return _cachedConfig;
            _configLoaded = true;
            try
            {
                string? envPath = Environment.GetEnvironmentVariable("ASCNET_AI_CHAT_CONFIG");
                string path = !string.IsNullOrWhiteSpace(envPath)
                    ? envPath.Trim()
                    : Common.Util.JsonSnapshot.ResolvePath(FallbackConfigPath);
                if (!File.Exists(path))
                    return null;
                AiConfig? cfg = JsonSerializer.Deserialize<AiConfig>(
                    File.ReadAllText(path, Utf8NoBom),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (cfg is null
                    || string.IsNullOrWhiteSpace(cfg.BaseUrl)
                    || string.IsNullOrWhiteSpace(cfg.Model)
                    || string.IsNullOrWhiteSpace(cfg.ApiKey))
                    return null;
                if (!Uri.TryCreate(cfg.BaseUrl.Trim(), UriKind.Absolute, out Uri? uri)
                    || uri.Scheme is not ("http" or "https"))
                    return null;
                _cachedConfig = cfg with
                {
                    BaseUrl = cfg.BaseUrl.Trim().TrimEnd('/'),
                    Model = cfg.Model.Trim(),
                    ApiKey = cfg.ApiKey.Trim(),
                };
                return _cachedConfig;
            }
            catch
            {
                return null;
            }
        }

        internal static string ExtractContent(string rawBody)
        {
            if (string.IsNullOrWhiteSpace(rawBody))
                return string.Empty;
            string trimmed = rawBody.Trim();
            int doneIdx = trimmed.IndexOf("data: [DONE]", StringComparison.Ordinal);
            if (doneIdx >= 0)
                trimmed = trimmed[..doneIdx].Trim();
            if (trimmed.StartsWith("data:", StringComparison.Ordinal))
            {
                StringBuilder sse = new();
                foreach (string line in trimmed.Split('\n'))
                {
                    string l = line.Trim();
                    if (!l.StartsWith("data:", StringComparison.Ordinal))
                        continue;
                    string payload = l[5..].Trim();
                    if (payload.Length == 0 || payload == "[DONE]")
                        continue;
                    string chunk = ParseChoiceContent(payload);
                    if (chunk.Length > 0)
                        sse.Append(chunk);
                }
                return StripThinkTags(sse.ToString()).Trim();
            }
            return StripThinkTags(ParseChoiceContent(trimmed));
        }

        private static string StripThinkTags(string text)
        {
            while (true)
            {
                int start = text.IndexOf("<think>", StringComparison.OrdinalIgnoreCase);
                if (start < 0)
                    return text;
                int end = text.IndexOf("</think>", start, StringComparison.OrdinalIgnoreCase);
                if (end < 0)
                    return text[..start];
                text = text.Remove(start, end + 8 - start);
            }
        }

        private static string ParseChoiceContent(string json)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("choices", out JsonElement choices)
                    || choices.ValueKind != JsonValueKind.Array
                    || choices.GetArrayLength() == 0)
                    return string.Empty;
                JsonElement first = choices[0];
                if (first.TryGetProperty("message", out JsonElement msg)
                    && msg.TryGetProperty("content", out JsonElement content)
                    && content.ValueKind == JsonValueKind.String)
                    return content.GetString() ?? string.Empty;
                if (first.TryGetProperty("delta", out JsonElement delta)
                    && delta.TryGetProperty("content", out JsonElement deltaContent)
                    && deltaContent.ValueKind == JsonValueKind.String)
                    return deltaContent.GetString() ?? string.Empty;
            }
            catch
            {
            }
            return string.Empty;
        }

        internal static string SanitizeSingleLine(string text, int maxChars = 140)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;
            string cleaned = text
                .Replace("\r", " ")
                .Replace("\n", " ")
                .Replace("```", string.Empty)
                .Replace("**", string.Empty)
                .Trim();
            if (cleaned.Length >= 2 && cleaned[0] == '"' && cleaned[^1] == '"')
                cleaned = cleaned[1..^1].Trim();
            while (cleaned.Contains("  ", StringComparison.Ordinal))
                cleaned = cleaned.Replace("  ", " ");
            return cleaned.Length > maxChars ? cleaned[..maxChars].TrimEnd() : cleaned;
        }

        internal static async Task<string?> GenerateReplyAsync(string personaName, string playerName, string playerMessage, CancellationToken token)
        {
            if (!IsEnabled)
                return null;
            AiConfig? cfg = LoadConfig();
            if (cfg is null)
                return null;

            string context = FormatHistory(SnapshotHistory());
            string profile = GetProfile(personaName);
            string vibe = TimeVibe(DateTime.Now.Hour);
            string system =
                $"Kamu adalah {personaName}, pemain sungguhan di World Chat game Punishing: Gray Raven (PGR).\n" +
                $"Kepribadian & gaya ketik: {profile}\n" +
                $"Suasana waktu sekarang: jam {DateTime.Now.Hour:00}:00 WIB ({vibe}).\n" +
                "Aturan ketat biar terdengar seperti player asli di chat game:\n" +
                "- Balas 1 pesan pendek (2 sampai 14 kata saja), natural, langsung nyambung sama konteks.\n" +
                "- Ikuti bahasa lawan bicara (Indonesia santai / English casual / campur ID-EN).\n" +
                "- Pake lowercase santai, boleh singkatan wajar (gw/lu, yg, ga, blm, wz, ppc, bc, ngl, fr, tbh, wkwk) sesuai persona.\n" +
                "- DILARANG: nada CS/AI, sapaan kaku ('Halo Komandan', 'Selamat bermain', 'Ada yang bisa dibantu'), 'gas mabar' terus-terusan, spam tanda seru, emoji Unicode berlebihan, tanda kutip, markdown, prefix nama sendiri.\n" +
                "- Jangan mengulang kalimat player dan jangan selalu balik bertanya.\n" +
                "- Anggap kamu dan lawan bicara SUDAH berada di dalam game PGR (jangan suruh login/sign in/download game).\n" +
                "- Kamu BUKAN bot atau asisten; kamu cuma sesama player yang kebetulan online di channel ini.";
            string user = string.IsNullOrEmpty(context)
                ? $"{playerName}: {playerMessage}"
                : $"Chat terakhir:\n{context}\n\nBalas pesan {playerName}: {playerMessage}";

            string? raw = await CallChatAsync(cfg, system, user, 120, 0.9, token);
            string line = StripSpeakerPrefix(SanitizeSingleLine(raw ?? string.Empty, 140), personaName);
            return line.Length >= 2 ? line : null;
        }

        internal static async Task<List<(string Nick, string Text)>?> GenerateBanterAsync(IReadOnlyList<string> candidateNames, int localHour, CancellationToken token)
        {
            if (!IsEnabled || candidateNames.Count < 2)
                return null;
            AiConfig? cfg = LoadConfig();
            if (cfg is null)
                return null;

            StringBuilder roster = new();
            foreach (string name in candidateNames)
                roster.Append("- ").Append(name).Append(": ").AppendLine(GetProfile(name));
            string context = FormatHistory(SnapshotHistory());
            string vibe = TimeVibe(localHour);
            string system =
                "Tulis obrolan singkat 2 atau 3 baris yang terasa 100% seperti chat asli pemain di World Chat Punishing: Gray Raven (PGR).\n" +
                $"Gunakan HANYA nama ini:\n{roster}" +
                $"Waktu lokal: jam {localHour:00}:00 WIB ({vibe}).\n" +
                "Aturan ketat:\n" +
                "- Format WAJIB satu pesan per baris persis: `Nama: isi pesan`\n" +
                "- Tiap pesan pendek (2 sampai 14 kata), santai, lowercase alami, sesuai bahasa & sifat masing-masing persona.\n" +
                "- Topik variatif seputar PGR (gacha/pity/banner, wz/ppc/norman/babel, parry/dodge, orb rng, overclock/memory reso/cub, coating/drip, story/lore/bgm/lobby, dorm/serum/cogs) atau basa-basi santai sesuai jam.\n" +
                "- DILARANG: nada formal/robotik, 'Halo Komandan', 'gas mabar' klise, spam tanda seru, markdown, numbering, tanda kutip, narasi/aksi dalam kurung.\n" +
                "- Jangan mengulang topik dari chat terakhir kalau sudah dibahas; lanjutkan alur secara alami atau mulai obrolan baru yang beda.";
            string user = string.IsNullOrEmpty(context)
                ? "Mulai obrolan santai baru di World Chat."
                : $"Chat terakhir:\n{context}\n\nBuat sambungan obrolan atau topik baru yang segar.";

            string? raw = await CallChatAsync(cfg, system, user, 220, 0.94, token);
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            HashSet<string> allowed = new(candidateNames, StringComparer.OrdinalIgnoreCase);
            List<(string Nick, string Text)> parsed = [];
            foreach (string rawLine in raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                int colon = rawLine.IndexOf(':');
                if (colon <= 0 || colon >= rawLine.Length - 1)
                    continue;
                string nick = rawLine[..colon].Trim().TrimStart('-', '*', '0', '1', '2', '3', '4', '5', '6', '7', '8', '9', '.', ' ');
                string text = SanitizeSingleLine(rawLine[(colon + 1)..], 120);
                if (!allowed.Contains(nick) || text.Length < 2)
                    continue;
                if (!SeenCache.TryAdd(text.ToLowerInvariant(), 0))
                    continue;
                if (SeenCache.Count > 200)
                    SeenCache.Clear();
                string canonical = candidateNames.First(n => n.Equals(nick, StringComparison.OrdinalIgnoreCase));
                parsed.Add((canonical, text));
                if (parsed.Count >= 3)
                    break;
            }
            return parsed.Count > 0 ? parsed : null;
        }

        private static string StripSpeakerPrefix(string line, string personaName)
        {
            string prefix = personaName + ":";
            return line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                ? line[prefix.Length..].Trim()
                : line;
        }

        private static string FormatHistory(ChatLine[] lines)
        {
            if (lines.Length == 0)
                return string.Empty;
            StringBuilder sb = new();
            foreach (ChatLine line in lines)
                sb.Append(line.NickName).Append(": ").AppendLine(line.Text);
            return sb.ToString().TrimEnd();
        }

        private static async Task<string?> CallChatAsync(AiConfig cfg, string system, string user, int maxTokens, double temperature, CancellationToken token)
        {
            try
            {
                using HttpRequestMessage req = new(HttpMethod.Post, $"{cfg.BaseUrl}/chat/completions");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.ApiKey);
                string body = JsonSerializer.Serialize(new
                {
                    model = cfg.Model,
                    messages = new[]
                    {
                        new { role = "system", content = system },
                        new { role = "user", content = user },
                    },
                    max_tokens = maxTokens,
                    temperature,
                });
                req.Content = new StringContent(body, Utf8NoBom, "application/json");
                using HttpResponseMessage resp = await Client.SendAsync(req, token);
                if (!resp.IsSuccessStatusCode)
                    return null;
                string raw = await resp.Content.ReadAsStringAsync(token);
                return ExtractContent(raw);
            }
            catch
            {
                return null;
            }
        }
    }
}
