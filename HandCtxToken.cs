using System;
using System.Globalization;
using System.Text;

namespace HandViewerMod
{
    /// <summary>
    /// Pure-managed SHA-256 / HMAC-SHA256 context token generator for HybridCLR compatibility
    /// (zero System.Security.Cryptography / P/Invoke dependencies).
    /// </summary>
    public static class HandCtxToken
    {
        public const string HeaderName = "X-Sp-Ctx";
        private const long UnixEpochTicks = 621355968000000000L;
        private const string HexDigits = "0123456789abcdef";

        private static readonly uint[] Sha256K =
        {
            0x428a2f98u, 0x71374491u, 0xb5c0fbcfu, 0xe9b5dba5u, 0x3956c25bu, 0x59f111f1u, 0x923f82a4u, 0xab1c5ed5u,
            0xd807aa98u, 0x12835b01u, 0x243185beu, 0x550c7dc3u, 0x72be5d74u, 0x80deb1feu, 0x9bdc06a7u, 0xc19bf174u,
            0xe49b69c1u, 0xefbe4786u, 0x0fc19dc6u, 0x240ca1ccu, 0x2de92c6fu, 0x4a7484aau, 0x5cb0a9dcu, 0x76f988dau,
            0x983e5152u, 0xa831c66du, 0xb00327c8u, 0xbf597fc7u, 0xc6e00bf3u, 0xd5a79147u, 0x06ca6351u, 0x14292967u,
            0x27b70a85u, 0x2e1b2138u, 0x4d2c6dfcu, 0x53380d13u, 0x650a7354u, 0x766a0abbu, 0x81c2c92eu, 0x92722c85u,
            0xa2bfe8a1u, 0xa81a664bu, 0xc24b8b70u, 0xc76c51a3u, 0xd192e819u, 0xd6990624u, 0xf40e3585u, 0x106aa070u,
            0x19a4c116u, 0x1e376c08u, 0x2748774cu, 0x34b0bcb5u, 0x391c0cb3u, 0x4ed8aa4au, 0x5b9cca4fu, 0x682e6ff3u,
            0x748f82eeu, 0x78a5636fu, 0x84c87814u, 0x8cc70208u, 0x90befffau, 0xa4506cebu, 0xbef9a3f7u, 0xc67178f2u
        };

        public static string Create(string seed, string watchCode, string region)
        {
            if (string.IsNullOrEmpty(seed)) return null;
            long unixSec = (DateTime.UtcNow.Ticks - UnixEpochTicks) / 10000000L;
            byte[] guidBytes = Guid.NewGuid().ToByteArray();
            byte[] nonce = new byte[4] { guidBytes[0], guidBytes[1], guidBytes[2], guidBytes[3] };
            return CreateAt(seed, watchCode, region, unixSec, nonce);
        }

        public static string CreateAt(string seed, string watchCode, string region, long unixSec, byte[] nonce4)
        {
            if (string.IsNullOrEmpty(seed)) return null;
            if (nonce4 == null || nonce4.Length < 4) throw new ArgumentException("nonce4 requires at least 4 bytes");

            string issuedHex = unixSec.ToString("x", CultureInfo.InvariantCulture);
            string nonceHex = ToLowerHex(nonce4, 4);
            string normCode = (watchCode ?? "").Trim();
            string normRegion = ServiceAddress.IsInternationalRegion(region) ? "abroad" : "china";
            string payload = "m1|" + issuedHex + "|" + nonceHex + "|" + normCode + "|" + normRegion;

            byte[] digest = HmacSha256(Encoding.UTF8.GetBytes(seed), Encoding.UTF8.GetBytes(payload));
            string sigHex = ToLowerHex(digest, 12);
            return "m1." + issuedHex + "." + nonceHex + "." + sigHex;
        }

