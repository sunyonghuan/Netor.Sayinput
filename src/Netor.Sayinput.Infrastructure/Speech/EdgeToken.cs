using System.Globalization;
using System.Text;

namespace Netor.Sayinput.Infrastructure.Speech;

/// <summary>
/// Edge 朗读消费者接口的 Sec-MS-GEC 令牌（v2）。对应 策划 01 §远程合成 的后备通道。
/// </summary>
/// <remarks>
/// 这里的 SHA-256 与标准实现不同：初值、消息调度、轮常数各有一处刻意偏差，
/// 还有一段 64 位混合摘要。2026-11-30 实测确认微软只接受这一套结果
/// （标准 SHA-256、小写、加前缀、空令牌、随机令牌全部 403），
/// 因此不能替换为 <see cref="System.Security.Cryptography.SHA256"/>。
/// </remarks>
internal static class EdgeToken
{
    /// <summary>消费者朗读接口的固定客户端令牌，随协议一起公开，不是用户密钥。</summary>
    public const string TrustedClientToken = "6A5AA1D4EAFF4E9FB37E23D68491D6F4";

    private const double WinEpoch = 11644473600.0;
    private const double SToNsOver100 = 1e7;

    private static readonly uint[] Sha256Initial =
    [
        0x6A09E667u, 0xBB67AE85u, 0x3C6EF372u, 0xA54FF53Au,
        0x510E527Fu, 0x9B05688Cu, 0x1F83D9ABu, 0x5BE0CD19u,
    ];

    private static readonly uint[] Sha256State =
    [
        0xFD9FBEA2u, 0x91243CE7u, 0xBE499094u, 0xCD2E1E0Au,
        0x6C006F49u, 0x04BD35ABu, 0xFEB0A7E4u, 0x03EFFBD2u,
    ];

    private static readonly uint[] Sha256Schedule =
    [
        0xEB24BF9Eu, 0x1558691Fu, 0xA0C09EE2u, 0x0CFA32BAu, 0xA622EE8Cu, 0xD1DD9491u, 0xC0DD25A0u,
        0xF9E70AB6u, 0xF0C31573u, 0x7058CE4Eu, 0x7188E606u, 0x00E5AB33u, 0xD258B060u, 0x72766564u,
    ];

    private static readonly uint[] RoundConstants =
    [
        0x428A2F98u, 0x71374491u, 0xB5C0FBCFu, 0xE9B5DBA5u, 0x3956C25Bu, 0x59F111F1u, 0x923F82A4u,
        0xAB1C5ED5u, 0xD807AA98u, 0x12835B01u, 0x243185BEu, 0x550C7DC3u, 0x72BE5D74u, 0x80DEB1FEu,
        0x9BDC06A7u, 0xC19BF174u, 0xE49B69C1u, 0xEFBE4786u, 0x0FC19DC6u, 0x240CA1CCu, 0x2DE92C6Fu,
        0x4A7484AAu, 0x5CB0A9DCu, 0x76F988DAu, 0x983E5152u, 0xA831C66Du, 0xB00327C8u, 0xBF597FC7u,
        0xC6E00BF3u, 0xD5A79147u, 0x06CA6351u, 0x14292967u, 0x27B70A85u, 0x2E1B2138u, 0x4D2C6DFCu,
        0x53380D13u, 0x650A7354u, 0x766A0ABBu, 0x81C2C92Eu, 0x92722C85u, 0xA2BFE8A1u, 0xA81A664Bu,
        0xC24B8B70u, 0xC76C51A3u, 0xD192E819u, 0xD6990624u, 0xF40E3585u, 0x106AA070u, 0x19A4C116u,
        0x1E376C08u, 0x2748774Cu, 0x34B0BCB5u, 0x391C0CB3u, 0x4ED8AA4Au, 0x5B9CCA4Fu, 0x682E6FF3u,
        0x748F82EEu, 0x78A5636Fu, 0x84C87814u, 0x8CC70208u, 0x90BEFFFAu, 0xA4506CEBu, 0xBEF9A3F7u,
        0xC67178F2u,
    ];

    private const uint Sha256Adjustment = 0xC9DC06A7u;
    private const uint Sha256Sigma0Adjustment = 0x059C0B80u;
    private const uint Sha256Sigma1Adjustment = 0x000B92C0u;

    private static readonly (uint Coef, uint Offset)[] Cs64Coefficients =
    [
        (0xE82E91B1u, 0xB32700D0u), (0x44DE24C6u, 0x88DFF51Du), (0x3BEB65BCu, 0x29514038u),
        (0xC89C5933u, 0xB328CBDFu), (0x8D1EC211u, 0xD405B4D5u), (0x314EF5D5u, 0x26E55F3Cu),
        (0xE92491B1u, 0x607801C6u), (0xF0A5B9D5u, 0x82B2C1FBu), (0x06064CF3u, 0xFA51A3DAu),
        (0xDA79FA60u, 0x207CC464u), (0xBED20560u, 0x3C3C74F3u), (0x89F9C9F8u, 0xD2D14B61u),
        (0x35FA38C6u, 0xBB04A2C1u), (0xCB49E3C6u, 0xC5626167u),
    ];

