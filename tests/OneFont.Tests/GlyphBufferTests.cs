using System.Diagnostics;
using OneFont.Fonts;
using OneFont.Shaping;

namespace OneFont.Tests;

/// <summary>The glyph buffer's gap: edits at any position must give what a plain list gives.</summary>
public class GlyphBufferTests
{
    [Fact]
    public void RandomEditsMatchAList()
    {
        var rng = new Random(20261201);
        for (int round = 0; round < 200; round++)
        {
            var buffer = new GlyphBuffer(rng.Next(0, 8));
            var model = new List<int>();
            int next = 1;
            for (int op = 0; op < 120; op++)
            {
                switch (rng.Next(4))
                {
                    case 0:
                        buffer.Add(new GlyphInfo { Glyph = next });
                        model.Add(next++);
                        break;
                    case 1:
                        {
                            int at = rng.Next(0, model.Count + 1);
                            int n = rng.Next(1, 5);
                            buffer.Insert(at, n);
                            for (int k = 0; k < n; k++)
                            {
                                buffer[at + k].Glyph = next;
                                model.Insert(at + k, next++);
                            }

                            break;
                        }

                    case 2:
                        if (model.Count > 0)
                        {
                            int at = rng.Next(model.Count);
                            buffer.RemoveAt(at);
                            model.RemoveAt(at);
                        }

                        break;
                    default:
                        if (model.Count > 0)
                        {
                            int at = rng.Next(model.Count);
                            buffer[at].Glyph = -next;
                            model[at] = -next++;
                        }

                        break;
                }

                Assert.Equal(model.Count, buffer.Count);
            }

            for (int i = 0; i < model.Count; i++)
            {
                Assert.Equal(model[i], buffer[i].Glyph);
            }

            // The array view is the same records in order.
            GlyphInfo[] flat = buffer.Info;
            for (int i = 0; i < model.Count; i++)
            {
                Assert.Equal(model[i], flat[i].Glyph);
            }
        }
    }

    [Fact]
    public void InsertedSlotsStartEmpty()
    {
        var buffer = new GlyphBuffer(4);
        for (int i = 0; i < 6; i++)
        {
            buffer.Add(new GlyphInfo { Glyph = 7, Cluster = 3, Class = 3 });
        }

        buffer.RemoveAt(2);
        buffer.Insert(2, 3);
        Assert.Equal(8, buffer.Count);
        for (int k = 2; k < 5; k++)
        {
            Assert.Equal(0, buffer[k].Glyph);
            Assert.Equal(0, buffer[k].Cluster);
        }

        Assert.Equal(7, buffer[5].Glyph);
    }
}

/// <summary>A lookup that grows a long run must not make shaping quadratic in the run's length.</summary>
public class LongRunShapingTests
{
    private static FontFace Doubling() =>
        FontFace.Load(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", "synthetic", "doubling-context.ttf")));

    private static long Time(FontFace face, int length)
    {
        var sw = Stopwatch.StartNew();
        IReadOnlyList<ShapedCluster> clusters = TextShaping.ShapeRun(new string('A', length), face);
        sw.Stop();
        Assert.NotEmpty(clusters);
        return sw.ElapsedMilliseconds;
    }

    [Fact]
    public void HundredThousandCharactersInTheDoublingFontFinishQuickly()
    {
        FontFace face = Doubling();
        Time(face, 1_000); // warm up
        long elapsed = Time(face, 100_000);
        TestReport.Line($"doubling font, 100000 characters: {elapsed} ms");

        // Before the gap buffer this took minutes; it is well under a second. The bound leaves room for a loaded machine.
        Assert.True(elapsed < 10_000, $"took {elapsed} ms");
    }

    [Fact]
    public void TimeGrowsLinearlyWithTheRun()
    {
        FontFace face = Doubling();
        Time(face, 1_000);
        long small = Math.Max(Time(face, 12_500), 20);
        long large = Time(face, 100_000);

        // Eight times the text: linear is about 8x, quadratic about 64x. 24x separates them with room for noise.
        Assert.True(large < 24 * small, $"12,500 characters took {small} ms, 100,000 took {large} ms");
    }

    [Fact]
    public void RunsThatNeedNoGrowthAreUnchanged()
    {
        // The doubling font maps nothing but A; other text passes through with one glyph per character.
        FontFace face = Doubling();
        IReadOnlyList<ShapedCluster> clusters = TextShaping.ShapeRun("BBBB", face);
        Assert.Equal(4, clusters.Count);
    }
}
