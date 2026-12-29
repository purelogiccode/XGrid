using System;
using System.Buffers.Binary;

namespace XGrid.XboxFs;

/// <summary>
/// Re-encrypts saves that their title encrypts under the console MAC address.
/// Dead or Alive 2 Ultimate's <c>ups.dat</c> is the documented case: a
/// Blowfish-encrypted profile XORed with a Mersenne Twister stream seeded from
/// the save seed and the console MAC.
/// </summary>
internal static class SaveMacCrypto
{
    private const uint Doa2uTitleId = 0x54430006u;
    private static readonly byte[] Doa2uTail = "Lightning Offering Guy\0"u8.ToArray();

    public static bool Recrypt(
        uint titleId,
        string baseName,
        byte[] data,
        ReadOnlySpan<byte> sourceMac,
        ReadOnlySpan<byte> destinationMac)
    {
        if (titleId != Doa2uTitleId
            || !baseName.Equals("ups.dat", StringComparison.OrdinalIgnoreCase)
            || sourceMac.Length != 6
            || destinationMac.Length != 6
            || data.Length < 24 + 32
            || (data.Length - 24) % 8 != 0)
        {
            return false;
        }

        if (sourceMac.SequenceEqual(destinationMac))
        {
            return false;
        }

        int bodyLength = data.Length - 24;
        uint seed = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(20, 4));
        byte[] body = data.AsSpan(24, bodyLength).ToArray();

