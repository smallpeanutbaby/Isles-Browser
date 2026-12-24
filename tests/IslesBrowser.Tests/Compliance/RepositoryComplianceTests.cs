using System.Text.RegularExpressions;
using Xunit;

namespace IslesBrowser.Tests.Compliance;

/// <summary>
/// 开源合规与工程红线自动化守护测试，防止后续改动意外引入品牌残留、Widevine 打包、静态 FFmpeg、缺漏第三方许可或硬编码密钥。
/// </summary>
public sealed partial class RepositoryComplianceTests
{
    /// <summary>
    /// 验证根目录、桌面端构建输出目录与 Fury 补丁目录的开源许可及完整第三方声明正文（含 Unicode License V3 与 Apache-2.0）均完整存在。
    /// </summary>
    [Fact]
    public void RequiredLicenseAndNoticeFiles_ExistInRepoAndDesktopOutputWithFullTexts()
    {
        var root = FindRepoRoot();

        Assert.True(File.Exists(Path.Combine(root, "LICENSE")));
        Assert.True(File.Exists(Path.Combine(root, "NOTICE")));
        Assert.True(File.Exists(Path.Combine(root, "THIRD-PARTY-NOTICES.md")));
        Assert.True(File.Exists(Path.Combine(root, "kernel", "patches", "fury", "LICENSE")));
        Assert.True(File.Exists(Path.Combine(root, "kernel", "patches", "fury", "VERSION")));

        // 测试工程引用了 IslesBrowser.Desktop，桌面输出内容（LICENSE/NOTICE/THIRD-PARTY-NOTICES.md）须自动随产物复制到输出目录。
        var outputDir = AppContext.BaseDirectory;
        Assert.True(File.Exists(Path.Combine(outputDir, "LICENSE")));
        Assert.True(File.Exists(Path.Combine(outputDir, "NOTICE")));
        Assert.True(File.Exists(Path.Combine(outputDir, "THIRD-PARTY-NOTICES.md")));

        var notices = File.ReadAllText(Path.Combine(outputDir, "THIRD-PARTY-NOTICES.md")).Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Contains("UNICODE LICENSE V3", notices, StringComparison.Ordinal);
        Assert.Contains("Copyright © 1991-2026 Unicode, Inc.", notices, StringComparison.Ordinal);
        Assert.Contains("Tailwind CSS", notices, StringComparison.Ordinal);
        Assert.Contains("tw-animate-css", notices, StringComparison.Ordinal);
        Assert.Contains("tailwind-merge", notices, StringComparison.Ordinal);
        Assert.Contains("class-variance-authority", notices, StringComparison.Ordinal);
        Assert.Contains("SQLitePCLRaw", notices, StringComparison.Ordinal);
        Assert.Contains("Copyright 2014-2024 SourceGear, LLC", notices, StringComparison.Ordinal);
        Assert.DoesNotContain("Copyright Eric Sink", notices, StringComparison.Ordinal);
        Assert.Contains("Microsoft Corporation. All rights reserved.", notices, StringComparison.Ordinal);
        Assert.Contains("Version 2.0, January 2004", notices, StringComparison.Ordinal);
        Assert.Contains("END OF TERMS AND CONDITIONS", notices, StringComparison.Ordinal);
        Assert.Contains("ISC License", notices, StringComparison.Ordinal);
        Assert.Contains("Cole Bemis 2013-2026", notices, StringComparison.Ordinal);
        Assert.Contains("Lucide Contributors 2026", notices, StringComparison.Ordinal);
        Assert.Contains("Copyright (c) 2026 AwAUI", notices, StringComparison.Ordinal);
        Assert.Contains("Copyright (c) 2026 AwA.Arc Contributors", notices, StringComparison.Ordinal);

        // 逐字核验 Fury BSD-3-Clause 正文（第 1–27 行）与上游 kernel/patches/fury/LICENSE 完全一致，防止免责声明被改写。
        var furyLicenseLines = File.ReadAllLines(Path.Combine(root, "kernel", "patches", "fury", "LICENSE"));
        var dividerIdx = Array.FindIndex(furyLicenseLines, l => l.StartsWith("-----", StringComparison.Ordinal));
        var verbatimFuryBsd = string.Join("\n", furyLicenseLines.Take(dividerIdx > 0 ? dividerIdx : furyLicenseLines.Length)).Trim();
        Assert.Contains(verbatimFuryBsd, notices, StringComparison.Ordinal);
    }

