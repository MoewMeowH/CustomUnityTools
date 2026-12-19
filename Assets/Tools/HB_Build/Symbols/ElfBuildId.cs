using System;
using System.IO;
using System.Text;

namespace HB.CustomBuild.Editor
{
    /// <summary>
    /// ELF 파일의 GNU BuildId(NT_GNU_BUILD_ID)를 읽는다. 크래시 로그의 "(BuildId: …)"와 같은 소문자 hex.
    /// 섹션 헤더의 SHT_NOTE를 훑는다 (strip된 so · 분리한 .dbg 모두 섹션 헤더가 남아 있다).
    /// </summary>
    internal static class ElfBuildId
    {
        private const uint SHT_NOTE = 7;
        private const uint NT_GNU_BUILD_ID = 3;

        /// <summary> BuildId hex. ELF가 아니거나 노트가 없으면 null. stream은 Seek가 돼야 한다 </summary>
        public static string Read(Stream stream)
        {
            var br = new BinaryReader(stream, Encoding.ASCII, true);
            if (stream.Length < 0x40) return null;
            stream.Position = 0;
            byte[] ident = br.ReadBytes(16);
            if (ident[0] != 0x7f || ident[1] != (byte)'E' || ident[2] != (byte)'L' || ident[3] != (byte)'F') return null;
            bool is64 = ident[4] == 2;
            // 빅 엔디언 ELF는 Android ABI에 없다
            if ((ident[4] != 1 && !is64) || ident[5] != 1) return null;

            long shoff;
            int shentsize, shnum;
            if (is64)
            {
                stream.Position = 0x28; shoff = br.ReadInt64();
                stream.Position = 0x3A; shentsize = br.ReadUInt16(); shnum = br.ReadUInt16();
            }
            else
            {
                stream.Position = 0x20; shoff = br.ReadUInt32();
                stream.Position = 0x2E; shentsize = br.ReadUInt16(); shnum = br.ReadUInt16();
            }
            if (shoff <= 0 || shentsize <= 0 || shoff + (long)shnum * shentsize > stream.Length) return null;

            for (int i = 0; i < shnum; i++)
            {
                long header = shoff + (long)i * shentsize;
                stream.Position = header + 4;
                if (br.ReadUInt32() != SHT_NOTE) continue;

                long offset, size;
                if (is64)
                {
                    stream.Position = header + 0x18; offset = br.ReadInt64(); size = br.ReadInt64();
                }
                else
                {
                    stream.Position = header + 0x10; offset = br.ReadUInt32(); size = br.ReadUInt32();
                }
                long end = offset + size;
                if (offset < 0 || end > stream.Length) continue;

                stream.Position = offset;
                while (stream.Position + 12 <= end)
                {
                    uint nameSize = br.ReadUInt32(), descSize = br.ReadUInt32(), type = br.ReadUInt32();
                    long namePadded = (nameSize + 3) & ~3L, descPadded = (descSize + 3) & ~3L;
                    if (stream.Position + namePadded + descPadded > end) break;
                    byte[] name = br.ReadBytes((int)namePadded);
                    byte[] desc = br.ReadBytes((int)descPadded);
                    if (type == NT_GNU_BUILD_ID && nameSize == 4 && name[0] == 'G' && name[1] == 'N' && name[2] == 'U' && name[3] == 0)
                        return ToHex(desc, (int)descSize);
                }
            }
            return null;
        }

        private static string ToHex(byte[] bytes, int count)
        {
            var sb = new StringBuilder(count * 2);
            for (int i = 0; i < count; i++)
                sb.Append(bytes[i].ToString("x2"));
            return sb.ToString();
        }
    }
}
