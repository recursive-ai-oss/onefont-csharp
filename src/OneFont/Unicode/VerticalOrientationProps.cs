namespace OneFont.Unicode;

internal static class VerticalOrientationProps
{
    /// <summary>The orientation of a code point (UAX #50); code points the data does not list, and values outside the Unicode range, are rotated.</summary>
    public static VerticalOrientation Of(int cp)
    {
        ReadOnlySpan<int> first = VerticalOrientationData.First;
        ReadOnlySpan<int> last = VerticalOrientationData.Last;
        int lo = 0;
        int hi = first.Length - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            if (cp < first[mid])
            {
                hi = mid - 1;
            }
            else if (cp > last[mid])
            {
                lo = mid + 1;
            }
            else
            {
                return (VerticalOrientation)VerticalOrientationData.Value[mid];
            }
        }

        return VerticalOrientation.Rotated;
    }
}