    /// <summary>
    /// 验证 <c>kernel/patches/series</c> 所列补丁均存在，且已排除 Fury 品牌补丁并启用 Isles 品牌补丁。
    /// </summary>
    [Fact]
    public void KernelPatchSeries_ExcludesFuryBrandingAndIncludesIslesBranding()
    {
        var root = FindRepoRoot();
        var patchesDir = Path.Combine(root, "kernel", "patches");
        var seriesPath = Path.Combine(patchesDir, "series");

        var entries = File.ReadAllLines(seriesPath)
            .Select(line => line.Split('#')[0].Trim())
            .Where(line => line.Length > 0)
            .ToList();

        Assert.NotEmpty(entries);
        Assert.DoesNotContain("fury/0900-branding.patch", entries, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("isles/isles-0020-branding.patch", entries, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("isles/isles-0024-allow-component-ffmpeg-cig.patch", entries, StringComparer.OrdinalIgnoreCase);

        var cigPatch = File.ReadAllText(Path.Combine(patchesDir, "isles", "isles-0024-allow-component-ffmpeg-cig.patch"));
        Assert.Contains("AllowExtraDll", cigPatch, StringComparison.Ordinal);
        Assert.Contains("ffmpeg.dll", cigPatch, StringComparison.Ordinal);

        foreach (var entry in entries)
        {
            var fullPath = Path.Combine(patchesDir, entry.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(fullPath), $"Missing patch listed in series: {entry}");
        }
    }

    /// <summary>
    /// 验证全部 GitHub Actions 工作流的 <c>uses:</c> 引用均严格固定为 40 位完整提交 SHA（杜绝浮动 tag 供应链漂移）。
    /// </summary>
    [Fact]
    public void GitHubWorkflows_PinAllActionsToFull40CharCommitSha()
    {
        var root = FindRepoRoot();
        var workflowDir = Path.Combine(root, ".github", "workflows");
        var files = Directory.GetFiles(workflowDir, "*.yml");
        Assert.NotEmpty(files);

        var usesRegex = WorkflowUsesRegex();
        foreach (var file in files)
        {
            var content = File.ReadAllText(file);
            var matches = usesRegex.Matches(content);
            Assert.NotEmpty(matches);
            foreach (Match m in matches)
            {
                var target = m.Groups[1].Value.Trim();
                Assert.Matches(@"^[^@]+@[0-9a-f]{40}$", target);
            }
        }
    }

    /// <summary>
    /// 验证两套 GN 构建配置的有效赋值（去除注释后）均关闭 Widevine 打包、启用 FFmpeg 独立动态库且不含硬编码 CDM 密钥。
    /// </summary>
    [Fact]
    public void KernelGnProfiles_EnforceWidevineFfmpegAndSecretHygiene()
    {
        var root = FindRepoRoot();
        var oss = ParseGnAssignments(File.ReadAllText(Path.Combine(root, "kernel", "args", "windows-x64-oss.gn")));
        var full = ParseGnAssignments(File.ReadAllText(Path.Combine(root, "kernel", "args", "windows-x64-full.gn")));

        AssertUniqueGnValue(oss, "proprietary_codecs", "false");
        AssertUniqueGnValue(oss, "ffmpeg_branding", "\"Chromium\"");
        AssertUniqueGnValue(oss, "bundle_widevine_cdm", "false");
        AssertUniqueGnValue(oss, "is_component_ffmpeg", "true");
        AssertUniqueGnValue(oss, "generate_about_credits", "true");
        Assert.False(oss.ContainsKey("alternate_cdm_storage_id_key"));

        AssertUniqueGnValue(full, "proprietary_codecs", "true");
        AssertUniqueGnValue(full, "ffmpeg_branding", "\"Chrome\"");
        AssertUniqueGnValue(full, "bundle_widevine_cdm", "false");
        AssertUniqueGnValue(full, "is_component_ffmpeg", "true");
        AssertUniqueGnValue(full, "generate_about_credits", "true");
        Assert.False(full.ContainsKey("alternate_cdm_storage_id_key"));
    }

    /// <summary>
    /// 反向测试：验证 GN 解析器忽略注释内容，当注释里写着 <c>true</c> 而实际赋值为 <c>false</c> 时不会误判为合规。
    /// </summary>
    [Fact]
    public void ParseGnAssignments_IgnoresCommentsAndDetectsActualValue()
    {
        const string sample = """
            # is_component_ffmpeg = true
            is_component_ffmpeg = false # trailing comment = true
            """;

        var parsed = ParseGnAssignments(sample);

        AssertUniqueGnValue(parsed, "is_component_ffmpeg", "false");
    }

    /// <summary>
    /// 验证自研源码、测试源码、Isles 补丁、GN 配置与构建脚本中不存在旧项目私有品牌或硬编码 CDM 密钥字面量。
    /// </summary>
    [Fact]
    public void RepositoryFiles_ContainNoLegacyBrandOrHardcodedCdmKey()
    {
        var root = FindRepoRoot();

        // 动态拼接旧品牌标识，避免测试文件自身引入任何旧品牌或历史密钥字面量。
        string[] forbiddenBrands =
        [
            string.Concat("DME", "Facet"),
            string.Concat("Facet", "Browsers"),
            string.Concat("千", "面"),
        ];
        var hardcodedCdmKeyRegex = HardcodedCdmKeyAssignmentRegex();

        string[] scanDirs =
        [
            Path.Combine(root, "src"),
            Path.Combine(root, "tests"),
            Path.Combine(root, "kernel", "args"),
            Path.Combine(root, "kernel", "scripts"),
            Path.Combine(root, "kernel", "patches", "isles"),
        ];

        foreach (var dir in scanDirs)
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
                    file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var content = File.ReadAllText(file);
                foreach (var token in forbiddenBrands)
                {
                    Assert.DoesNotContain(token, content, StringComparison.OrdinalIgnoreCase);
                }

                Assert.False(
                    hardcodedCdmKeyRegex.IsMatch(content),
                    $"Hardcoded alternate_cdm_storage_id_key literal found in '{file}'.");
            }
        }
    }

