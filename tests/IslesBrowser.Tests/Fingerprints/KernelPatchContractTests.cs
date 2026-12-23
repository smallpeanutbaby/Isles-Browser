using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
using Xunit;

namespace IslesBrowser.Tests.Fingerprints;

/// <summary>
/// 跨语言契约守卫测试：直接解析 <c>kernel/patches/series</c> 中所有修改 <c>components/fury/fury_config.cc</c> 的 C++ 强校验规则表
/// （含 <c>isles-0010</c>、<c>isles-0016</c>、<c>isles-0017</c>），并按精确去重后的 75 条规则校验形状、必填项与全部 C++ <c>CheckValues</c> 值域语义。
/// </summary>
public sealed partial class KernelPatchContractTests
{
    private static readonly Guid FixedContractProfileId = Guid.Parse("aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee");
    private static readonly DateTimeOffset FixedTimestamp = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly string[] ValidVoiceModes = ["local", "remote"];
    private static readonly string[] ValidNetEffectiveTypes = ["slow-2g", "2g", "3g", "4g"];

    /// <summary>
    /// 验证全部地区与离线默认预设生成的指纹 JSON 100% 满足 C++ <c>fury_config.cc</c> 的 75 条规则表及全部 <c>CheckValues</c> 值域与跨字段一致性约束。
    /// </summary>
    /// <param name="countryCode">出口国家代码（为空表示离线回退预设）。</param>
    /// <param name="timezone">可选出口 IANA 时区。</param>
    [Theory]
    [InlineData(null, null)]
    [InlineData("US", "America/Los_Angeles")]
    [InlineData("JP", "Asia/Tokyo")]
    [InlineData("DE", "Europe/Berlin")]
    [InlineData("GB", "Europe/London")]
    [InlineData("SG", "Asia/Singapore")]
    [InlineData("HK", "Asia/Hong_Kong")]
    [InlineData("TW", "Asia/Taipei")]
    [InlineData("CN", "Asia/Shanghai")]
    public void ToKernelJson_SatisfiesAllCppValidatorShapeAndValueRulesAcrossAllRegions(string? countryCode, string? timezone)
    {
        var rules = LoadEffectiveCppRules();
        Assert.Equal(75, rules.Count);
        Assert.Equal(rules.Count, rules.Select(r => r.Pattern).Distinct(StringComparer.Ordinal).Count());

        var kernelVersion = File.ReadAllText(Path.Combine(FindRepoRoot(), "kernel", "patches", "CHROMIUM_VERSION")).Trim();
        var profile = new BrowserProfile(FixedContractProfileId, $"Contract-{countryCode ?? "Default"}", "Contract", null, null, FixedTimestamp, FixedTimestamp);
        var egress = countryCode is null
            ? null
            : new EgressNetworkInfo("203.0.113.77", countryCode, timezone, 35.0, 139.0);

        var persona = FingerprintPersonaGenerator.Generate(profile, kernelVersion, egress);
        var json = FingerprintPersonaGenerator.ToKernelJson(persona);

        using var doc = JsonDocument.Parse(json);
        Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);

        var emittedLeaves = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        CollectLeaves(doc.RootElement, string.Empty, rules, emittedLeaves);

        // 1. 每个 C# 输出的叶子键必须在去重后的 C++ kRules 白名单内，且 JSON 类型严格符合 Kind 定义。
        foreach (var (path, value) in emittedLeaves)
        {
            var matched = rules.FirstOrDefault(r => MatchesPattern(r.Pattern, path, prefixOnly: false));
            Assert.True(matched is not null, $"C# emitted key '{path}' is NOT in C++ fury_config.cc kRules whitelist.");
            Assert.True(
                MatchesKind(matched.Kind, value),
                $"C# emitted key '{path}' has JSON kind '{value.ValueKind}' which does not match C++ rule Kind::{matched.Kind}.");
        }

        // 2. C++ kRules 中每个 required == true 的必填键必须被 C# 输出覆盖。
        foreach (var rule in rules.Where(r => r.Required))
        {
            Assert.True(
                emittedLeaves.ContainsKey(rule.Pattern),
                $"C++ fury_config.cc required key '{rule.Pattern}' is missing from FingerprintPersonaGenerator.ToKernelJson output.");
        }

