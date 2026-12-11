using BenchmarkDotNet.Running;

namespace OneFont.Benchmarks;

internal static class Program
{
    public static int Main(string[] args)
    {
        // "digest" and "distinct" are plain command-line modes (see ShapeTool); anything else goes to BenchmarkDotNet.
        if (args.Length > 0 && args[0] is "digest" or "distinct")
        {
            return ShapeTool.Run(args);
        }

        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
        return 0;
    }
}
