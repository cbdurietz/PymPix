using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;
using Perfolizer.Horology;

// dotnet run -c Release --project tools/PymPix.Benchmarks -- --filter '*'
// Pick classes with --filter '*Resize*', list them with --list flat. See docs/bench.md.
var config = DefaultConfig.Instance
    .AddDiagnoser(MemoryDiagnoser.Default)
    .AddColumn(StatisticColumn.Median)
    .HideColumns(Column.Error, Column.Gen0, Column.Gen1, Column.Gen2)
    .WithSummaryStyle(SummaryStyle.Default.WithTimeUnit(TimeUnit.Millisecond));

// Image work takes 10–600 ms per call: 3 warm-ups and 10 measured iterations give stable medians in
// minutes rather than BenchmarkDotNet's default of up to 100 iterations. --job on the command line wins.
if (!args.Any(a => a is "--job" or "-j"))
{
    config = config.AddJob(Job.Default.WithWarmupCount(3).WithIterationCount(10).WithId("PymPix"));
}

// typeof(Samples), not typeof(Program): PymPix.Api's top-level Program is visible here too.
BenchmarkSwitcher.FromAssembly(typeof(PymPix.Benchmarks.Samples).Assembly).Run(args, config);
