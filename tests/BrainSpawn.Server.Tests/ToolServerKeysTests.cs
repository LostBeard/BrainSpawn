using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

/// <summary>A backup may be given to somebody else, so no key of a tool server may be in it, wherever the user has put it.</summary>
public sealed class ToolServerKeysTests
{
    [Theory]
    [InlineData("https://example.com/mcp?apiKey=abc", "https://example.com/mcp")]
    [InlineData("https://me:abc@example.com:8443/mcp/", "https://example.com:8443/mcp/")]
    [InlineData("https://example.com/mcp#abc", "https://example.com/mcp")]
    [InlineData("https://example.com/a%20b", "https://example.com/a%20b")]
    public void An_address_keeps_where_it_leads(string address, string left) => Assert.Equal(left, new ToolServer("a", "A", address).WithoutKeys().Address);

    [Theory]
    [InlineData("npx|-y|files|--api-key|abc", "npx|-y|files|--api-key|")]
    [InlineData("npx|--token=abc|C:\\My files", "npx|--token=|C:\\My files")]
    [InlineData("npx|--auth|--port|80", "npx|--auth|--port|80")]
    [InlineData("npx|API_KEY=abc|run", "npx|API_KEY=|run")]
    [InlineData("npx|-y|monkey", "npx|-y|monkey")]
    public void A_program_keeps_all_but_what_follows_a_word_for_a_key(string line, string left)
    {
        var parts = line.Split('|');
        var plain = new ToolServer("a", "A", Program: parts[0], Arguments: parts[1..]).WithoutKeys();
        Assert.Equal(left, string.Join('|', plain.Arguments!.Prepend(plain.Program!)));
    }

    [Fact]
    public void Of_secrets_only_the_names_are_left_and_a_sign_in_is_gone()
    {
        var plain = new ToolServer("a", "A", "https://example.com/mcp", Secrets: new Dictionary<string, string> { ["Authorization"] = "Bearer abc" }, Pass: new()).WithoutKeys();
        Assert.Equal(("Authorization", ""), Assert.Single(plain.Secrets!) is var one ? (one.Key, one.Value) : default);
        Assert.Null(plain.Pass);
    }
}
