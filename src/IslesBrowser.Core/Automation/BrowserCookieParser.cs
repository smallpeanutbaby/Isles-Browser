using System.Globalization;
using System.Text.Json;

namespace IslesBrowser.Core.Automation;

/// <summary>
/// 多格式浏览器 Cookie 解析器与序列化器：支持标准 JSON 数组、Playwright/CDP 包装对象（<c>{"cookies":[...]}</c>）、
/// Cookie-Editor（<c>expirationDate</c> / <c>no_restriction</c>）以及 Netscape <c>cookies.txt</c> 文本格式。
/// 全部错误输出均严格脱敏，不泄露任何 Cookie 值。
/// </summary>
public static class BrowserCookieParser
{
    /// <summary>
    /// 单次导入允许解析的最大 Cookie 数量上限，防止超大输入导致内存耗尽。
    /// </summary>
    public const int MaxCookiesPerImport = 10_000;

    /// <summary>
    /// 自动识别输入文本格式（JSON 数组、含 <c>cookies</c> 属性的 JSON 对象或 Netscape <c>cookies.txt</c>）并解析为归一化 <see cref="BrowserCookie"/> 列表。
    /// </summary>
    /// <param name="rawText">
    /// 原始 Cookie 导入文本。
    /// </param>
    /// <returns>
    /// 解析结果，包含有效 Cookie 列表与脱敏错误清单。
    /// </returns>
    public static CookieImportParseResult Parse(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return new CookieImportParseResult([], [new CookieImportError(1, "Input cookie payload is empty.")]);
        }

        var trimmedStart = rawText.TrimStart();
        if (trimmedStart[0] is '[' or '{')
        {
            return ParseJson(trimmedStart.TrimEnd());
        }

