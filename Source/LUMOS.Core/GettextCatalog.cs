using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;

namespace LUMOS.Core;

/// <summary>
/// First-party GNU Gettext .po / .mo localization catalog reader and binary .mo compiler.
/// Zero external libintl dependency; loads standard /opt/lumos/locale/{lang}/LC_MESSAGES/lumos.mo
/// files with O(1) dictionary lookup and falls back to .po source files when present.
/// </summary>
public static class GettextCatalog
{
    private const UInt32 MoMagicLittleEndian = 0x950412DEU;
    private const UInt32 MoMagicBigEndian = 0xDE120495U;

    private static readonly ConcurrentDictionary<String, Dictionary<String, String>> Loaded = new(StringComparer.OrdinalIgnoreCase);

    private static readonly String[] SearchRoots =
    [
        "/opt/lumos/locale",
        "/usr/share/locale",
        Path.Combine(AppContext.BaseDirectory, "Locale")
    ];

    public static Boolean TryTranslate(String languageCode, String key, out String value)
    {
        Dictionary<String, String> map = Loaded.GetOrAdd(languageCode, LoadLanguageCatalog);
        if (map.TryGetValue(key, out String? found) && !String.IsNullOrEmpty(found))
        {
            value = found;
            return true;
        }

        value = String.Empty;
        return false;
    }

    public static void InvalidateCache()
    {
        Loaded.Clear();
    }

    private static Dictionary<String, String> LoadLanguageCatalog(String lang)
    {
        Dictionary<String, String> result = new(StringComparer.Ordinal);
        for (Int32 i = 0; i < SearchRoots.Length; i++)
        {
            String root = SearchRoots[i];
            String moPath = Path.Combine(root, lang, "LC_MESSAGES", "lumos.mo");
            if (File.Exists(moPath))
            {
                try
                {
                    ParseMoBytes(File.ReadAllBytes(moPath), result);
                    if (result.Count > 0)
                    {
                        return result;
                    }
                }
                catch
                {
                    // Ignore malformed .mo and try next path.
                }
            }

            String poPath = Path.Combine(root, lang, "lumos.po");
            if (File.Exists(poPath))
            {
                try
                {
                    ParsePoText(File.ReadAllText(poPath, Encoding.UTF8), result);
                    if (result.Count > 0)
                    {
                        return result;
                    }
                }
                catch
                {
                    // Ignore malformed .po and try next path.
                }
            }
        }

        return result;
    }

    public static void ParseMoBytes(ReadOnlySpan<Byte> data, Dictionary<String, String> target)
    {
        if (data.Length < 28)
        {
            return;
        }

        UInt32 magic = BinaryPrimitives.ReadUInt32LittleEndian(data[0..4]);
        Boolean bigEndian;
        if (magic == MoMagicLittleEndian)
        {
            bigEndian = false;
        }
        else if (magic == MoMagicBigEndian)
        {
            bigEndian = true;
        }
        else
        {
            return;
        }

        UInt32 count = ReadU32(data, 8, bigEndian);
        UInt32 origOffset = ReadU32(data, 12, bigEndian);
        UInt32 transOffset = ReadU32(data, 16, bigEndian);

        if (count > 100_000U || origOffset + (count * 8U) > (UInt32)data.Length || transOffset + (count * 8U) > (UInt32)data.Length)
        {
            return;
        }

        for (UInt32 i = 0; i < count; i++)
        {
            Int32 oEntry = (Int32)(origOffset + (i * 8U));
            Int32 tEntry = (Int32)(transOffset + (i * 8U));
            Int32 oLen = (Int32)ReadU32(data, oEntry, bigEndian);
            Int32 oPos = (Int32)ReadU32(data, oEntry + 4, bigEndian);
            Int32 tLen = (Int32)ReadU32(data, tEntry, bigEndian);
            Int32 tPos = (Int32)ReadU32(data, tEntry + 4, bigEndian);

            if (oLen <= 0 || tLen <= 0 || oPos < 0 || tPos < 0 || oPos + oLen > data.Length || tPos + tLen > data.Length)
            {
                continue;
            }

            String msgid = Encoding.UTF8.GetString(data.Slice(oPos, oLen));
            String msgstr = Encoding.UTF8.GetString(data.Slice(tPos, tLen));
            target[msgid] = msgstr;
        }
    }

