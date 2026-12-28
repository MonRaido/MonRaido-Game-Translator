using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace MonRaido.Mod.BepInEx;

/// <summary>
/// Zero-dependency HTTP multi-engine translator for both BepInEx 5 (Mono) and
/// BepInEx 6 (IL2CPP) using HttpWebRequest so no System.Net.Http / System.Text.Json
/// assembly refs are needed inside the game runtime.
/// </summary>
public static class RuntimeTranslator
{
    private static readonly Regex PlaceholderRegex = new(
        @"(<\/?[a-zA-Z][a-zA-Z0-9#=\-._\s""'%,()]*\/?>|\{\d+(?::[^}]+)?\}|%(?:\d+\$)?[+-0 #]*(?:\d+)?(?:\.\d+)?[sdifuxXeEgGcp%]|[\r\n\t]+)",
        RegexOptions.Compiled);

    public static string Translate(string sourceText, RuntimeSettings settings)
    {
        if (string.IsNullOrWhiteSpace(sourceText) || settings.Engine == RuntimeEngineKind.Offline)
        {
            return string.Empty;
        }

        var tokens = new List<string>();
        var masked = Mask(sourceText, tokens);

        var rawTranslated = settings.Engine switch
        {
            RuntimeEngineKind.NllbLocal => CallNllb(masked, settings),
            RuntimeEngineKind.GoogleFree => CallGoogleFree(masked, settings),
            RuntimeEngineKind.DeepL => CallDeepL(masked, settings),
            RuntimeEngineKind.OpenAiCompatible => CallOpenAiCompatible(masked, settings),
            _ => string.Empty
        };

        if (string.IsNullOrWhiteSpace(rawTranslated))
        {
            return string.Empty;
        }

        return Restore(rawTranslated, tokens);
    }