    private const uint Cs64Factor = 0x82893933u;
    private const uint Cs64Adjustment0 = 0xF2F90B1Au;
    private const uint Cs64Adjustment1 = 0x0B1A0000u;

    /// <summary>生成 v2 令牌，格式为 16 位十六进制、连字符、64 位十六进制摘要。</summary>
    public static string Generate(DateTimeOffset now, int bucketOffsetSeconds = 0)
    {
        var ticks = (double)(now.ToUnixTimeSeconds() + bucketOffsetSeconds);
        ticks += WinEpoch;
        ticks -= ticks % 300;
        ticks *= SToNsOver100;

        var seed = ((long)ticks).ToString(CultureInfo.InvariantCulture) + TrustedClientToken;
        var data = Encoding.ASCII.GetBytes(seed);
        var digest = Sha256Digest(data);
        var (low, high) = Cs64Digest(data, digest);
        return $"{LeHex(low)}{LeHex(high)}-{Convert.ToHexString(digest)}";
    }

    private static string LeHex(uint value) =>
        $"{(value & 0xFF):X2}{((value >> 8) & 0xFF):X2}{((value >> 16) & 0xFF):X2}{((value >> 24) & 0xFF):X2}";

    private static uint Rol16(uint value) => (value << 16) | (value >> 16);
    private static uint Rotr(uint value, int bits) => (value >> bits) | (value << (32 - bits));

    private static uint SmallSigma0(uint value) =>
        (value >> 7) ^ (value << 25) ^ (value >> 18) ^ (value << 14) ^ (value >> 3);

    private static uint SmallSigma1(uint value) =>
        (value >> 17) ^ (value << 15) ^ (value >> 19) ^ (value << 13) ^ (value >> 10);

    private static uint BigSigma0(uint a) => Rotr(a, 2) ^ Rotr(a, 13) ^ Rotr(a, 22);
    private static uint BigSigma1(uint e) => Rotr(e, 6) ^ Rotr(e, 11) ^ Rotr(e, 25);
    private static uint Ch(uint e, uint f, uint g) => g ^ (e & (f ^ g));
    private static uint Maj(uint a, uint b, uint c) => (a & b) | (c & (a | b));

    private static uint[] Sha256Rounds(uint[] state, uint[] words, int firstRound)
    {
        uint a = state[0], b = state[1], c = state[2], d = state[3];
        uint e = state[4], f = state[5], g = state[6], h = state[7];

        for (var i = firstRound; i < 64; i++)
        {
            var k = firstRound == 14 && i == 14 ? Sha256Adjustment : RoundConstants[i];
            var t1 = h + BigSigma1(e) + Ch(e, f, g) + k + words[i];
            var t2 = BigSigma0(a) + Maj(a, b, c);
            h = g;
            g = f;
            f = e;
            e = d + t1;
            d = c;
            c = b;
            b = a;
            a = t1 + t2;
        }

        return [a, b, c, d, e, f, g, h];
    }

    private static void ExpandSchedule(uint[] words, int firstWord)
    {
        for (var i = firstWord; i < 64; i++)
        {
            words[i] = SmallSigma1(words[i - 2]) + words[i - 7]
                       + SmallSigma0(words[i - 15]) + words[i - 16];
        }
    }

    private static uint[] Sha256Init(ReadOnlySpan<byte> seed)
    {
        var words = new uint[64];
        words[14] = (uint)((seed[0] << 16) | (seed[1] << 8) | seed[2]);
        words[15] = ((uint)seed[3] << 24) | ((uint)seed[4] << 16) | ((uint)seed[5] << 8) | seed[6];

        for (var i = 16; i < 30; i++)
        {
            var value = Sha256Schedule[i - 16];
            if (i - 2 >= 14)
            {
                value += i == 16
                    ? SmallSigma1(words[i - 2]) ^ Sha256Sigma1Adjustment
                    : SmallSigma1(words[i - 2]);
            }

            if (i - 7 >= 14)
            {
                value += words[i - 7];
            }

            if (i - 15 >= 14)
            {
                value += i == 29
                    ? SmallSigma0(words[i - 15]) ^ Sha256Sigma0Adjustment
                    : SmallSigma0(words[i - 15]);
            }

            words[i] = value;
        }

        words[30] = SmallSigma1(words[28]) + words[23] + SmallSigma0(words[15]) + words[14]
                    + Sha256Adjustment - RoundConstants[14];
        ExpandSchedule(words, 31);

        var working = Sha256Rounds(Sha256State, words, 14);
        var result = new uint[8];
        for (var i = 0; i < 8; i++)
        {
            result[i] = Sha256Initial[i] + working[i];
        }

        return result;
    }

