using System.Buffers.Binary;

namespace OneFont.Fonts;

/// <summary>
/// A read-only view of the horizontal axis of an OpenType <c>BASE</c> table (OpenType, "BASE - Baseline Table"): the baseline
/// coordinates of each script. Nothing is copied or parsed ahead; a query walks the offsets in place with bounds checks, so it never
/// allocates, never recurses and returns false on any offset or count that points outside the table.
/// </summary>
internal sealed class BaseTable
{
    private readonly ReadOnlyMemory<byte> _data;
    private readonly int _tagList;    // offset of the BaseTagList from the table start, 0 when absent
    private readonly int _scriptList; // offset of the BaseScriptList from the table start, 0 when absent

    private BaseTable(ReadOnlyMemory<byte> data, int tagList, int scriptList)
    {
        _data = data;
        _tagList = tagList;
        _scriptList = scriptList;
    }

    /// <summary>Reads the header and the horizontal axis; null when there is no horizontal axis the queries could use.</summary>
    public static BaseTable? TryCreate(ReadOnlyMemory<byte> table)
    {
        ReadOnlySpan<byte> d = table.Span;

        // Header: majorVersion, minorVersion, horizAxisOffset, vertAxisOffset (1.1 adds itemVarStoreOffset, which is not needed here).
        if (!TryU16(d, 0, out int major) || major != 1 || !TryU16(d, 4, out int horizAxis) || horizAxis == 0)
        {
            return null;
        }

        // Axis table: baseTagListOffset and baseScriptListOffset, both from the start of the axis table; the tag list may be null.
        if (!TryU16(d, horizAxis, out int tagListRel) || !TryU16(d, horizAxis + 2, out int scriptListRel) || scriptListRel == 0 || tagListRel == 0)
        {
            return null;
        }

        return new BaseTable(table, horizAxis + tagListRel, horizAxis + scriptListRel);
    }

    /// <summary>Looks a baseline up by its tag for a script, falling back to the <c>DFLT</c> script record when the script has none.</summary>
    public bool TryGetBaseline(uint baselineTag, uint scriptTag, out int units)
    {
        units = 0;
        ReadOnlySpan<byte> d = _data.Span;

        // BaseScriptList: baseScriptCount, then records of (baseScriptTag, baseScriptOffset from the list start) sorted by tag.
        if (!TryU16(d, _scriptList, out int scriptCount))
        {
            return false;
        }

        int script = FindScript(d, scriptCount, scriptTag);
        if (script < 0 && scriptTag != DefaultScript)
        {
            // OpenType BASE: "DFLT" is the script to use when the requested script has no record.
            script = FindScript(d, scriptCount, DefaultScript);
        }

        if (script < 0)
        {
            return false;
        }

        // BaseTagList: baseTagCount, then the tags; the position of a tag is the index into the BaseValues coordinates.
        if (!TryU16(d, _tagList, out int tagCount))
        {
            return false;
        }

        int tagIndex = -1;
        for (int i = 0; i < tagCount; i++)
        {
            if (!TryU32(d, _tagList + 2 + (i * 4), out uint t))
            {
                return false;
            }

            if (t == baselineTag)
            {
                tagIndex = i;
                break;
            }
        }

        if (tagIndex < 0)
        {
            return false;
        }

        // BaseScript: baseValuesOffset (from the BaseScript start; null when the script has none), defaultMinMaxOffset, langsys records.
        if (!TryU16(d, script, out int valuesRel) || valuesRel == 0)
        {
            return false;
        }

        // BaseValues: defaultBaselineIndex, baseCoordCount, then baseCoordOffsets from the BaseValues start.
        int values = script + valuesRel;
        if (!TryU16(d, values + 2, out int coordCount) || tagIndex >= coordCount || !TryU16(d, values + 4 + (tagIndex * 2), out int coordRel) || coordRel == 0)
        {
            return false;
        }

        // BaseCoord formats 1 to 3 all start with format and a signed coordinate; the reference glyph point of format 2 and the
        // device table of format 3 only refine the value for a given size and are not used.
        int coord = values + coordRel;
        if (!TryU16(d, coord, out int format) || format < 1 || format > 3 || !TryU16(d, coord + 2, out int value))
        {
            return false;
        }

        units = (short)value;
        return true;
    }

    private const uint DefaultScript = 0x44464C54; // "DFLT"

    private int FindScript(ReadOnlySpan<byte> d, int count, uint tag)
    {
        for (int i = 0; i < count; i++)
        {
            int rec = _scriptList + 2 + (i * 6);
            if (!TryU32(d, rec, out uint t) || !TryU16(d, rec + 4, out int rel))
            {
                return -1;
            }

            if (t == tag)
            {
                return rel == 0 ? -1 : _scriptList + rel;
            }
        }

        return -1;
    }

    private static bool TryU16(ReadOnlySpan<byte> d, int o, out int v)
    {
        if (o < 0 || o > d.Length - 2)
        {
            v = 0;
            return false;
        }

        v = BinaryPrimitives.ReadUInt16BigEndian(d.Slice(o, 2));
        return true;
    }

    private static bool TryU32(ReadOnlySpan<byte> d, int o, out uint v)
    {
        if (o < 0 || o > d.Length - 4)
        {
            v = 0;
            return false;
        }

        v = BinaryPrimitives.ReadUInt32BigEndian(d.Slice(o, 4));
        return true;
    }
}
