namespace RevitAgent.Tests.Host;

using System.IO;
using System.Text.Json;
using RevitAgent.Host.Services;
using Xunit;

public class CursorConfigTests
{
    private const string Shim = @"C:\Users\Nguyễn An\RevitAgent\RevitAgent.Shim.exe";

    [Theory]
    [InlineData("")]
    [InlineData("  \r\n")]
    [InlineData("{}")]
    [InlineData("{ // nothing yet\n}")]
    [InlineData("{\"mcpServers\":{}}")]
    [InlineData("{\"theme\":[1,{\"mcpServers\":3}]}")]
    [InlineData("{\"mcpServers\":{\"other\":{\"command\":\"a\"}},\"last\":true}")]
    [InlineData("{\"mcpServers\":{\"revitagent\":{\"command\":\"old.exe\",\"args\":[\"--headless\"]},}}")]
    public void TheServerIsThere_WhateverWasInTheFile(string before)
    {
        var after = CursorConfig.WithServer(before, Shim);
        var entry = Parse(after).GetProperty("mcpServers").GetProperty("revitagent");
        Assert.Equal("stdio", entry.GetProperty("type").GetString());
        Assert.Equal(Shim, entry.GetProperty("command").GetString());
        Assert.Equal(0, entry.GetProperty("args").GetArrayLength());
        Assert.Equal(after, CursorConfig.WithServer(after, Shim)); // once more changes nothing
    }

    [Fact]
    public void OtherServers_CommentsAndLayout_Stay()
    {
        const string head = "{\r\n  // của tôi\r\n  \"mcpServers\": {";
        const string old = "{ \"command\": \"old.exe\", \"env\": { \"A\": \"}\" } }";
        const string rest = "\r\n    \"github\": { \"url\": \"https://example.com/mcp\", }, // giữ lại\r\n  },\r\n  \"x\": [ 1, 2 ]\r\n}\r\n";

        var added = CursorConfig.WithServer(head + rest, Shim);
        Assert.StartsWith(head, added);
        Assert.EndsWith("," + rest, added);

        var replaced = CursorConfig.WithServer(head + "\r\n    \"revitagent\": " + old + "," + rest, Shim);
        Assert.StartsWith(head + "\r\n    \"revitagent\": { \"type\": \"stdio\"", replaced);
        Assert.EndsWith("}," + rest, replaced);
        Assert.DoesNotContain("old.exe", replaced);
    }

    [Theory]
    [InlineData("{ broken")]
    [InlineData("[]")]
    [InlineData("{\"mcpServers\":[]}")]
    [InlineData("{} {}")]
    public void AFileThatCursorCannotRead_IsLeftAlone(string content)
    {
        var file = Path.Combine(TestGateway.NewTempDir("revitagent_cursorfile_"), "mcp.json");
        File.WriteAllText(file, content);
        Assert.ThrowsAny<JsonException>(() => CursorConfig.Connect(file, Shim));
        Assert.Equal(content, File.ReadAllText(file));
    }

    private static JsonElement Parse(string json) =>
        JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }).RootElement;
}