    /// <summary>
    /// Detects outbound network/firewall/DNS blocks (e.g. game blocked by Windows Firewall)
    /// and returns a clear Turkish warning for the in-game overlay. Returns null for non-network errors.
    /// </summary>
    public static string? FormatNetworkBlockWarning(Exception? ex, RuntimeEngineKind engine)
    {
        if (ex == null || engine == RuntimeEngineKind.Offline)
        {
            return null;
        }

        bool isDns = false;
        bool isConnect = false;
        bool isTimeout = false;
        bool isSsl = false;

        for (var cur = ex; cur != null; cur = cur.InnerException)
        {
            if (cur is WebException wex)
            {
                switch (wex.Status)
                {
                    case WebExceptionStatus.NameResolutionFailure:
                    case WebExceptionStatus.ProxyNameResolutionFailure:
                        isDns = true;
                        break;
                    case WebExceptionStatus.ConnectFailure:
                    case WebExceptionStatus.SendFailure:
                    case WebExceptionStatus.ReceiveFailure:
                    case WebExceptionStatus.ConnectionClosed:
                    case WebExceptionStatus.RequestCanceled:
                        isConnect = true;
                        break;
                    case WebExceptionStatus.Timeout:
                        isTimeout = true;
                        break;
                    case WebExceptionStatus.TrustFailure:
                    case WebExceptionStatus.SecureChannelFailure:
                        isSsl = true;
                        break;
                }
            }

            var typeName = cur.GetType().Name;
            if (typeName.IndexOf("SocketException", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                isConnect = true;
            }

            var msg = cur.Message ?? string.Empty;
            if (msg.IndexOf("getaddrinfo", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("could not be resolved", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("name or service not known", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("no such host", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                isDns = true;
            }
            else if (msg.IndexOf("actively refused", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     msg.IndexOf("unable to connect", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     msg.IndexOf("connection refused", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     msg.IndexOf("network is unreachable", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                isConnect = true;
            }
            else if (msg.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                isTimeout = true;
            }
        }

        if (!isDns && !isConnect && !isTimeout && !isSsl)
        {
            return null;
        }

        if (engine == RuntimeEngineKind.NllbLocal || engine == RuntimeEngineKind.OpenAiCompatible)
        {
            return $"UYARI: Yerel/API sunucusuna ulaşılamadı ({engine}). Sunucunun açık olduğundan emin olun veya Google/Offline seçin.";
        }

        if (isDns)
        {
            return $"UYARI: İnternet/DNS çıkışı engelli (güvenlik duvarı?). {engine} çalışmıyor → NLLB (yerel) veya Offline sözlük kullanın.";
        }

        if (isSsl)
        {
            return $"UYARI: SSL/TLS bağlantısı başarısız ({engine}). NLLB (yerel) veya Offline sözlük kullanabilirsiniz.";
        }

        return $"UYARI: {engine} bağlantısı engellendi/zaman aşımı. Güvenlik duvarını kontrol edin veya NLLB/Offline kullanın.";
    }

    public static string Mask(string input, List<string> tokens)
    {
        tokens.Clear();
        return PlaceholderRegex.Replace(input, match =>
        {
            var idx = tokens.Count;
            tokens.Add(match.Value);
            return $"[[P{idx}]]";
        });
    }

    public static string Restore(string translated, List<string> tokens)
    {
        var result = translated;
        for (var i = 0; i < tokens.Count; i++)
        {
            result = result.Replace($"[[P{i}]]", tokens[i], StringComparison.OrdinalIgnoreCase);
            // Some neural models add spaces inside brackets like "[[ P0 ]]".
            result = result.Replace($"[[ P{i} ]]", tokens[i], StringComparison.OrdinalIgnoreCase);
        }

        return result;
    }

    public static string ToNllbCode(string? code, string sourceText, string fallback)
    {
        if (string.IsNullOrWhiteSpace(code) || code!.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            return DetectNllbScript(sourceText);
        }

        var trimmed = code.Trim();
        if (trimmed.Contains("_"))
        {
            return trimmed;
        }

        return trimmed.ToLowerInvariant() switch
        {
            "en" => HasCyrillic(sourceText) ? "rus_Cyrl" : "eng_Latn",
            "tr" => "tur_Latn",
            "ru" => "rus_Cyrl",
            "de" => "deu_Latn",
            "fr" => "fra_Latn",
            "es" => "spa_Latn",
            "it" => "ita_Latn",
            "pt" => "por_Latn",
            "pl" => "pol_Latn",
            "nl" => "nld_Latn",
            "uk" => "ukr_Cyrl",
            "cs" => "ces_Latn",
            "ja" => "jpn_Jpan",
            "ko" => "kor_Hang",
            "zh" => "zho_Hans",
            "ar" => "arb_Arab",
            _ => fallback
        };
    }

    public static string DetectNllbScript(string text)
    {
        foreach (var ch in text)
        {
            if (ch >= '\u0400' && ch <= '\u04FF') return "rus_Cyrl";
            if (ch >= '\u3040' && ch <= '\u30FF') return "jpn_Jpan";
            if (ch >= '\uAC00' && ch <= '\uD7AF') return "kor_Hang";
            if (ch >= '\u4E00' && ch <= '\u9FFF') return "zho_Hans";
        }

        return "eng_Latn";
    }

    public static string ParseNllbResponse(string body)
    {
        var trimmed = (body ?? string.Empty).Trim();
        if (trimmed.StartsWith("{"))
        {
            foreach (var key in new[] { "result", "translation", "translated_text", "translatedText", "text" })
            {
                var found = ExtractJsonStringField(trimmed, key);
                if (!string.IsNullOrEmpty(found))
                {
                    return found!;
                }
            }
        }

        return trimmed.Trim('"');
    }

    public static string ParseGoogleFreeResponse(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return string.Empty;
        }

        // Response shape: [[["translated","source",null,null,10],...],...]
        var sb = new StringBuilder();
        var i = 0;
        while (i < body.Length && body[i] != '[') i++;
        if (i >= body.Length) return string.Empty;
        i++;
        while (i < body.Length && char.IsWhiteSpace(body[i])) i++;
        if (i >= body.Length || body[i] != '[') return string.Empty;
        i++;

        while (i < body.Length)
        {
            while (i < body.Length && (char.IsWhiteSpace(body[i]) || body[i] == ',')) i++;
            if (i >= body.Length || body[i] == ']') break;
            if (body[i] != '[') break;
            i++;
            while (i < body.Length && char.IsWhiteSpace(body[i])) i++;
            if (i < body.Length && body[i] == '"')
            {
                var segment = ReadJsonString(body, ref i);
                sb.Append(segment);
            }

            // Skip to closing ']' of segment tuple.
            var depth = 1;
            var inStr = false;
            while (i < body.Length && depth > 0)
            {
                var ch = body[i++];
                if (inStr)
                {
                    if (ch == '\\') { i++; continue; }
                    if (ch == '"') inStr = false;
                }
                else
                {
                    if (ch == '"') inStr = true;
                    else if (ch == '[') depth++;
                    else if (ch == ']') depth--;
                }
            }
        }

        return sb.ToString();
    }

    public static string ParseDeepLResponse(string body) =>
        ExtractJsonStringField(body, "text") ?? string.Empty;

    public static string ParseOpenAiResponse(string body) =>
        ExtractJsonStringField(body, "content") ?? string.Empty;

    private static string CallNllb(string masked, RuntimeSettings settings)
    {
        var sourceCode = ToNllbCode(settings.SourceLanguage, masked, "eng_Latn");
        var targetCode = ToNllbCode(settings.TargetLanguage, "tr", "tur_Latn");
        var sep = settings.NllbEndpoint.Contains("?") ? "&" : "?";
        var url = $"{settings.NllbEndpoint}{sep}text={Uri.EscapeDataString(masked)}&source={Uri.EscapeDataString(sourceCode)}&target={Uri.EscapeDataString(targetCode)}";
        var body = HttpGet(url, timeoutMs: 12000);
        return ParseNllbResponse(body);
    }

    private static string CallGoogleFree(string masked, RuntimeSettings settings)
    {
        var sl = string.IsNullOrWhiteSpace(settings.SourceLanguage) ? "auto" : settings.SourceLanguage.Trim();
        var tl = string.IsNullOrWhiteSpace(settings.TargetLanguage) ? "tr" : settings.TargetLanguage.Trim();
        var url = $"https://translate.googleapis.com/translate_a/single?client=gtx&sl={Uri.EscapeDataString(sl)}&tl={Uri.EscapeDataString(tl)}&dt=t&q={Uri.EscapeDataString(masked)}";
        var body = HttpGet(url, timeoutMs: 10000);
        return ParseGoogleFreeResponse(body);
    }

    private static string CallDeepL(string masked, RuntimeSettings settings)
    {
        var tl = settings.TargetLanguage.Trim().ToUpperInvariant();
        var json = $"{{\"text\":[\"{EscapeJson(masked)}\"],\"target_lang\":\"{EscapeJson(tl)}\"}}";
        var headers = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(settings.ApiKey))
        {
            headers["Authorization"] = $"DeepL-Auth-Key {settings.ApiKey.Trim()}";
        }

        var body = HttpPostJson(settings.DeepLEndpoint, json, headers, timeoutMs: 12000);
        return ParseDeepLResponse(body);
    }

    private static string CallOpenAiCompatible(string masked, RuntimeSettings settings)
    {
        var system = $"Translate this video game UI text from '{settings.SourceLanguage}' to '{settings.TargetLanguage}'. Keep [[P0]], [[P1]] markers unchanged. Return ONLY the translated text.";
        var json = $"{{\"model\":\"{EscapeJson(settings.OpenAiModel)}\",\"temperature\":0.2,\"messages\":[{{\"role\":\"system\",\"content\":\"{EscapeJson(system)}\"}},{{\"role\":\"user\",\"content\":\"{EscapeJson(masked)}\"}}]}}";

        var headers = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(settings.ApiKey))
        {
            headers["Authorization"] = $"Bearer {settings.ApiKey.Trim()}";
        }

        var body = HttpPostJson(settings.OpenAiEndpoint, json, headers, timeoutMs: 20000);
        return ParseOpenAiResponse(body).Trim();
    }

    private static string HttpGet(string url, int timeoutMs)
    {
#pragma warning disable SYSLIB0014
        var req = (HttpWebRequest)WebRequest.Create(url);
        req.Method = "GET";
#pragma warning restore SYSLIB0014
        req.Timeout = timeoutMs;
        req.ReadWriteTimeout = timeoutMs;
        req.UserAgent = "MonRaidoGameTranslator/0.4";

        using var resp = (HttpWebResponse)req.GetResponse();
        using var stream = resp.GetResponseStream();
        if (stream == null) return string.Empty;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static string HttpPostJson(string url, string jsonBody, Dictionary<string, string> headers, int timeoutMs)
    {
#pragma warning disable SYSLIB0014
        var req = (HttpWebRequest)WebRequest.Create(url);
        req.Method = "POST";
#pragma warning restore SYSLIB0014
        req.ContentType = "application/json; charset=utf-8";
        req.Timeout = timeoutMs;
        req.ReadWriteTimeout = timeoutMs;
        req.UserAgent = "MonRaidoGameTranslator/0.4";

        foreach (var kvp in headers)
        {
            req.Headers[kvp.Key] = kvp.Value;
        }

        var payload = Encoding.UTF8.GetBytes(jsonBody);
        req.ContentLength = payload.Length;
        using (var reqStream = req.GetRequestStream())
        {
            reqStream.Write(payload, 0, payload.Length);
        }

        using var resp = (HttpWebResponse)req.GetResponse();
        using var stream = resp.GetResponseStream();
        if (stream == null) return string.Empty;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static bool HasCyrillic(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] >= '\u0400' && text[i] <= '\u04FF')
            {
                return true;
            }
        }

        return false;
    }

    private static string EscapeJson(string value)
    {
        var sb = new StringBuilder(value.Length + 8);
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default: sb.Append(ch); break;
            }
        }

        return sb.ToString();
    }

    private static string? ExtractJsonStringField(string json, string fieldName)
    {
        var needle = $"\"{fieldName}\"";
        var idx = json.IndexOf(needle, StringComparison.Ordinal);
        while (idx >= 0)
        {
            var pos = idx + needle.Length;
            while (pos < json.Length && char.IsWhiteSpace(json[pos])) pos++;
            if (pos < json.Length && json[pos] == ':')
            {
                pos++;
                while (pos < json.Length && char.IsWhiteSpace(json[pos])) pos++;
                if (pos < json.Length && json[pos] == '"')
                {
                    return ReadJsonString(json, ref pos);
                }
            }

            idx = json.IndexOf(needle, idx + needle.Length, StringComparison.Ordinal);
        }

        return null;
    }

    private static string ReadJsonString(string json, ref int pos)
    {
        var sb = new StringBuilder();
        pos++; // skip opening quote
        while (pos < json.Length)
        {
            var ch = json[pos++];
            if (ch == '"')
            {
                break;
            }

            if (ch == '\\' && pos < json.Length)
            {
                var esc = json[pos++];
                switch (esc)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (pos + 4 <= json.Length &&
                            int.TryParse(json.Substring(pos, 4), System.Globalization.NumberStyles.HexNumber, null, out var code))
                        {
                            sb.Append((char)code);
                            pos += 4;
                        }
                        break;
                    default:
                        sb.Append(esc);
                        break;
                }
            }
            else
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }
}
