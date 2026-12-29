using System;
using System.Buffers.Binary;

namespace XGrid.XboxFs;

/// <summary>
/// SHA-1 state with support for initialising from a saved HMAC midstate.
/// The Xbox EEPROM and retail certificate keys are known by their HMAC-SHA1
/// midstates rather than by their raw key bytes.
/// </summary>
internal sealed class XboxSha1State
{
    private readonly uint[] _h;
    private readonly byte[] _block = new byte[64];
    private ulong _totalLength;
    private int _blockLength;

    private XboxSha1State(uint h0, uint h1, uint h2, uint h3, uint h4, ulong totalLength)
    {
        _h = [h0, h1, h2, h3, h4];
        _totalLength = totalLength;
    }

    public static XboxSha1State Create()
    {
        return new XboxSha1State(
            0x67452301u,
            0xEFCDAB89u,
            0x98BADCFEu,
            0x10325476u,
            0xC3D2E1F0u,
            0);
    }

    public static XboxSha1State FromMidstate(ReadOnlySpan<uint> state, ulong totalLength)
    {
        if (state.Length != 5)
        {
            throw new ArgumentException("A SHA-1 state has five words.", nameof(state));
        }

        return new XboxSha1State(
            state[0],
            state[1],
            state[2],
            state[3],
            state[4],
            totalLength);
    }

    public static uint[] ComputeMidstate(ReadOnlySpan<byte> block)
    {
        if (block.Length != 64)
        {
            throw new ArgumentException("A SHA-1 compression block is 64 bytes.", nameof(block));
        }

        XboxSha1State state = Create();
        ProcessBlock(state._h, block);
        return [state._h[0], state._h[1], state._h[2], state._h[3], state._h[4]];
    }

    public XboxSha1State Clone()
    {
        var copy = new XboxSha1State(_h[0], _h[1], _h[2], _h[3], _h[4], _totalLength)
        {
            _blockLength = _blockLength,
        };
        _block.AsSpan().CopyTo(copy._block);
        return copy;
    }

    public void Update(ReadOnlySpan<byte> data)
    {
        _totalLength += (ulong)data.Length;
        while (!data.IsEmpty)
        {
            int take = Math.Min(64 - _blockLength, data.Length);
            data[..take].CopyTo(_block.AsSpan(_blockLength));
            _blockLength += take;
            data = data[take..];
            if (_blockLength == 64)
            {
                ProcessBlock(_h, _block);
                _blockLength = 0;
            }
        }
    }

    public byte[] Finish()
    {
        ulong bits = _totalLength * 8UL;
        Span<byte> padding = stackalloc byte[72];
        padding.Clear();
        padding[0] = 0x80;
        int padLength = (_blockLength < 56 ? 56 : 120) - _blockLength;
        BinaryPrimitives.WriteUInt64BigEndian(padding.Slice(padLength, 8), bits);
        Update(padding[..(padLength + 8)]);

        byte[] digest = new byte[20];
        for (int i = 0; i < 5; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(digest.AsSpan(i * 4, 4), _h[i]);
        }

        return digest;
    }

    private static void ProcessBlock(uint[] h, ReadOnlySpan<byte> block)
    {
        Span<uint> w = stackalloc uint[80];
        for (int i = 0; i < 16; i++)
        {
            w[i] = BinaryPrimitives.ReadUInt32BigEndian(block.Slice(i * 4, 4));
        }

        for (int i = 16; i < 80; i++)
        {
            w[i] = RotateLeft(w[i - 3] ^ w[i - 8] ^ w[i - 14] ^ w[i - 16], 1);
        }

        uint a = h[0];
        uint b = h[1];
        uint c = h[2];
        uint d = h[3];
        uint e = h[4];
        for (int i = 0; i < 80; i++)
        {
            uint f;
            uint k;
            if (i < 20)
            {
                f = (b & c) | (~b & d);
                k = 0x5A827999u;
            }
            else if (i < 40)
            {
                f = b ^ c ^ d;
                k = 0x6ED9EBA1u;
            }
            else if (i < 60)
            {
                f = (b & c) | (b & d) | (c & d);
                k = 0x8F1BBCDCu;
            }
            else
            {
                f = b ^ c ^ d;
                k = 0xCA62C1D6u;
            }

            uint t = RotateLeft(a, 5) + f + e + k + w[i];
            e = d;
            d = c;
            c = RotateLeft(b, 30);
            b = a;
            a = t;
        }

        h[0] += a;
        h[1] += b;
        h[2] += c;
        h[3] += d;
        h[4] += e;
    }

