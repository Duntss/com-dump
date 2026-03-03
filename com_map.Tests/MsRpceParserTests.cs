// Tests MS-RPCE PDU parsing for interface and opnum extraction.
using System;
using System.IO;
using System.Text;
using ComMap.Etw;
using Xunit;

namespace ComMap.Tests;

public class MsRpceParserTests
{
    [Fact]
    public void ParseBindPdu_ExtractsInterfaceAndVersion()
    {
        var bytes = LoadFixture("bind_pdu.hex");
        Assert.True(MsRpceParser.TryParse(bytes, out var info));
        Assert.Equal(RpcPduType.Bind, info.Type);
        Assert.Equal("{12345678-1234-1234-1234-1234567890ab}", info.InterfaceUuid);
        Assert.Equal("1.0", info.InterfaceVersion);
        Assert.Null(info.OpNum);
    }

    [Fact]
    public void ParseRequestPdu_ExtractsOpnum()
    {
        var bytes = LoadFixture("request_pdu.hex");
        Assert.True(MsRpceParser.TryParse(bytes, out var info));
        Assert.Equal(RpcPduType.Request, info.Type);
        Assert.Equal(7, info.OpNum);
    }

    [Fact]
    public void ParsePdu_WithOffset_FindsHeader()
    {
        var bytes = LoadFixture("request_pdu.hex");
        var prefixed = new byte[bytes.Length + 3];
        prefixed[0] = 0xFF;
        prefixed[1] = 0xEE;
        prefixed[2] = 0xDD;
        Array.Copy(bytes, 0, prefixed, 3, bytes.Length);

        Assert.True(MsRpceParser.TryParse(prefixed, out var info));
        Assert.Equal(7, info.OpNum);
    }

    private static byte[] LoadFixture(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", name);
        var text = File.ReadAllText(path);
        return ParseHex(text);
    }

    private static byte[] ParseHex(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Array.Empty<byte>();
        }

        var trimmed = text.Trim();
        var builder = new StringBuilder(trimmed.Length);
        foreach (var ch in trimmed)
        {
            if (ch == '-' || ch == ':' || ch == ' ')
            {
                continue;
            }

            if (ch == 'x' || ch == 'X')
            {
                continue;
            }

            if (!Uri.IsHexDigit(ch))
            {
                continue;
            }

            builder.Append(ch);
        }

        if (builder.Length % 2 != 0)
        {
            throw new InvalidDataException("Invalid hex fixture length.");
        }

        var hex = builder.ToString();
        var bytes = new byte[hex.Length / 2];
        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
        }

        return bytes;
    }
}
