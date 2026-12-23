using System;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace HandViewerMod.Tests
{
    public class CtxTokenTests
    {
        [Fact]
        public void PureManagedHmacSha256MatchesDotNetCrypto()
        {
            var keys = new[]
            {
                Encoding.UTF8.GetBytes("short-key"),
                Encoding.UTF8.GetBytes(new string('k', 80)),
                Array.Empty<byte>(),
            };
            var messages = new[]
            {
                Encoding.UTF8.GetBytes("m1|69445c10|01020304|ABC123|china"),
                Encoding.UTF8.GetBytes("m1|69445c10|deadbeef|ROOM99|abroad"),
                Encoding.UTF8.GetBytes(new string('x', 200)),
            };

            foreach (var key in keys)
            {
                foreach (var msg in messages)
                {
                    var expected = HMACSHA256.HashData(key, msg);
                    var actual = HandCtxToken.HmacSha256(key, msg);
                    Assert.Equal(expected, actual);
                }
            }
        }

        [Fact]
        public void CreateAtProducesExpectedFormatAndEmptySeedSkips()
        {
            Assert.Null(HandCtxToken.Create("", "ABC123", "china"));

            var seed = "unit-test-secret-01";
            var nonce = new byte[] { 0x0a, 0xbc, 0x12, 0xfe };
            long ts = 1797600000L;

            var tok = HandCtxToken.CreateAt(seed, "ROOM99", "abroad", ts, nonce);
            var parts = tok.Split('.');
            Assert.Equal(4, parts.Length);
            Assert.Equal("m1", parts[0]);
            Assert.Equal(ts.ToString("x"), parts[1]);
            Assert.Equal("0abc12fe", parts[2]);
            Assert.Equal(24, parts[3].Length);

            var expectedSig = Convert.ToHexString(
                HMACSHA256.HashData(
                    Encoding.UTF8.GetBytes(seed),
                    Encoding.UTF8.GetBytes($"m1|{ts:x}|0abc12fe|ROOM99|abroad"))
                .AsSpan(0, 12)).ToLowerInvariant();
            Assert.Equal(expectedSig, parts[3]);
        }
    }
}
