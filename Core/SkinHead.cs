using System.IO.Compression;

namespace PceCeProMax.Core
{
    /// <summary>
    /// 从 Minecraft 皮肤图（64×64 PNG）里裁出头部，放大成 64×64 的头像。
    /// 只支持 8 位 RGB/RGBA 非隔行 PNG（官方皮肤都是这种），无第三方图像库依赖。
    /// </summary>
    public static class SkinHead
    {
        private const int OutSize = 64;

        /// <summary>返回裁剪后的头部 PNG 字节；解析失败返回 null。</summary>
        public static byte[]? CreateHeadPng(byte[] skinPng)
        {
            try
            {
                var (w, h, pixels) = DecodePng(skinPng);
                if (w < 64 || h < 32) return null;

                // 头部 (8,8,8,8)；帽子层 (40,8,8,8) 叠加在头部之上
                var head = new byte[OutSize * OutSize * 4];
                Blit(pixels, w, h, 8, 8, head);
                if (w >= 64 && h >= 16) BlitOver(pixels, w, h, 40, 8, head);

                return EncodePng(OutSize, OutSize, head);
            }
            catch
            {
                return null;
            }
        }

        // 放大 8 倍贴到目标 64×64（最近邻，保持像素风）
        private static void Blit(byte[] src, int sw, int sh, int sx, int sy, byte[] dst)
        {
            for (int y = 0; y < 8; y++)
            {
                for (int x = 0; x < 8; x++)
                {
                    var sp = ((sy + y) * sw + (sx + x)) * 4;
                    for (int dy = 0; dy < 8; dy++)
                        for (int dx = 0; dx < 8; dx++)
                        {
                            var dp = ((y * 8 + dy) * OutSize + x * 8 + dx) * 4;
                            dst[dp] = src[sp];
                            dst[dp + 1] = src[sp + 1];
                            dst[dp + 2] = src[sp + 2];
                            dst[dp + 3] = src[sp + 3];
                        }
                }
            }
        }

        // 帽子层按 alpha 叠加
        private static void BlitOver(byte[] src, int sw, int sh, int sx, int sy, byte[] dst)
        {
            for (int y = 0; y < 8; y++)
            {
                for (int x = 0; x < 8; x++)
                {
                    var sp = ((sy + y) * sw + (sx + x)) * 4;
                    byte sa = src[sp + 3];
                    if (sa == 0) continue;
                    for (int dy = 0; dy < 8; dy++)
                        for (int dx = 0; dx < 8; dx++)
                        {
                            var dp = ((y * 8 + dy) * OutSize + x * 8 + dx) * 4;
                            dst[dp] = src[sp];
                            dst[dp + 1] = src[sp + 1];
                            dst[dp + 2] = src[sp + 2];
                            dst[dp + 3] = 255;
                        }
                }
            }
        }

        // ================= PNG 解码 =================

