namespace OneFont.Tests;

/// <summary>
/// What a mark attaches to under each lookup flag: the ignore flags never lead the search past a letter, so a mark cannot land on the
/// letter or mark of an earlier one. Letters map to glyphs from 'A': A and B are bases, C a ligature, D has no glyph class, E and F
/// are marks of attachment class 1 and also the mark filtering set, G is a mark of class 2. The attachment anchor on glyph g is
/// 100*g high, so the y offset of the last glyph says what it was attached to.
/// </summary>
public class MarkAttachmentTests
{
    private static readonly int[] Advances = [500, 100, 100, 100, 100, 0, 0, 0];

    // .notdef, which stands for the zero width non-joiner here, is classed as a base, as many fonts class their own.
    private static readonly byte[] Classes =
        LayoutFont.Gdef([(0, 2, 1), (3, 3, 2), (5, 7, 3)], [(5, 6, 1), (7, 7, 2)], [[5, 6]]);

    private static FontFace Font(int type, int flags)
    {
        int[] marks = type == 6 ? [5, 6, 7] : [5];
        int[] targets = type switch { 4 => [1, 2, 3, 4], 5 => [1, 3], _ => [1, 2, 3, 4, 5, 6, 7] };

        var markArray = new Blob().U16(marks.Length);
        foreach (int unused in marks)
        {
            markArray.U16(0).Ref(Blob.Anchor(0, 0));
        }

        var targetArray = new Blob().U16(targets.Length);
        foreach (int glyph in targets)
        {
            Blob anchor = Blob.Anchor(0, 100 * glyph);
            targetArray.Ref(type == 5 ? new Blob().U16(1).Ref(anchor) : anchor);
        }

        byte[] sub = new Blob().U16(1).Ref(Blob.Cov(marks)).Ref(Blob.Cov(targets)).U16(1).Ref(markArray).Ref(targetArray).Build();
        byte[] gpos = LayoutFont.Table(true, [new FeatureSpec("mark", 0)], [new LookupSpec(type, flags, sub)]);
        return FontFace.Load(LayoutFont.Font(Advances, Classes, null, gpos));
    }

    private static int LastY(int type, int flags, string text) =>
        TextShaping.ShapeRun(text, Font(type, flags)).SelectMany(c => c.Glyphs.ToArray()).Last().YOffset;

    private const int IgnoreBases = 0x2;
    private const int IgnoreLigatures = 0x4;
    private const int FilteringSet = 0x10;
    private const int AttachmentClass1 = 0x100;

    public static TheoryData<int> Flags => new(
        0, IgnoreBases, IgnoreLigatures, IgnoreBases | IgnoreLigatures, IgnoreBases | IgnoreLigatures | AttachmentClass1,
        IgnoreBases | IgnoreLigatures | FilteringSet, AttachmentClass1, FilteringSet);

    [Theory]
    [MemberData(nameof(Flags))]
    public void MarkToMarkStopsAtALetter(int flags)
    {
        Assert.Equal(500, LastY(6, flags, "EF"));
        foreach (string text in (string[])["EAF", "EBF", "ECF", "EDF", "AF", "CF", "DF"])
        {
            Assert.Equal(0, LastY(6, flags, text));
        }

        // A mark that the filtering set or attachment type leaves out is passed over; otherwise F stacks on G, which stacks on E.
        bool filtered = (flags & (FilteringSet | AttachmentClass1)) != 0;
        Assert.Equal(filtered ? 500 : 1200, LastY(6, flags, "EGF"));
        Assert.Equal(filtered ? 0 : 700, LastY(6, flags, "EAGF"));
    }

    [Theory]
    [MemberData(nameof(Flags))]
    public void MarkToBaseAndToLigatureTakeTheLetterBeforeTheMark(int flags)
    {
        foreach (int type in (int[])[4, 5])
        {
            Assert.Equal(100, LastY(type, flags, "AE"));
            Assert.Equal(300, LastY(type, flags, "ACE"));
            Assert.Equal(100, LastY(type, flags, "CAE"));
            Assert.Equal(100, LastY(type, flags, "CAGE"));
        }

        Assert.Equal(400, LastY(4, flags, "ADE"));
        Assert.Equal(0, LastY(5, flags, "ADE")); // D is the letter before the mark, and it is not a ligature the lookup covers
    }

    [Fact]
    public void ADefaultIgnorableThatTheFlagsSkipIsStillPassedOver()
    {
        Assert.Equal(100, LastY(4, IgnoreBases, "A\u200CE"));
        Assert.Equal(500, LastY(6, IgnoreBases, "E\u200CF"));
    }

    [Fact]
    public void AMarkFilteredOutByIgnoreMarksIsNotPositioned()
    {
        Assert.Equal(0, LastY(4, 0x8, "AE"));
        Assert.Equal(0, LastY(6, 0x8, "EF"));
    }
}