    public static void ParsePoText(String text, Dictionary<String, String> target)
    {
        String? curId = null;
        StringBuilder curStr = new();
        Boolean readingStr = false;
        String[] lines = text.Split('\n');

        for (Int32 i = 0; i < lines.Length; i++)
        {
            String line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                if (curId is not null && readingStr && curId.Length > 0 && curStr.Length > 0)
                {
                    target[curId] = curStr.ToString();
                }

                curId = null;
                curStr.Clear();
                readingStr = false;
                continue;
            }

            if (line.StartsWith("msgid ", StringComparison.Ordinal))
            {
                if (curId is not null && readingStr && curId.Length > 0 && curStr.Length > 0)
                {
                    target[curId] = curStr.ToString();
                }

                curId = UnquotePo(line[6..].Trim());
                curStr.Clear();
                readingStr = false;
            }
            else if (line.StartsWith("msgstr ", StringComparison.Ordinal))
            {
                curStr.Clear();
                curStr.Append(UnquotePo(line[7..].Trim()));
                readingStr = true;
            }
            else if (line.StartsWith('"'))
            {
                String seg = UnquotePo(line);
                if (readingStr)
                {
                    curStr.Append(seg);
                }
                else if (curId is not null)
                {
                    curId += seg;
                }
            }
        }

        if (curId is not null && readingStr && curId.Length > 0 && curStr.Length > 0)
        {
            target[curId] = curStr.ToString();
        }
    }

    public static Byte[] CompileToMoBytes(IReadOnlyDictionary<String, String> entries)
    {
        List<KeyValuePair<Byte[], Byte[]>> sorted = [];
        foreach (KeyValuePair<String, String> kv in entries)
        {
            sorted.Add(new KeyValuePair<Byte[], Byte[]>(
                Encoding.UTF8.GetBytes(kv.Key),
                Encoding.UTF8.GetBytes(kv.Value)));
        }

        sorted.Sort(static (a, b) => a.Key.AsSpan().SequenceCompareTo(b.Key.AsSpan()));

        Int32 n = sorted.Count;
        Int32 headerLen = 28;
        Int32 origTableOffset = headerLen;
        Int32 transTableOffset = origTableOffset + (n * 8);
        Int32 dataOffset = transTableOffset + (n * 8);

        Int32 totalBytes = dataOffset;
        for (Int32 i = 0; i < n; i++)
        {
            totalBytes += sorted[i].Key.Length + 1 + sorted[i].Value.Length + 1;
        }

        Byte[] buf = new Byte[totalBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), MoMagicLittleEndian);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), 0U);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8, 4), (UInt32)n);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(12, 4), (UInt32)origTableOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(16, 4), (UInt32)transTableOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(20, 4), 0U);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(24, 4), 0U);

        Int32 cursor = dataOffset;
        for (Int32 i = 0; i < n; i++)
        {
            Byte[] k = sorted[i].Key;
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(origTableOffset + (i * 8), 4), (UInt32)k.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(origTableOffset + (i * 8) + 4, 4), (UInt32)cursor);
            Buffer.BlockCopy(k, 0, buf, cursor, k.Length);
            cursor += k.Length + 1;
        }

        for (Int32 i = 0; i < n; i++)
        {
            Byte[] v = sorted[i].Value;
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(transTableOffset + (i * 8), 4), (UInt32)v.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(transTableOffset + (i * 8) + 4, 4), (UInt32)cursor);
            Buffer.BlockCopy(v, 0, buf, cursor, v.Length);
            cursor += v.Length + 1;
        }

        return buf;
    }

    private static UInt32 ReadU32(ReadOnlySpan<Byte> data, Int32 offset, Boolean bigEndian)
    {
        return bigEndian
            ? BinaryPrimitives.ReadUInt32BigEndian(data.Slice(offset, 4))
            : BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
    }

    private static String UnquotePo(String s)
    {
        if (s.Length >= 2 && s[0] == '"' && s[^1] == '"')
        {
            s = s[1..^1];
        }

        return s.Replace("\\n", "\n", StringComparison.Ordinal)
                .Replace("\\t", "\t", StringComparison.Ordinal)
                .Replace("\\\"", "\"", StringComparison.Ordinal)
                .Replace("\\\\", "\\", StringComparison.Ordinal);
    }
}