        MacKeys sourceKeys = new(seed, sourceMac);
        for (int i = 0; i < bodyLength; i += 4)
        {
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(i, 4)) ^ sourceKeys.Mt.Next();
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(i, 4), value);
        }

        for (int i = 0; i < bodyLength; i += 8)
        {
            uint left = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(i, 4));
            uint right = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(i + 4, 4));
            sourceKeys.Blowfish.Decrypt(ref left, ref right);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(i, 4), left);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(i + 4, 4), right);
        }

        int pad = body[0];
        if (pad >= 8 || bodyLength < pad + 1 + Doa2uTail.Length)
        {
            return false;
        }

        if (!body.AsSpan(bodyLength - pad - Doa2uTail.Length, Doa2uTail.Length)
                .SequenceEqual(Doa2uTail))
        {
            return false;
        }

        MacKeys destinationKeys = new(seed, destinationMac);
        for (int i = 0; i < bodyLength; i += 8)
        {
            uint left = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(i, 4));
            uint right = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(i + 4, 4));
            destinationKeys.Blowfish.Encrypt(ref left, ref right);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(i, 4), left);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(i + 4, 4), right);
        }

        for (int i = 0; i < bodyLength; i += 4)
        {
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(i, 4)) ^ destinationKeys.Mt.Next();
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(i, 4), value);
        }

        body.CopyTo(data, 24);
        return true;
    }

    internal static void EncryptForTesting(byte[] body, uint seed, ReadOnlySpan<byte> mac)
    {
        MacKeys keys = new(seed, mac);
        for (int i = 0; i < body.Length; i += 8)
        {
            uint left = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(i, 4));
            uint right = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(i + 4, 4));
            keys.Blowfish.Encrypt(ref left, ref right);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(i, 4), left);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(i + 4, 4), right);
        }

        for (int i = 0; i < body.Length; i += 4)
        {
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(i, 4)) ^ keys.Mt.Next();
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(i, 4), value);
        }
    }

    private sealed class MacKeys
    {
        public MacKeys(uint seed, ReadOnlySpan<byte> mac)
        {
            uint[] state =
            [
                seed,
                BinaryPrimitives.ReadUInt32LittleEndian(mac[..4]),
                (uint)(mac[4] | (mac[5] << 8)),
            ];
            Mt = new Mt19937(state);
            byte[] blowfishKey = new byte[56];
            for (int i = 0; i < 14; i++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(blowfishKey.AsSpan(i * 4, 4), Mt.Next());
            }

            Blowfish = new Blowfish(blowfishKey);
        }

        public Mt19937 Mt { get; }

        public Blowfish Blowfish { get; }
    }

    private sealed class Blowfish
    {
        private readonly uint[] _p = [.. BlowfishTables.P];
        private readonly uint[][] _s =
        [
            [.. BlowfishTables.S[0]],
            [.. BlowfishTables.S[1]],
            [.. BlowfishTables.S[2]],
            [.. BlowfishTables.S[3]],
        ];

        public Blowfish(ReadOnlySpan<byte> key)
        {
            int offset = 0;
            for (int i = 0; i < _p.Length; i++)
            {
                uint word = 0;
                for (int j = 0; j < 4; j++)
                {
                    word = (word << 8) | key[offset];
                    offset = offset + 1 < key.Length ? offset + 1 : 0;
                }

                _p[i] ^= word;
            }

            uint left = 0;
            uint right = 0;
            for (int i = 0; i < _p.Length; i += 2)
            {
                Encrypt(ref left, ref right);
                _p[i] = left;
                _p[i + 1] = right;
            }

            for (int box = 0; box < 4; box++)
            {
                for (int i = 0; i < 256; i += 2)
                {
                    Encrypt(ref left, ref right);
                    _s[box][i] = left;
                    _s[box][i + 1] = right;
                }
            }
        }

        public void Encrypt(ref uint left, ref uint right)
        {
            uint xl = left;
            uint xr = right;
            for (int i = 0; i < 16; i += 2)
            {
                xl ^= _p[i];
                xr ^= F(xl);
                xr ^= _p[i + 1];
                xl ^= F(xr);
            }

            left = xr ^ _p[17];
            right = xl ^ _p[16];
        }

        public void Decrypt(ref uint left, ref uint right)
        {
            uint xl = left;
            uint xr = right;
            for (int i = 17; i > 1; i -= 2)
            {
                xl ^= _p[i];
                xr ^= F(xl);
                xr ^= _p[i - 1];
                xl ^= F(xr);
            }

            left = xr ^ _p[0];
            right = xl ^ _p[1];
        }

        private uint F(uint value)
        {
            return ((_s[0][value >> 24] + _s[1][(value >> 16) & 255])
                    ^ _s[2][(value >> 8) & 255])
                   + _s[3][value & 255];
        }
    }

    private sealed class Mt19937
    {
        private const int StateSize = 624;
        private const int MiddleWord = 397;
        private const uint MatrixA = 0x9908B0DFu;

        private readonly uint[] _mt = new uint[StateSize];
        private int _index = StateSize;

        public Mt19937(ReadOnlySpan<uint> keys)
        {
            _mt[0] = 19650218u;
            for (int i = 1; i < StateSize; i++)
            {
                _mt[i] = (1812433253u * (_mt[i - 1] ^ (_mt[i - 1] >> 30))) + (uint)i;
            }

            int keyIndex = 0;
            int stateIndex = 1;
            for (int k = Math.Max(StateSize, keys.Length); k > 0; k--)
            {
                _mt[stateIndex] =
                    (_mt[stateIndex]
                     ^ ((_mt[stateIndex - 1] ^ (_mt[stateIndex - 1] >> 30)) * 1664525u))
                    + keys[keyIndex] + (uint)keyIndex;
                stateIndex++;
                keyIndex++;
                if (stateIndex >= StateSize)
                {
                    _mt[0] = _mt[StateSize - 1];
                    stateIndex = 1;
                }

                if (keyIndex >= keys.Length)
                {
                    keyIndex = 0;
                }
            }

            for (int k = StateSize - 1; k > 0; k--)
            {
                _mt[stateIndex] =
                    (_mt[stateIndex]
                     ^ ((_mt[stateIndex - 1] ^ (_mt[stateIndex - 1] >> 30)) * 1566083941u))
                    - (uint)stateIndex;
                stateIndex++;
                if (stateIndex >= StateSize)
                {
                    _mt[0] = _mt[StateSize - 1];
                    stateIndex = 1;
                }
            }

            _mt[0] = 0x80000000u;
        }

        public uint Next()
        {
            if (_index >= StateSize)
            {
                for (int k = 0; k < StateSize; k++)
                {
                    uint y = (_mt[k] & 0x80000000u) | (_mt[(k + 1) % StateSize] & 0x7FFFFFFFu);
                    _mt[k] = _mt[(k + MiddleWord) % StateSize] ^ (y >> 1) ^ ((y & 1) != 0 ? MatrixA : 0);
                }

                _index = 0;
            }

            uint value = _mt[_index++];
            value ^= value >> 11;
            value ^= (value << 7) & 0x9D2C5680u;
            value ^= (value << 15) & 0xEFC60000u;
            return value ^ (value >> 18);
        }
    }
}
