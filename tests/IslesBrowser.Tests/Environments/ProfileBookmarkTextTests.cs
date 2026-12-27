using IslesBrowser.Core.Environments;
using Xunit;

namespace IslesBrowser.Tests.Environments;

/// <summary>
/// 验证预置书签在多行文本与结构化记录之间往返时不丢失、不错拆特殊字符。
/// </summary>
public sealed class ProfileBookmarkTextTests
{
    /// <summary>
    /// 验证标题与分组含分隔符、注释符或反斜杠的书签经文本往返后保持不变。
    /// </summary>
    /// <param name="title">书签标题。</param>
    /// <param name="folder">可选分组。</param>
    [Theory]
    [InlineData("#1 Store", null)]
    [InlineData("A | B", "Tools | Work")]
    [InlineData("C:\\path\\", "#tag")]
    [InlineData("escaped \\| pipe \\#", null)]
    [InlineData("C# notes", "R&D")]
    public void FormatThenParse_PreservesSpecialCharacters(string title, string? folder)
    {
        IReadOnlyList<ProfileBookmark> bookmarks =
        [
            new ProfileBookmark(title, "https://example.com/a", folder),
            new ProfileBookmark("Next", "https://example.com/b"),
        ];

        var parsed = ProfileStartupValidator.ParseBookmarksText(ProfileStartupValidator.FormatBookmarksText(bookmarks));

        Assert.Equal(bookmarks, parsed);
    }

    /// <summary>
    /// 验证手工输入的普通反斜杠按原文保留，注释行仍被忽略。
    /// </summary>
    [Fact]
    public void Parse_PlainBackslashAndComment_KeepTheirMeaning()
    {
        var parsed = ProfileStartupValidator.ParseBookmarksText("# comment\nC:\\docs | https://example.com/a | Team\n");

        Assert.NotNull(parsed);
        Assert.Equal(new ProfileBookmark("C:\\docs", "https://example.com/a", "Team"), Assert.Single(parsed));
    }
}