        private static (int w, int h, byte[] rgba) DecodePng(byte[] data)
        {
            if (data.Length < 8 || data[0] != 0x89 || data[1] != 0x50) throw new Exception("不是 PNG");

            int pos = 8, w = 0, h = 0; byte bitDepth = 0, colorType = 0, interlace = 0;
            using var idat = new MemoryStream();

            while (pos + 8 <= data.Length)
            {
                int len = (data[pos] << 24) | (data[pos + 1] << 16) | (data[pos + 2] << 8) | data[pos + 3];
                var type = System.Text.Encoding.ASCII.GetString(data, pos + 4, 4);
                int dataStart = pos + 8;

                if (type == "IHDR")
                {
                    w = (data[dataStart] << 24) | (data[dataStart + 1] << 16) | (data[dataStart + 2] << 8) | data[dataStart + 3];
                    h = (data[dataStart + 4] << 24) | (data[dataStart + 5] << 16) | (data[dataStart + 6] << 8) | data[dataStart + 7];
                    bitDepth = data[dataStart + 8];
                    colorType = data[dataStart + 9];
                    interlace = data[dataStart + 12];
                }
                else if (type == "IDAT")
                {
                    idat.Write(data, dataStart, len);
                }
                else if (type == "IEND") break;

                pos = dataStart + len + 4;
            }

            if (bitDepth != 8 || interlace != 0) throw new Exception("不支持的 PNG 格式");
            int channels = colorType switch { 2 => 3, 6 => 4, 0 => 1, 4 => 2, _ => throw new Exception("不支持的色彩类型") };

            idat.Position = 0;
            using var z = new ZLibStream(idat, CompressionMode.Decompress);
            using var raw = new MemoryStream();
            z.CopyTo(raw);
            var buf = raw.ToArray();

            int stride = w * channels;
            var cur = new byte[stride];
            var prev = new byte[stride];
            var rgba = new byte[w * h * 4];
            int p = 0;

            for (int y = 0; y < h; y++)
            {
                byte filter = buf[p++];
                Array.Copy(buf, p, cur, 0, stride);
                p += stride;

                for (int i = 0; i < stride; i++)
                {
                    int a = i >= channels ? cur[i - channels] : 0;
                    int b = prev[i];
                    int c = i >= channels ? prev[i - channels] : 0;
                    int v = cur[i];
                    int val = filter switch
                    {
                        0 => v,
                        1 => v + a,
                        2 => v + b,
                        3 => v + ((a + b) >> 1),
                        4 => v + Paeth(a, b, c),
                        _ => v
                    };
                    cur[i] = (byte)val;
                }

                for (int x = 0; x < w; x++)
                {
                    int si = x * channels, di = (y * w + x) * 4;
                    switch (channels)
                    {
                        case 4: rgba[di] = cur[si]; rgba[di + 1] = cur[si + 1]; rgba[di + 2] = cur[si + 2]; rgba[di + 3] = cur[si + 3]; break;
                        case 3: rgba[di] = cur[si]; rgba[di + 1] = cur[si + 1]; rgba[di + 2] = cur[si + 2]; rgba[di + 3] = 255; break;
                        case 1: rgba[di] = rgba[di + 1] = rgba[di + 2] = cur[si]; rgba[di + 3] = 255; break;
                        default: rgba[di] = rgba[di + 1] = rgba[di + 2] = 0; rgba[di + 3] = 255; break;
                    }
                }

                (prev, cur) = (cur, prev);
            }
            return (w, h, rgba);
        }

        private static int Paeth(int a, int b, int c)
        {
            int pp = a + b - c;
            int pa = Math.Abs(pp - a), pb = Math.Abs(pp - b), pc = Math.Abs(pp - c);
            if (pa <= pb && pa <= pc) return a;
            return pb <= pc ? b : c;
        }

        // ================= PNG 编码 =================

        private static byte[] EncodePng(int w, int h, byte[] rgba)
        {
            using var ms = new MemoryStream();
            ms.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });

            var ihdr = new byte[13];
            WriteInt(ihdr, 0, w); WriteInt(ihdr, 4, h);
            ihdr[8] = 8; ihdr[9] = 6; ihdr[10] = 0; ihdr[11] = 0; ihdr[12] = 0;
            WriteChunk(ms, "IHDR", ihdr);

            var raw = new byte[h * (w * 4 + 1)];
            for (int y = 0; y < h; y++)
            {
                raw[y * (w * 4 + 1)] = 0; // filter none
                Array.Copy(rgba, y * w * 4, raw, y * (w * 4 + 1) + 1, w * 4);
            }

            using var comp = new MemoryStream();
            using (var z = new ZLibStream(comp, CompressionLevel.Optimal, leaveOpen: true))
                z.Write(raw, 0, raw.Length);
            WriteChunk(ms, "IDAT", comp.ToArray());
            WriteChunk(ms, "IEND", Array.Empty<byte>());
            return ms.ToArray();
        }

        private static void WriteInt(byte[] b, int o, int v)
        {
            b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v;
        }

        private static void WriteChunk(Stream s, string type, byte[] data)
        {
            var len = new byte[4]; WriteInt(len, 0, data.Length); s.Write(len);
            var t = System.Text.Encoding.ASCII.GetBytes(type);
            s.Write(t); s.Write(data);
            var crc = Crc32(t, data);
            var cb = new byte[4]; WriteInt(cb, 0, unchecked((int)crc)); s.Write(cb);
        }

        private static uint[]? _crcTable;

        private static uint Crc32(byte[] type, byte[] data)
        {
            if (_crcTable is null)
            {
                var t = new uint[256];
                for (uint n = 0; n < 256; n++)
                {
                    uint c = n;
                    for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                    t[n] = c;
                }
                _crcTable = t;
            }
            uint crc = 0xFFFFFFFFu;
            foreach (var b in type) crc = _crcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
            foreach (var b in data) crc = _crcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return crc ^ 0xFFFFFFFFu;
        }
    }
}
