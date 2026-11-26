using QiangAssistant.Core;
using Xunit;

namespace QiangAssistant.Tests;

public sealed class LocalFolderCommandParserTests
{
    [Theory]
    [InlineData("打开 D 盘", @"D:\")]
    [InlineData(@"打开 D:\资料", @"D:\资料")]
    [InlineData("打开D盘的资料文件夹", @"D:\资料")]
    [InlineData(@"打开 D 盘的项目\合同文件夹", @"D:\项目\合同")]
    public void ParsesExplicitWindowsFolderCommands(string text, string expected) =>
        Assert.Equal(expected, LocalFolderCommandParser.TryParse(text));

    [Theory]
    [InlineData("打开资源管理器")]
    [InlineData("打开一个文件夹")]
    [InlineData("删除 D 盘资料")]
    public void RejectsCommandsWithoutAnExplicitFolderPath(string text) =>
        Assert.Null(LocalFolderCommandParser.TryParse(text));
}
