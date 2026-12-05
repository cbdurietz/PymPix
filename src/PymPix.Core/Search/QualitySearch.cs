using System.Diagnostics;
using NetVips;
using PymPix.Core.Encoding;

namespace PymPix.Core.Search;

public sealed record Probe(int Quality, long Bytes, double Score, TimeSpan EncodeTime);

public sealed record SearchResult(
    int Quality,
    byte[] Bytes,
    double Score,
    bool Reached,
    IReadOnlyList<Probe> Probes,
    TimeSpan Elapsed)
{
    public int Encodes => Probes.Count;

    public TimeSpan EncodeTime => Probes.Aggregate(TimeSpan.Zero, (t, p) => t + p.EncodeTime);
}

/// <summary>
/// Pipeline step 5: find the smallest encoding that still reaches a target score.
/// </summary>
public static class QualitySearch
{
    /// <summary>
    /// Bisection on the quality setting between <paramref name="qMin"/> and <paramref name="qMax"/>,
    /// stopping when the bracket is at most <paramref name="tolerance"/> wide.
    /// Score is assumed to rise with quality, but not trusted to: the result is the
    /// smallest file among all probes that meet the target. If none does, qMax is
    /// probed and returned with <see cref="SearchResult.Reached"/> = false.
    /// </summary>
    /// <param name="score">Scores an encoded file against the reference.</param>
    /// <param name="meets">True when a score is at least as good as the target.</param>
    public static SearchResult Bisect(
        IImageEncoder encoder,
        Image reference,
        Func<byte[], double> score,
        Func<double, bool> meets,
        int qMin = 40,
        int qMax = 95,
        int tolerance = 3)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(tolerance, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(qMin, qMax);

        var total = Stopwatch.StartNew();
        var probes = new List<Probe>();
        var cache = new Dictionary<int, (byte[] Bytes, double Score)>();

        (byte[] Bytes, double Score) Run(int q)
        {
            if (cache.TryGetValue(q, out var hit))
            {
                return hit;
            }

            var sw = Stopwatch.StartNew();
            var bytes = encoder.Encode(reference, q);
            var encodeTime = sw.Elapsed;
            var s = score(bytes);
            probes.Add(new Probe(q, bytes.LongLength, s, encodeTime));
            return cache[q] = (bytes, s);
        }

        var lo = qMin;
        var hi = qMax;
        while (hi - lo > tolerance)
        {
            var mid = (lo + hi) / 2;
            if (meets(Run(mid).Score))
            {
                hi = mid;
            }
            else
            {
                lo = mid;
            }
        }

        // Nothing passed yet: hi is still qMax (or a bracket edge never probed).
        if (!cache.Any(kv => meets(kv.Value.Score)))
        {
            Run(hi);
        }

        var passing = cache.Where(kv => meets(kv.Value.Score)).ToList();
        if (passing.Count == 0)
        {
            var top = cache[hi];
            return new SearchResult(hi, top.Bytes, top.Score, Reached: false, probes, total.Elapsed);
        }

        var best = passing.MinBy(kv => kv.Value.Bytes.LongLength);
        return new SearchResult(best.Key, best.Value.Bytes, best.Value.Score, Reached: true, probes, total.Elapsed);
    }
}
