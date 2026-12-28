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

        private const int MaxHistory = 12;
        private const int RequestTimeoutSeconds = 12;
        private const string FallbackConfigPath = "Configs/chatbot_ai.local.json";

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
                return sse.ToString().Trim();
            }
            return ParseChoiceContent(trimmed);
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
            string system =
                $"You are {personaName}, a casual Punishing: Gray Raven player chatting in World Chat. " +
                "Reply naturally in casual Indonesian, English, or mixed ID-EN matching the user's vibe. " +
                "1 short chat message only (max 16 words). No markdown, no quotes, no prefixes, no AI self-reference.";
            string user = string.IsNullOrEmpty(context)
                ? $"{playerName}: {playerMessage}"
                : $"Recent chat:\n{context}\n\nRespond to {playerName}: {playerMessage}";

            string? raw = await CallChatAsync(cfg, system, user, 64, 0.88, token);
            string line = StripSpeakerPrefix(SanitizeSingleLine(raw ?? string.Empty, 120), personaName);
            return line.Length >= 2 ? line : null;
        }

        internal static async Task<List<(string Nick, string Text)>?> GenerateBanterAsync(IReadOnlyList<string> candidateNames, int localHour, CancellationToken token)
        {
            if (!IsEnabled || candidateNames.Count < 2)
                return null;
            AiConfig? cfg = LoadConfig();
            if (cfg is null)
                return null;

            string names = string.Join(", ", candidateNames);
            string context = FormatHistory(SnapshotHistory());
            string system =
                "Write a realistic, lively 2 or 3 message World Chat snippet for Punishing: Gray Raven players. " +
                $"Only use these exact player names: {names}. " +
                "Mix casual Indonesian and English gamer slang naturally (gacha, warzone, ppc, boss parry, story, coating, serum, BGM, lobby, dorm, overclock). " +
                "Format strictly as one line per message: `Name: message`. Max 14 words per line. No markdown, no quotes, no numbering, no narration.";
            string user = string.IsNullOrEmpty(context)
                ? $"Local hour is {localHour:00}:00. Start a fresh casual PGR World Chat exchange."
                : $"Local hour is {localHour:00}:00. Recent chat:\n{context}\nWrite a fresh follow-up or new topic.";

            string? raw = await CallChatAsync(cfg, system, user, 140, 0.92, token);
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
