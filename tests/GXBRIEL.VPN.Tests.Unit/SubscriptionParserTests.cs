using System.Text;
using FluentAssertions;
using GXBRIEL.VPN.Application.Subscriptions;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

public class SubscriptionParserTests
{
    private readonly SubscriptionParser _parser = new();

    [Fact]
    public void Parse_PlainUriList_ReturnsAllValidNodes()
    {
        var input = """
            vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.1:443?security=reality&sni=yahoo.com&fp=chrome&pbk=Z_y9o00L8lW1z6ZqL-_Yt5K8Z1jZgV-y71K1j1Z1j1Y&sid=12345678&type=tcp#Node-1
            trojan://mypassword@198.51.100.2:443?sni=example.com&security=tls#Node-2
            ss://YWVzLTEyOC1nY206cGFzc3dvcmRAMTk4LjUxLjEwMC4zOjgzODg=#Node-3
            """;

        var result = _parser.Parse(input);

        result.ParsedCount.Should().Be(3);
        result.Nodes[0].Remark.Should().Be("Node-1");
        result.Nodes[1].Remark.Should().Be("Node-2");
        result.Nodes[2].Remark.Should().Be("Node-3");
    }

    [Fact]
    public void Parse_Base64EncodedList_DecodesAndParsesCorrectly()
    {
        var plain = """
            vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.1:443?security=reality&sni=yahoo.com#Node-1
            trojan://mypassword@198.51.100.2:443?sni=example.com#Node-2
            """;
        var base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(plain));

        var result = _parser.Parse(base64);

        result.ParsedCount.Should().Be(2);
        result.Nodes[0].Remark.Should().Be("Node-1");
        result.Nodes[1].Remark.Should().Be("Node-2");
    }

    [Fact]
    public void Parse_WithBOM_CRLF_Whitespace_AndComments_HandlesGracefully()
    {
        var input = "\uFEFF# Header comment\r\n\r\n   \r\n// Another comment\r\n   vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.1:443?security=reality&sni=yahoo.com#Node-1   \r\n   \r\n";

        var result = _parser.Parse(input);

        result.ParsedCount.Should().Be(1);
        result.Nodes[0].Address.Should().Be("198.51.100.1");
        result.Nodes[0].Remark.Should().Be("Node-1");
    }

    [Fact]
    public void Parse_InvalidBase64_DoesNotCrash_TreatsAsPlain()
    {
        var input = "This is completely not base64 and not valid URI @@@ !!!";

        var result = _parser.Parse(input);

        result.ParsedCount.Should().Be(0);
        result.FailedCount.Should().Be(1);
    }

    [Fact]
    public void Parse_MixedValidAndInvalidLines_ParsesValidAndCountsFailed()
    {
        var input = """
            invalid_protocol://something
            vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.1:443?security=reality&sni=yahoo.com#Node-1
            corrupted line here
            trojan://password@198.51.100.2:443#Node-2
            """;

        var result = _parser.Parse(input);

        result.ParsedCount.Should().Be(2);
        result.FailedCount.Should().Be(2);
    }

    [Fact]
    public void Parse_DuplicateNodes_DeduplicatesInMemory()
    {
        var input = """
            vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.1:443?security=reality&sni=yahoo.com#Node-1
            vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.1:443?security=reality&sni=yahoo.com#Node-1-Duplicate
            """;

        var result = _parser.Parse(input);

        result.ParsedCount.Should().Be(1);
        result.SkippedCount.Should().Be(1);
    }

    [Fact]
    public void Parse_LineExceedingMaxLength_SkipsWithoutCrashing()
    {
        var longLine = "vless://" + new string('a', SubscriptionParser.MaxLineLength + 500);
        var validLine = "trojan://password@198.51.100.2:443#Node-Valid";
        var input = $"{longLine}\n{validLine}";

        var result = _parser.Parse(input);

        result.ParsedCount.Should().Be(1);
        result.FailedCount.Should().Be(1);
        result.Nodes[0].Remark.Should().Be("Node-Valid");
    }
}
