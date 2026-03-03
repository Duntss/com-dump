// Parses MS-RPCE PDUs to extract interface and opnum metadata.
using System;
using System.Buffers.Binary;

namespace ComMap.Etw;

internal enum RpcPduType : byte
{
    Request = 0x00,
    Bind = 0x0B
}

internal readonly record struct RpcPduInfo(
    RpcPduType Type,
    string? InterfaceUuid,
    string? InterfaceVersion,
    int? OpNum,
    uint CallId);

internal static class MsRpceParser
{
    private const byte RpcVersion = 5;
    private const int CommonHeaderSize = 16;
    private const int BindFixedSize = 12;
    private const int ContextItemHeaderSize = 4;
    private const int AbstractSyntaxSize = 20;
    private const int MinBindSize = CommonHeaderSize + BindFixedSize + ContextItemHeaderSize + AbstractSyntaxSize;
    private const int MinRequestSize = CommonHeaderSize + 8;

    public static bool TryParse(ReadOnlySpan<byte> data, out RpcPduInfo info)
    {
        info = default;
        if (data.Length < CommonHeaderSize)
        {
            return false;
        }

        if (!TryFindHeader(data, out var header, out var offset))
        {
            return false;
        }

        var pdu = data.Slice(offset);
        return header.PduType switch
        {
            RpcPduType.Bind => TryParseBind(pdu, header, out info),
            RpcPduType.Request => TryParseRequest(pdu, header, out info),
            _ => false
        };
    }

    private static bool TryFindHeader(ReadOnlySpan<byte> data, out RpcPduHeader header, out int offset)
    {
        header = default;
        offset = 0;

        for (var i = 0; i <= data.Length - CommonHeaderSize; i++)
        {
            if (data[i] != RpcVersion)
            {
                continue;
            }

            if (!TryReadHeader(data.Slice(i), out header))
            {
                continue;
            }

            var available = data.Length - i;
            var minRequired = header.PduType == RpcPduType.Bind ? MinBindSize : MinRequestSize;

            if (available < minRequired)
            {
                continue;
            }

            if (header.FragmentLength > 0 && header.FragmentLength < minRequired)
            {
                continue;
            }

            offset = i;
            return true;
        }

        return false;
    }

    private static bool TryReadHeader(ReadOnlySpan<byte> data, out RpcPduHeader header)
    {
        header = default;
        if (data.Length < CommonHeaderSize)
        {
            return false;
        }

        if (data[0] != RpcVersion)
        {
            return false;
        }

        var minor = data[1];
        if (minor > 1)
        {
            return false;
        }

        var ptype = data[2];
        if (ptype != (byte)RpcPduType.Request && ptype != (byte)RpcPduType.Bind)
        {
            return false;
        }

        var littleEndian = (data[4] & 0x10) == 0x10;
        var fragLength = ReadUInt16(data.Slice(8, 2), littleEndian);
        var authLength = ReadUInt16(data.Slice(10, 2), littleEndian);
        var callId = ReadUInt32(data.Slice(12, 4), littleEndian);

        header = new RpcPduHeader(
            (RpcPduType)ptype,
            littleEndian,
            fragLength,
            authLength,
            callId);

        return true;
    }

    private static bool TryParseBind(ReadOnlySpan<byte> pdu, RpcPduHeader header, out RpcPduInfo info)
    {
        info = default;

        if (pdu.Length < MinBindSize)
        {
            return false;
        }

        var body = pdu.Slice(CommonHeaderSize);
        var numContexts = body[8];
        if (numContexts <= 0)
        {
            return false;
        }

        var contextOffset = BindFixedSize;
        if (body.Length < contextOffset + ContextItemHeaderSize + AbstractSyntaxSize)
        {
            return false;
        }

        var abstractOffset = contextOffset + ContextItemHeaderSize;
        var ifaceGuid = ReadUuid(body.Slice(abstractOffset, 16), header.LittleEndian);
        var major = ReadUInt16(body.Slice(abstractOffset + 16, 2), header.LittleEndian);
        var minor = ReadUInt16(body.Slice(abstractOffset + 18, 2), header.LittleEndian);

        info = new RpcPduInfo(
            RpcPduType.Bind,
            ifaceGuid,
            FormatVersion(major, minor),
            null,
            header.CallId);

        return true;
    }

    private static bool TryParseRequest(ReadOnlySpan<byte> pdu, RpcPduHeader header, out RpcPduInfo info)
    {
        info = default;
        if (pdu.Length < MinRequestSize)
        {
            return false;
        }

        var body = pdu.Slice(CommonHeaderSize);
        var opnum = ReadUInt16(body.Slice(6, 2), header.LittleEndian);

        info = new RpcPduInfo(
            RpcPduType.Request,
            null,
            null,
            opnum,
            header.CallId);

        return true;
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> data, bool littleEndian)
    {
        return littleEndian
            ? BinaryPrimitives.ReadUInt16LittleEndian(data)
            : BinaryPrimitives.ReadUInt16BigEndian(data);
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> data, bool littleEndian)
    {
        return littleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(data)
            : BinaryPrimitives.ReadUInt32BigEndian(data);
    }

    private static string ReadUuid(ReadOnlySpan<byte> data, bool littleEndian)
    {
        Span<byte> bytes = stackalloc byte[16];
        data.Slice(0, 16).CopyTo(bytes);

        if (!littleEndian)
        {
            Reverse(bytes.Slice(0, 4));
            Reverse(bytes.Slice(4, 2));
            Reverse(bytes.Slice(6, 2));
        }

        var guid = new Guid(bytes);
        return guid.ToString("B").ToLowerInvariant();
    }

    private static void Reverse(Span<byte> span)
    {
        var left = 0;
        var right = span.Length - 1;
        while (left < right)
        {
            var tmp = span[left];
            span[left] = span[right];
            span[right] = tmp;
            left++;
            right--;
        }
    }

    private static string FormatVersion(int major, int minor)
    {
        return $"{major}.{minor}";
    }

    private readonly record struct RpcPduHeader(
        RpcPduType PduType,
        bool LittleEndian,
        ushort FragmentLength,
        ushort AuthLength,
        uint CallId);
}