        // Netscape 格式第 7 列（Cookie 值）可能为空且以制表符结尾，此处绝不可 TrimEnd 去掉尾部制表符。
        return ParseNetscapeText(rawText);
    }

    /// <summary>
    /// 将 Cookie 导出封套序列化为缩进 JSON 文本。
    /// </summary>
    /// <param name="envelope">
    /// 待序列化的 Cookie 导出封套。
    /// </param>
    /// <returns>
    /// UTF-8 友好的 JSON 字符串。
    /// </returns>
    public static string SerializeEnvelope(CookieExportEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return JsonSerializer.Serialize(envelope, AutomationCoreJsonContext.Default.CookieExportEnvelope);
    }

    /// <summary>
    /// 将 Cookie 列表序列化为标准 JSON 数组。
    /// </summary>
    /// <param name="cookies">
    /// 待序列化的 Cookie 列表。
    /// </param>
    /// <returns>
    /// JSON 数组文本。
    /// </returns>
    public static string SerializeList(IReadOnlyList<BrowserCookie> cookies)
    {
        ArgumentNullException.ThrowIfNull(cookies);
        return JsonSerializer.Serialize(cookies, AutomationCoreJsonContext.Default.IReadOnlyListBrowserCookie);
    }

    /// <summary>
    /// 归一化各种浏览器导出插件的 <c>SameSite</c> 字符串为 CDP 标准值（<c>Strict</c> / <c>Lax</c> / <c>None</c> / <see langword="null"/>）。
    /// </summary>
    /// <param name="rawSameSite">
    /// 原始 <c>sameSite</c> 字符串。
    /// </param>
    /// <returns>
    /// 归一化后的策略名，或无需显式传递时返回 <see langword="null"/>。
    /// </returns>
    public static string? NormalizeSameSite(string? rawSameSite)
    {
        if (string.IsNullOrWhiteSpace(rawSameSite))
        {
            return null;
        }

        return rawSameSite.Trim().ToLowerInvariant() switch
        {
            "strict" => "Strict",
            "lax" => "Lax",
            "none" or "no_restriction" => "None",
            "unspecified" or "default" => null,
            _ => null,
        };
    }

    /// <summary>
    /// 解析 JSON 数组或含 <c>cookies</c> 属性的 JSON 对象。
    /// </summary>
    /// <param name="json">
    /// 去除首尾空白后的 JSON 文本。
    /// </param>
    /// <returns>
    /// 解析结果对象。
    /// </returns>
    private static CookieImportParseResult ParseJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            JsonElement arrayElement;
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                arrayElement = doc.RootElement;
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                TryGetPropertyIgnoreCase(doc.RootElement, "cookies", out var wrapped) &&
                wrapped.ValueKind == JsonValueKind.Array)
            {
                arrayElement = wrapped;
            }
            else
            {
                return new CookieImportParseResult([], [new CookieImportError(1, "JSON payload must be a cookie array or an object with a 'cookies' array.")]);
            }

            var cookies = new List<BrowserCookie>();
            var errors = new List<CookieImportError>();
            var index = 0;

            foreach (var item in arrayElement.EnumerateArray())
            {
                index++;
                if (cookies.Count >= MaxCookiesPerImport)
                {
                    errors.Add(new CookieImportError(index, $"Exceeded maximum cookie import limit ({MaxCookiesPerImport})."));
                    break;
                }

                if (item.ValueKind != JsonValueKind.Object)
                {
                    errors.Add(new CookieImportError(index, "Cookie entry must be a JSON object."));
                    continue;
                }

                var parsed = TryParseJsonCookieObject(item, out var errorMessage);
                if (parsed is null)
                {
                    errors.Add(new CookieImportError(index, errorMessage ?? "Invalid cookie entry."));
                    continue;
                }

                cookies.Add(parsed);
            }

            return new CookieImportParseResult(cookies, errors);
        }
        catch (JsonException)
        {
            return new CookieImportParseResult([], [new CookieImportError(1, "Malformed JSON cookie payload.")]);
        }
    }

    /// <summary>
    /// 解析单个 JSON Cookie 对象并执行必填字段与策略一致性校验。
    /// </summary>
    /// <param name="obj">
    /// JSON 对象元素。
    /// </param>
    /// <param name="error">
    /// 解析失败时的脱敏错误消息。
    /// </param>
    /// <returns>
    /// 解析成功返回 <see cref="BrowserCookie"/>，失败返回 <see langword="null"/>。
    /// </returns>
    private static BrowserCookie? TryParseJsonCookieObject(JsonElement obj, out string? error)
    {
        error = null;
        var name = GetOptionalString(obj, "name")?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            error = "Cookie 'name' is required.";
            return null;
        }

        if (ContainsControlChars(name))
        {
            error = "Cookie 'name' contains invalid control characters.";
            return null;
        }

        var value = GetOptionalString(obj, "value") ?? string.Empty;
        var domain = GetOptionalString(obj, "domain")?.Trim();
        var url = GetOptionalString(obj, "url")?.Trim();

        if (string.IsNullOrEmpty(domain) && string.IsNullOrEmpty(url))
        {
            error = "Cookie must specify either 'domain' or 'url'.";
            return null;
        }

        if (!string.IsNullOrEmpty(url))
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var parsedUrl) ||
                (parsedUrl.Scheme != Uri.UriSchemeHttp && parsedUrl.Scheme != Uri.UriSchemeHttps))
            {
                error = "Cookie 'url' must be an absolute HTTP or HTTPS URI.";
                return null;
            }
        }

        var path = GetOptionalString(obj, "path")?.Trim();
        if (string.IsNullOrEmpty(path))
        {
            path = "/";
        }

        var httpOnly = GetOptionalBool(obj, "httpOnly");
        var secure = GetOptionalBool(obj, "secure");
        var session = GetOptionalBool(obj, "session");
        var sameSite = NormalizeSameSite(GetOptionalString(obj, "sameSite"));

        if (string.Equals(sameSite, "None", StringComparison.Ordinal))
        {
            secure = true;
        }

        double? expires = null;
        if (TryGetOptionalNumber(obj, "expires", out var expVal) ||
            TryGetOptionalNumber(obj, "expirationDate", out expVal))
        {
            if (!double.IsFinite(expVal))
            {
                error = "Cookie expiration must be a finite Unix timestamp.";
                return null;
            }

            if (expVal > 0 && !session)
            {
                expires = expVal;
            }
            else
            {
                session = true;
            }
        }
        else
        {
            session = true;
        }

        return new BrowserCookie
        {
            Name = name,
            Value = value,
            Domain = string.IsNullOrEmpty(domain) ? null : domain,
            Path = path,
            Url = string.IsNullOrEmpty(url) ? null : url,
            Expires = expires,
            HttpOnly = httpOnly,
            Secure = secure,
            SameSite = sameSite,
            Session = session,
        };
    }

    /// <summary>
    /// 解析 Netscape HTTP Cookie 文件格式（支持 <c>#HttpOnly_</c> 前缀行）。
    /// </summary>
    /// <param name="text">
    /// 多行 Netscape Cookie 文本。
    /// </param>
    /// <returns>
    /// 解析结果对象。
    /// </returns>
    private static CookieImportParseResult ParseNetscapeText(string text)
    {
        var cookies = new List<BrowserCookie>();
        var errors = new List<CookieImportError>();
        var lines = text.Split('\n');

        for (var i = 0; i < lines.Length; i++)
        {
            var lineNo = i + 1;
            var rawLine = lines[i].TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(rawLine))
            {
                continue;
            }

            var httpOnly = false;
            var effectiveLine = rawLine;
            if (effectiveLine.StartsWith("#HttpOnly_", StringComparison.OrdinalIgnoreCase))
            {
                httpOnly = true;
                effectiveLine = effectiveLine["#HttpOnly_".Length..];
            }
            else if (effectiveLine.TrimStart().StartsWith('#'))
            {
                continue;
            }

            if (cookies.Count >= MaxCookiesPerImport)
            {
                errors.Add(new CookieImportError(lineNo, $"Exceeded maximum cookie import limit ({MaxCookiesPerImport})."));
                break;
            }

            var cols = effectiveLine.Split('\t');
            if (cols.Length < 7)
            {
                errors.Add(new CookieImportError(lineNo, "Expected 7 tab-separated Netscape cookie columns."));
                continue;
            }

            var domain = cols[0].Trim();
            var path = string.IsNullOrWhiteSpace(cols[2]) ? "/" : cols[2].Trim();
            var secure = string.Equals(cols[3].Trim(), "TRUE", StringComparison.OrdinalIgnoreCase);
            var expText = cols[4].Trim();
            var name = cols[5].Trim();
            var value = cols[6];

            if (string.IsNullOrEmpty(domain) || string.IsNullOrEmpty(name))
            {
                errors.Add(new CookieImportError(lineNo, "Netscape cookie domain and name must not be empty."));
                continue;
            }

            if (!double.TryParse(expText, NumberStyles.Float, CultureInfo.InvariantCulture, out var exp) || !double.IsFinite(exp))
            {
                errors.Add(new CookieImportError(lineNo, "Netscape cookie expiration timestamp is invalid."));
                continue;
            }

            var isSession = exp <= 0;
            cookies.Add(new BrowserCookie
            {
                Name = name,
                Value = value,
                Domain = domain,
                Path = path,
                Expires = isSession ? null : exp,
                HttpOnly = httpOnly,
                Secure = secure,
                Session = isSession,
            });
        }

        return new CookieImportParseResult(cookies, errors);
    }

    /// <summary>
    /// 按大小写不敏感查找 JSON 对象属性。
    /// </summary>
    /// <param name="element">目标 JSON 对象。</param>
    /// <param name="propertyName">属性名。</param>
    /// <param name="value">输出属性值。</param>
    /// <returns>存在返回 <see langword="true"/>。</returns>
    private static bool TryGetPropertyIgnoreCase(JsonElement element, string propertyName, out JsonElement value)
    {
        if (element.TryGetProperty(propertyName, out value))
        {
            return true;
        }

        foreach (var prop in element.EnumerateObject())
        {
            if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    /// <summary>
    /// 读取可选字符串属性。
    /// </summary>
    /// <param name="obj">JSON 对象。</param>
    /// <param name="propertyName">属性名。</param>
    /// <returns>字符串值或 <see langword="null"/>。</returns>
    private static string? GetOptionalString(JsonElement obj, string propertyName) =>
        TryGetPropertyIgnoreCase(obj, propertyName, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;

    /// <summary>
    /// 读取可选布尔属性。
    /// </summary>
    /// <param name="obj">JSON 对象。</param>
    /// <param name="propertyName">属性名。</param>
    /// <returns>布尔值（缺失或类型不匹配返回 <see langword="false"/>）。</returns>
    private static bool GetOptionalBool(JsonElement obj, string propertyName) =>
        TryGetPropertyIgnoreCase(obj, propertyName, out var el) && el.ValueKind == JsonValueKind.True;

    /// <summary>
    /// 尝试读取可选数值属性。
    /// </summary>
    /// <param name="obj">JSON 对象。</param>
    /// <param name="propertyName">属性名。</param>
    /// <param name="value">输出浮点数。</param>
    /// <returns>读取成功返回 <see langword="true"/>。</returns>
    private static bool TryGetOptionalNumber(JsonElement obj, string propertyName, out double value)
    {
        if (TryGetPropertyIgnoreCase(obj, propertyName, out var el) &&
            el.ValueKind == JsonValueKind.Number &&
            el.TryGetDouble(out value))
        {
            return true;
        }

        value = 0;
        return false;
    }

    /// <summary>
    /// 检查字符串是否包含控制字符（换行、回车、空字符等）。
    /// </summary>
    /// <param name="text">待检文本。</param>
    /// <returns>包含控制字符返回 <see langword="true"/>。</returns>
    private static bool ContainsControlChars(string text)
    {
        foreach (var ch in text)
        {
            if (char.IsControl(ch))
            {
                return true;
            }
        }

        return false;
    }
}