    private static uint RotateLeft(uint value, int bits)
    {
        return (value << bits) | (value >> (32 - bits));
    }
}

/// <summary>
/// HMAC-SHA1 under either a raw key or a key identified by the inner and outer
/// SHA-1 midstates of its 64-byte HMAC key block.
/// </summary>
internal sealed class XboxHmacKey
{
    private readonly uint[] _innerState;
    private readonly uint[] _outerState;

    private XboxHmacKey(uint[] innerState, uint[] outerState)
    {
        _innerState = innerState;
        _outerState = outerState;
    }

    public static XboxHmacKey FromKey(ReadOnlySpan<byte> key)
    {
        byte[] normalized = new byte[64];
        if (key.Length > 64)
        {
            XboxSha1State hash = XboxSha1State.Create();
            hash.Update(key);
            hash.Finish().CopyTo(normalized, 0);
        }
        else
        {
            key.CopyTo(normalized);
        }

        Span<byte> innerPad = stackalloc byte[64];
        Span<byte> outerPad = stackalloc byte[64];
        for (int i = 0; i < 64; i++)
        {
            innerPad[i] = (byte)(normalized[i] ^ 0x36);
            outerPad[i] = (byte)(normalized[i] ^ 0x5C);
        }

        return new XboxHmacKey(
            XboxSha1State.ComputeMidstate(innerPad),
            XboxSha1State.ComputeMidstate(outerPad));
    }

    public static XboxHmacKey FromMidstates(ReadOnlySpan<uint> innerState, ReadOnlySpan<uint> outerState)
    {
        if (innerState.Length != 5 || outerState.Length != 5)
        {
            throw new ArgumentException("An HMAC midstate has five SHA-1 words.");
        }

        return new XboxHmacKey(innerState.ToArray(), outerState.ToArray());
    }

    public ReadOnlySpan<uint> InnerStateWords => _innerState;

    public XboxSha1State CreateInnerState()
    {
        return XboxSha1State.FromMidstate(_innerState, 64);
    }

    public XboxSha1State CreateOuterState()
    {
        return XboxSha1State.FromMidstate(_outerState, 64);
    }

    public byte[] Compute(ReadOnlySpan<byte> data)
    {
        XboxSha1State inner = CreateInnerState();
        inner.Update(data);
        return Finish(inner);
    }

    public byte[] Compute(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
    {
        XboxSha1State inner = CreateInnerState();
        inner.Update(first);
        inner.Update(second);
        return Finish(inner);
    }

    public byte[] Finish(XboxSha1State inner)
    {
        byte[] innerDigest = inner.Finish();
        XboxSha1State outer = CreateOuterState();
        outer.Update(innerDigest);
        return outer.Finish();
    }
}

/// <summary>RC4 stream cipher used by the Xbox EEPROM security block and BIOS 2BL.</summary>
internal static class XboxRc4
{
    public static void Transform(ReadOnlySpan<byte> key, Span<byte> data)
    {
        if (key.IsEmpty)
        {
            throw new ArgumentException("The RC4 key is empty.", nameof(key));
        }

        Span<byte> s = stackalloc byte[256];
        for (int i = 0; i < 256; i++)
        {
            s[i] = (byte)i;
        }

        byte j = 0;
        for (int i = 0; i < 256; i++)
        {
            j = (byte)(j + s[i] + key[i % key.Length]);
            (s[i], s[j]) = (s[j], s[i]);
        }

        byte x = 0;
        byte y = 0;
        for (int index = 0; index < data.Length; index++)
        {
            x = (byte)(x + 1);
            y = (byte)(y + s[x]);
            (s[x], s[y]) = (s[y], s[x]);
            data[index] ^= s[(byte)(s[x] + s[y])];
        }
    }
}