    private static byte[] Sha256Digest(byte[] data)
    {
        if (data.Length < 7)
        {
            throw new ArgumentException("令牌种子至少需要 7 字节。", nameof(data));
        }

        var length = 57 + data.Length;
        var padded = new List<byte>();
        for (var i = 7; i < data.Length; i++)
        {
            padded.Add(data[i]);
        }

        padded.Add(0x80);
        var zeros = ((55 - length) % 64 + 64) % 64;
        for (var i = 0; i < zeros; i++)
        {
            padded.Add(0);
        }

        var bits = (ulong)length * 8UL;
        for (var i = 7; i >= 0; i--)
        {
            padded.Add((byte)((bits >> (i * 8)) & 0xFF));
        }

        var state = Sha256Init(data.AsSpan(0, 7));
        for (var offset = 0; offset < padded.Count; offset += 64)
        {
            var words = new uint[64];
            for (var i = 0; i < 16; i++)
            {
                words[i] = ((uint)padded[offset + i * 4] << 24)
                           | ((uint)padded[offset + i * 4 + 1] << 16)
                           | ((uint)padded[offset + i * 4 + 2] << 8)
                           | padded[offset + i * 4 + 3];
            }

            ExpandSchedule(words, 16);
            var working = Sha256Rounds(state, words, 0);
            for (var i = 0; i < 8; i++)
            {
                state[i] += working[i];
            }
        }

        var digest = new byte[32];
        for (var i = 0; i < 8; i++)
        {
            digest[i * 4] = (byte)(state[i] >> 24);
            digest[i * 4 + 1] = (byte)(state[i] >> 16);
            digest[i * 4 + 2] = (byte)(state[i] >> 8);
            digest[i * 4 + 3] = (byte)state[i];
        }

        return digest;
    }

    private static (uint, uint) Cs64Digest(byte[] data, byte[] digest)
    {
        var keyA = ((uint)digest[0] | ((uint)digest[1] << 8) | ((uint)digest[2] << 16) | ((uint)digest[3] << 24)) | 1u;
        var keyB = ((uint)digest[4] | ((uint)digest[5] << 8) | ((uint)digest[6] << 16) | ((uint)digest[7] << 24)) | 1u;
        var factors = new[] { keyA * Cs64Factor, keyB * Cs64Factor };

        var terms = new List<uint>();
        var offsets = new List<uint>();
        for (var i = 0; i < Cs64Coefficients.Length; i++)
        {
            terms.Add(Cs64Coefficients[i].Coef * factors[i % 2]);
            offsets.Add(Cs64Coefficients[i].Offset);
        }

        var words = WordsLe4Even(data);
        for (var index = 0; index < words.Count; index++)
        {
            var word = words[index];
            var term = word * (index % 2 == 0 ? keyA : keyB);
            var offset = Rol16(word) * (index % 2 == 0 ? 0xEF0569FBu : 0xC31713DBu);
            if (index == 0)
            {
                term += Cs64Adjustment0 * factors[0];
                offset += Cs64Adjustment1;
            }

            terms.Add(term);
            offsets.Add(offset);
        }

        uint swapAcc = 0, swapLast = 0, state = 0, acc = 0;
        for (var i = 0; i < terms.Count; i += 2)
        {
            var x = terms[i];
            var y = terms[i + 1];

            var rotated = Rol16(offsets[i] + x);
            var product = rotated * 0x76F50F34u;
            swapAcc += Rol16(product) * 0xC3EFEA97u + product;

            rotated = Rol16(offsets[i + 1] + y);
            product = rotated * 0x1881CE3Cu;
            swapLast = Rol16(product) * 0x35BD1EC9u + product;
            swapAcc += swapLast;

            state = state * keyA + x;
            state = Rol16(state) * 0xCF98B111u;
            state = Rol16(state) * 0x87085B9Fu;
            state = Rol16(state) * 0x12CEB96Du;
            state = Rol16(state) * 0x257E1D83u;
            acc += state;

            var next = state * keyB + y;
            next = Rol16(next) * 0xA27416F5u;
            next = Rol16(next) * 0xD38396FFu;
            state = Rol16(Rol16(next) * 0x7C932B89u) * 0xBFA49F69u;
            acc += state;
        }

        return (swapLast ^ state, swapAcc ^ acc);
    }

    private static List<uint> WordsLe4Even(byte[] data)
    {
        var buffer = new byte[data.Length + 1];
        Array.Copy(data, 0, buffer, 1, data.Length);
        var pad = (4 - buffer.Length % 4) % 4;
        var padded = new byte[buffer.Length + pad];
        Array.Copy(buffer, padded, buffer.Length);

        var words = new List<uint>();
        for (var i = 0; i < padded.Length; i += 4)
        {
            words.Add((uint)padded[i]
                      | ((uint)padded[i + 1] << 8)
                      | ((uint)padded[i + 2] << 16)
                      | ((uint)padded[i + 3] << 24));
        }

        if (words.Count % 2 == 1)
        {
            words.Add(0);
        }

        return words;
    }
}