        // 3. 镜像执行 isles-0010 / isles-0016 / isles-0017 CheckValues 全部值域与跨字段一致性校验。
        AssertCppCheckValues(emittedLeaves);
    }

    /// <summary>
    /// 验证 <c>isles-0017-webgpu-matches-webgl.patch</c> 的 <c>gpu.noWebgpuAdapter</c> 互斥约束分支：
    /// 仅设 <c>noWebgpuAdapter=true</c> 时合法，若同时携带 <c>gpu.webgpu.vendor</c> 或 <c>architecture</c> 则触发冲突拒绝。
    /// </summary>
    [Fact]
    public void WebGpuAdapterContract_EnforcesNoWebgpuAdapterMutualExclusion()
    {
        var rules = LoadEffectiveCppRules();

        using var noAdapterDoc = JsonDocument.Parse("""
            {
              "gpu": {
                "noWebgpuAdapter": true,
                "webglParams": { "UNMASKED_VENDOR_WEBGL": "Google Inc. (NVIDIA)" }
              }
            }
            """);
        var validNoAdapterLeaves = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        CollectLeaves(noAdapterDoc.RootElement, string.Empty, rules, validNoAdapterLeaves);
        AssertWebGpuMatchesWebGl(validNoAdapterLeaves);

        using var conflictDoc = JsonDocument.Parse("""
            {
              "gpu": {
                "noWebgpuAdapter": true,
                "webgpu": { "vendor": "nvidia" },
                "webglParams": { "UNMASKED_VENDOR_WEBGL": "Google Inc. (NVIDIA)" }
              }
            }
            """);
        var conflictLeaves = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        CollectLeaves(conflictDoc.RootElement, string.Empty, rules, conflictLeaves);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertWebGpuMatchesWebGl(conflictLeaves));
    }

    /// <summary>
    /// 镜像执行 C++ <c>isles-0010</c> / <c>isles-0016</c> / <c>isles-0017</c> 中 <c>CheckValues</c> 的全量语义校验。
    /// </summary>
    /// <param name="leaves">按点分路径索引的全部 JSON 叶子元素。</param>
    private static void AssertCppCheckValues(Dictionary<string, JsonElement> leaves)
    {
        Assert.Equal(1, leaves["schema_version"].GetInt32());

        var languages = leaves["navigator.languages"].EnumerateArray().Select(e => e.GetString()).ToArray();
        Assert.NotEmpty(languages);
        Assert.All(languages, lang => Assert.False(string.IsNullOrEmpty(lang)));

        var cores = leaves["navigator.hardwareConcurrency"].GetDouble();
        Assert.InRange(cores, 1, 128);

        var memory = leaves["navigator.deviceMemory"].GetDouble();
        Assert.Contains(memory, new double[] { 2, 4, 8, 16, 32 });

        if (leaves.TryGetValue("navigator.maxTouchPoints", out var touch))
        {
            Assert.InRange(touch.GetDouble(), 0, 32);
        }

        var width = leaves["screen.width"].GetDouble();
        var height = leaves["screen.height"].GetDouble();
        Assert.InRange(width, 320, 16384);
        Assert.InRange(height, 320, 16384);
        Assert.InRange(leaves["screen.availWidth"].GetDouble(), 1, width);
        Assert.InRange(leaves["screen.availHeight"].GetDouble(), 1, height);
        Assert.InRange(leaves["screen.devicePixelRatio"].GetDouble(), 0.5, 5);
        Assert.Contains(leaves["screen.colorDepth"].GetDouble(), new double[] { 24, 30, 32, 48 });

        if (leaves.TryGetValue("mobile.enabled", out var mobile))
        {
            Assert.False(mobile.GetBoolean());
        }

        Assert.Equal("disable_non_proxied_udp", leaves["webrtc.ipHandlingPolicy"].GetString());
        Assert.True(FingerprintPersonaGenerator.IsValidIpv4(leaves["webrtc.publicIp"].GetString()));

        Assert.False(string.IsNullOrEmpty(leaves["locale.timezone"].GetString()));
        Assert.False(string.IsNullOrEmpty(leaves["locale.locale"].GetString()));

        Assert.InRange(leaves["geolocation.latitude"].GetDouble(), -90, 90);
        Assert.InRange(leaves["geolocation.longitude"].GetDouble(), -180, 180);
        if (leaves.TryGetValue("geolocation.accuracy", out var accuracy))
        {
            Assert.True(accuracy.GetDouble() > 0);
        }

        Assert.InRange(leaves["battery.level"].GetDouble(), 0, 1);

        var voices = leaves["speech.voiceList"].EnumerateArray().Select(e => e.GetString() ?? string.Empty).ToArray();
        Assert.NotEmpty(voices);
        foreach (var entry in voices)
        {
            var parts = entry.Split('|');
            Assert.Equal(3, parts.Length);
            Assert.False(string.IsNullOrWhiteSpace(parts[0]));
            Assert.False(string.IsNullOrWhiteSpace(parts[1]));
            Assert.Contains(parts[2], ValidVoiceModes);
        }

        var hasFontsHidden = leaves.TryGetValue("fontsHidden", out var fh) && fh.GetArrayLength() > 0;
        var hasFonts = leaves.TryGetValue("fonts", out var f) && f.GetArrayLength() > 0;
        Assert.True(hasFontsHidden || hasFonts, "One of fontsHidden / fonts must be non-empty.");

        AssertWebGpuMatchesWebGl(leaves);

        if (leaves.TryGetValue("netinfo.effectiveType", out var netType))
        {
            Assert.Contains(netType.GetString(), ValidNetEffectiveTypes);
        }

        // 额外确认数值格式与版本四段式解析无本地化小数点问题。
        Assert.True(double.TryParse(leaves["screen.devicePixelRatio"].GetRawText(), NumberStyles.Float, CultureInfo.InvariantCulture, out _));
    }

    /// <summary>
    /// 镜像 <c>isles-0017-webgpu-matches-webgl.patch</c> 的双分支校验规则：
    /// 当 <c>gpu.noWebgpuAdapter</c> 为 <see langword="true"/> 时禁止同时出现 <c>gpu.webgpu.vendor/architecture</c>；
    /// 否则二者均必填且 vendor 必须匹配 <c>UNMASKED_VENDOR_WEBGL</c>。
    /// </summary>
    /// <param name="leaves">按点分路径索引的全部 JSON 叶子元素。</param>
    private static void AssertWebGpuMatchesWebGl(Dictionary<string, JsonElement> leaves)
    {
        var noAdapter = leaves.TryGetValue("gpu.noWebgpuAdapter", out var noneEl)
            && noneEl.ValueKind == JsonValueKind.True;
        var hasVendor = leaves.TryGetValue("gpu.webgpu.vendor", out var vendorEl)
            && vendorEl.ValueKind == JsonValueKind.String;
        var hasArch = leaves.TryGetValue("gpu.webgpu.architecture", out var archEl)
            && archEl.ValueKind == JsonValueKind.String;

        if (noAdapter)
        {
            Assert.False(hasVendor || hasArch, "gpu.noWebgpuAdapter contradicts gpu.webgpu.vendor/architecture");
        }
        else
        {
            Assert.True(hasVendor && !string.IsNullOrWhiteSpace(vendorEl.GetString()), "gpu.webgpu.vendor is required unless gpu.noWebgpuAdapter is true");
            Assert.True(hasArch && !string.IsNullOrWhiteSpace(archEl.GetString()), "gpu.webgpu.architecture is required unless gpu.noWebgpuAdapter is true");
            var webglVendor = leaves["gpu.webglParams.UNMASKED_VENDOR_WEBGL"].GetString()!;
            Assert.Contains($"({vendorEl.GetString()!})", webglVendor, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// 按 <c>kernel/patches/series</c> 顺序解析所有修改 <c>components/fury/fury_config.cc</c> 的补丁，精确去重重构最终生效的 <c>kRules</c> 列表。
    /// </summary>
    /// <returns>按补丁生效后的最终唯一规则列表。</returns>
    private static List<ValidatorRule> LoadEffectiveCppRules()
    {
        var root = FindRepoRoot();
        var patchesDir = Path.Combine(root, "kernel", "patches");
        var seriesLines = File.ReadAllLines(Path.Combine(patchesDir, "series"))
            .Select(line => line.Split('#')[0].Trim())
            .Where(line => line.Length > 0);

        var byPattern = new Dictionary<string, ValidatorRule>(StringComparer.Ordinal);
        var order = new List<string>();
        var ruleRegex = CppRuleLineRegex();

        foreach (var entry in seriesLines)
        {
            var patchPath = Path.Combine(patchesDir, entry.Replace('/', Path.DirectorySeparatorChar));
            string? currentFile = null;
            var removed = new List<string>();
            var added = new List<ValidatorRule>();

            foreach (var line in File.ReadLines(patchPath))
            {
                if (line.StartsWith("+++ ", StringComparison.Ordinal))
                {
                    var trimmed = line[4..].Split('\t')[0].Trim();
                    currentFile = trimmed.StartsWith("b/", StringComparison.Ordinal) ? trimmed[2..] : trimmed;
                    continue;
                }

                if (!string.Equals(currentFile, "components/fury/fury_config.cc", StringComparison.Ordinal))
                {
                    continue;
                }

                if (line.StartsWith("---", StringComparison.Ordinal))
                {
                    continue;
                }

                var m = ruleRegex.Match(line);
                if (!m.Success)
                {
                    continue;
                }

                var sign = m.Groups[1].Value;
                var pattern = m.Groups[2].Value;
                var kind = m.Groups[3].Value;
                var required = string.Equals(m.Groups[4].Value, "true", StringComparison.Ordinal);

                if (sign == "-")
                {
                    removed.Add(pattern);
                }
                else
                {
                    added.Add(new ValidatorRule(pattern, kind, required));
                }
            }

            foreach (var r in removed)
            {
                byPattern.Remove(r);
                order.Remove(r);
            }

            foreach (var a in added)
            {
                if (!byPattern.ContainsKey(a.Pattern))
                {
                    order.Add(a.Pattern);
                }

                byPattern[a.Pattern] = a;
            }
        }

        return order.Select(k => byPattern[k]).ToList();
    }

    /// <summary>
    /// 递归遍历 JSON 对象并按 C++ <c>CheckShape</c> 语义收集全部叶子路径与元素值。
    /// </summary>
    /// <param name="obj">当前 JSON 对象节点。</param>
    /// <param name="prefix">当前点分路径前缀。</param>
    /// <param name="rules">生效的 C++ 校验规则列表。</param>
    /// <param name="leaves">输出收集到的叶子路径映射。</param>
    private static void CollectLeaves(
        JsonElement obj,
        string prefix,
        List<ValidatorRule> rules,
        Dictionary<string, JsonElement> leaves)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            var path = string.IsNullOrEmpty(prefix) ? prop.Name : $"{prefix}.{prop.Name}";
            var isBranch = rules.Any(r => MatchesPattern(r.Pattern, path, prefixOnly: true));
            if (prop.Value.ValueKind == JsonValueKind.Object && isBranch)
            {
                CollectLeaves(prop.Value, path, rules, leaves);
                continue;
            }

            leaves[path] = prop.Value;
        }
    }

    /// <summary>
    /// 按 C++ <c>Matches</c> 逻辑判断点分路径是否与含通配符 <c>*</c> 的规则模式匹配。
    /// </summary>
    /// <param name="pattern">C++ 规则模式。</param>
    /// <param name="path">JSON 点分路径。</param>
    /// <param name="prefixOnly">为 <see langword="true"/> 时判断严格前缀匹配，否则判断精确段数匹配。</param>
    /// <returns>匹配返回 <see langword="true"/>。</returns>
    private static bool MatchesPattern(string pattern, string path, bool prefixOnly)
    {
        var want = pattern.Split('.');
        var have = path.Split('.');
        if (prefixOnly ? have.Length >= want.Length : have.Length != want.Length)
        {
            return false;
        }

        for (var i = 0; i < have.Length; i++)
        {
            if (want[i] != "*" && !string.Equals(want[i], have[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 验证 JSON 节点值是否满足 C++ <c>KindMatches</c> 的类型约束。
    /// </summary>
    /// <param name="kind">C++ 规则类型名。</param>
    /// <param name="value">JSON 元素。</param>
    /// <returns>类型合法返回 <see langword="true"/>。</returns>
    private static bool MatchesKind(string kind, JsonElement value) => kind switch
    {
        "kInt" => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _),
        "kNumber" => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var d) && double.IsFinite(d),
        "kString" => value.ValueKind == JsonValueKind.String,
        "kBool" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "kIntOrString" => value.ValueKind == JsonValueKind.String || (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _)),
        "kStringList" => value.ValueKind == JsonValueKind.Array && value.EnumerateArray().All(e => e.ValueKind == JsonValueKind.String),
        _ => false,
    };

    /// <summary>
    /// 匹配补丁中增删的 C++ <c>Rule</c> 表条目行。
    /// </summary>
    /// <returns>编译期正则表达式。</returns>
    [GeneratedRegex(@"^([+-])\s*\{""([^""]+)"",\s*Kind::(kInt|kNumber|kString|kBool|kStringList|kIntOrString),\s*(true|false)\}", RegexOptions.CultureInvariant)]
    private static partial Regex CppRuleLineRegex();

    /// <summary>
    /// 从测试输出目录向上定位仓库根目录。
    /// </summary>
    /// <returns>仓库根目录绝对路径。</returns>
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "IslesBrowser.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Unable to locate IslesBrowser.sln from test output directory.");
    }

    /// <summary>
    /// 从 C++ <c>fury_config.cc</c> 补丁解析出的单条校验规则。
    /// </summary>
    /// <param name="Pattern">点分路径模式。</param>
    /// <param name="Kind">期望值类型。</param>
    /// <param name="Required">是否必填。</param>
    private sealed record ValidatorRule(string Pattern, string Kind, bool Required);
}