        public static byte[] HmacSha256(byte[] key, byte[] message)
        {
            const int blockSize = 64;
            byte[] k = key ?? Array.Empty<byte>();
            if (k.Length > blockSize)
                k = Sha256(k);

            byte[] ipad = new byte[blockSize + (message?.Length ?? 0)];
            byte[] opad = new byte[blockSize + 32];
            for (int i = 0; i < blockSize; i++)
            {
                byte kb = i < k.Length ? k[i] : (byte)0;
                ipad[i] = (byte)(kb ^ 0x36);
                opad[i] = (byte)(kb ^ 0x5c);
            }

            if (message != null && message.Length > 0)
                Buffer.BlockCopy(message, 0, ipad, blockSize, message.Length);

            byte[] inner = Sha256(ipad);
            Buffer.BlockCopy(inner, 0, opad, blockSize, 32);
            return Sha256(opad);
        }

        public static byte[] Sha256(byte[] data)
        {
            int len = data?.Length ?? 0;
            int padLen = ((len + 9 + 63) / 64) * 64;
            byte[] padded = new byte[padLen];
            if (len > 0) Buffer.BlockCopy(data, 0, padded, 0, len);
            padded[len] = 0x80;

            ulong bitLen = (ulong)len * 8UL;
            for (int i = 0; i < 8; i++)
                padded[padLen - 1 - i] = (byte)(bitLen >> (i * 8));

            uint h0 = 0x6a09e667u, h1 = 0xbb67ae85u, h2 = 0x3c6ef372u, h3 = 0xa54ff53au;
            uint h4 = 0x510e527fu, h5 = 0x9b05688cu, h6 = 0x1f83d9abu, h7 = 0x5be0cd19u;
            uint[] w = new uint[64];

            for (int offset = 0; offset < padLen; offset += 64)
            {
                for (int i = 0; i < 16; i++)
                {
                    int j = offset + i * 4;
                    w[i] = ((uint)padded[j] << 24) | ((uint)padded[j + 1] << 16) | ((uint)padded[j + 2] << 8) | padded[j + 3];
                }
                for (int i = 16; i < 64; i++)
                {
                    uint s0 = Ror(w[i - 15], 7) ^ Ror(w[i - 15], 18) ^ (w[i - 15] >> 3);
                    uint s1 = Ror(w[i - 2], 17) ^ Ror(w[i - 2], 19) ^ (w[i - 2] >> 10);
                    w[i] = w[i - 16] + s0 + w[i - 7] + s1;
                }

                uint a = h0, b = h1, c = h2, d = h3, e = h4, f = h5, g = h6, h = h7;
                for (int i = 0; i < 64; i++)
                {
                    uint s1 = Ror(e, 6) ^ Ror(e, 11) ^ Ror(e, 25);
                    uint ch = (e & f) ^ (~e & g);
                    uint temp1 = h + s1 + ch + Sha256K[i] + w[i];
                    uint s0 = Ror(a, 2) ^ Ror(a, 13) ^ Ror(a, 22);
                    uint maj = (a & b) ^ (a & c) ^ (b & c);
                    uint temp2 = s0 + maj;

                    h = g; g = f; f = e; e = d + temp1;
                    d = c; c = b; b = a; a = temp1 + temp2;
                }

                h0 += a; h1 += b; h2 += c; h3 += d;
                h4 += e; h5 += f; h6 += g; h7 += h;
            }

            byte[] output = new byte[32];
            WriteUInt32Be(output, 0, h0); WriteUInt32Be(output, 4, h1);
            WriteUInt32Be(output, 8, h2); WriteUInt32Be(output, 12, h3);
            WriteUInt32Be(output, 16, h4); WriteUInt32Be(output, 20, h5);
            WriteUInt32Be(output, 24, h6); WriteUInt32Be(output, 28, h7);
            return output;
        }

        private static uint Ror(uint value, int bits) => (value >> bits) | (value << (32 - bits));

        private static void WriteUInt32Be(byte[] dst, int offset, uint value)
        {
            dst[offset] = (byte)(value >> 24);
            dst[offset + 1] = (byte)(value >> 16);
            dst[offset + 2] = (byte)(value >> 8);
            dst[offset + 3] = (byte)value;
        }

        private static string ToLowerHex(byte[] bytes, int count)
        {
            char[] chars = new char[count * 2];
            for (int i = 0; i < count; i++)
            {
                byte b = bytes[i];
                chars[i * 2] = HexDigits[b >> 4];
                chars[i * 2 + 1] = HexDigits[b & 0x0f];
            }
            return new string(chars);
        }
    }
}