    /// <summary>
    /// 匹配任何写死长字面量（排除变量插值如 <c>$CdmKey</c>）的 <c>alternate_cdm_storage_id_key</c> 赋值。
    /// </summary>
    /// <returns>
    /// 编译期生成的正则表达式实例。
    /// </returns>
    [GeneratedRegex(@"alternate_cdm_storage_id_key\s*=\s*""[A-Za-z0-9+/_=-]{16,}""", RegexOptions.CultureInvariant)]
    private static partial Regex HardcodedCdmKeyAssignmentRegex();

    /// <summary>匹配 GitHub Actions YAML 中的 <c>uses:</c> 行并提取目标动作引用（去除行尾注释）。</summary>
    /// <returns>编译期生成的正则表达式实例。</returns>
    [GeneratedRegex(@"^\s*-?\s*uses:\s*([^\s#]+)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex WorkflowUsesRegex();

    /// <summary>
    /// 按行解析 GN 参数文件中的有效赋值（去除行首/行尾 <c>#</c> 注释），保留每个键出现过的全部赋值列表以便检查唯一性。
    /// </summary>
    /// <param name="gnContent">
    /// <c>.gn</c> 文件原始文本。
    /// </param>
    /// <returns>
    /// 键名到赋值列表的字典映射。
    /// </returns>
    private static Dictionary<string, List<string>> ParseGnAssignments(string gnContent)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var rawLine in gnContent.Split('\n'))
        {
            var line = StripGnComment(rawLine).Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0)
            {
                continue;
            }

            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            if (!result.TryGetValue(key, out var list))
            {
                list = [];
                result[key] = list;
            }

            list.Add(value);
        }

        return result;
    }

    /// <summary>
    /// 去除单行 GN 文本中位于字符串引号之外的 <c>#</c> 注释部分。
    /// </summary>
    /// <param name="line">
    /// 单行 GN 文本。
    /// </param>
    /// <returns>
    /// 去除注释后的有效代码片段。
    /// </returns>
    private static string StripGnComment(string line)
    {
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (ch == '"' && (i == 0 || line[i - 1] != '\\'))
            {
                inQuotes = !inQuotes;
            }
            else if (ch == '#' && !inQuotes)
            {
                return line[..i];
            }
        }

        return line;
    }

    /// <summary>
    /// 断言指定 GN 键存在且仅赋值一次，并且值严格等于预期字面量。
    /// </summary>
    /// <param name="assignments">
    /// 已解析的 GN 赋值字典。
    /// </param>
    /// <param name="key">
    /// GN 键名。
    /// </param>
    /// <param name="expectedValue">
    /// 期望的唯一字面量值。
    /// </param>
    private static void AssertUniqueGnValue(Dictionary<string, List<string>> assignments, string key, string expectedValue)
    {
        Assert.True(assignments.TryGetValue(key, out var values), $"Expected GN assignment for '{key}'.");
        var single = Assert.Single(values);
        Assert.Equal(expectedValue, single);
    }

    /// <summary>
    /// 从测试输出目录向上查找仓库根目录（包含 <c>IslesBrowser.sln</c>）。
    /// </summary>
    /// <returns>
    /// 仓库根目录绝对路径。
    /// </returns>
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
}
