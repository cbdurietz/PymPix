using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace PymPix.Bench;

/// <summary>
/// Step 4: drive the API with concurrent POST /optimize requests and record latency,
/// throughput and the server's memory over time (from GET /stats).
/// </summary>
internal static class LoadCommand
{
    public static async Task<int> RunAsync(BenchOptions options)
    {
        var baseUrl = options.LoadUrl!.TrimEnd('/');
        // --images may list several folders, comma-separated.
        var files = options.ImagesDir.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(dir => Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            .Select(File.ReadAllBytes)
            .ToList();
        if (files.Count == 0)
        {
            Console.Error.WriteLine($"No files in {options.ImagesDir}");
            return 1;
        }

        var label = options.Label ?? $"c{options.Concurrency}";
        Directory.CreateDirectory(options.OutDir);
        using var http = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = options.Concurrency + 4 })
        {
            Timeout = TimeSpan.FromMinutes(10),
        };

        var url = $"{baseUrl}/optimize" + (options.Query is { Length: > 0 } q ? "?" + q.TrimStart('?') : "");
        async Task<(int Status, long Bytes, double Ms)> Send(int i)
        {
            using var content = new ByteArrayContent(files[i % files.Count]);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            using var message = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
            if (options.Accept is { } accept)
            {
                message.Headers.TryAddWithoutValidation("Accept", accept);
            }

            var sw = Stopwatch.StartNew();
            try
            {
                using var response = await http.SendAsync(message);
                var body = await response.Content.ReadAsByteArrayAsync();
                return ((int)response.StatusCode, body.LongLength, sw.Elapsed.TotalMilliseconds);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                return (0, 0, sw.Elapsed.TotalMilliseconds);
            }
        }

        async Task<JsonElement> GetStats(string path = "/stats", bool post = false)
        {
            using var response = post
                ? await http.PostAsync(baseUrl + path, null)
                : await http.GetAsync(baseUrl + path);
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
        }

        // Warm-up (not measured): JIT, libvips init, thread pools.
        var warmup = options.Warmup ?? options.Concurrency * 2;
        await Task.WhenAll(Enumerable.Range(0, warmup).Select(Send));
        var start = await GetStats("/stats/reset-peak", post: true);

        var results = new (int Status, long Bytes, double Ms)[options.Requests];
        var next = -1;
        var done = 0;
        var samples = new StringBuilder("t_s,completed,rss_mb,peak_rss_mb,gc_heap_mb,gc_committed_mb,vips_mem_mb\n");
        var total = Stopwatch.StartNew();
        using var stop = new CancellationTokenSource();

        void Sample(JsonElement s, double t, int completed) => samples.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"{t:0.0},{completed},{Num(s, "rssMb"):0.0},{Num(s, "peakRssMb"):0.0},{Num(s, "gcHeapMb"):0.0},{Num(s, "gcCommittedMb"):0.0},{Num(s, "vipsMemMb"):0.0}"));

        var sampler = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                Sample(await GetStats(), total.Elapsed.TotalSeconds, Volatile.Read(ref done));
                try
                {
                    await Task.Delay(1000, stop.Token);
                }
                catch (TaskCanceledException)
                {
                }
            }
        });

        var workers = Enumerable.Range(0, options.Concurrency).Select(_ => Task.Run(async () =>
        {
            int i;
            while ((i = Interlocked.Increment(ref next)) < options.Requests)
            {
                results[i] = await Send(i);
                Interlocked.Increment(ref done);
            }
        }));
        await Task.WhenAll(workers);
        var elapsed = total.Elapsed;
        var end = await GetStats();
        Sample(end, elapsed.TotalSeconds, options.Requests);

        // Idle: does memory come back without load?
        if (options.IdleSeconds > 0)
        {
            await Task.Delay(TimeSpan.FromSeconds(options.IdleSeconds));
        }

        stop.Cancel();
        await sampler;
        var idle = await GetStats();
        Sample(idle, total.Elapsed.TotalSeconds, options.Requests);
        var trim = await GetStats("/stats/trim", post: true);

        await File.WriteAllTextAsync(Path.Combine(options.OutDir, $"load-{label}-memory.csv"), samples.ToString());

        var ok = results.Where(r => r.Status == 200).Select(r => r.Ms).Order().ToList();
        var statuses = string.Join(" ", results.GroupBy(r => r.Status).OrderBy(g => g.Key).Select(g => $"{g.Key}:{g.Count()}"));
        double P(double p) => ok.Count == 0 ? 0 : ok[Math.Min(ok.Count - 1, (int)Math.Ceiling(p * ok.Count) - 1)];

        var summaryPath = Path.Combine(options.OutDir, "load.csv");
        var header = "label,query,concurrency,requests,statuses,seconds,rps,p50_ms,p95_ms,p99_ms,max_ms,mean_kb,rss_start_mb,rss_end_mb,peak_rss_mb,rss_idle_mb,rss_after_gc_mb,rss_after_trim_mb";
        var line = string.Create(CultureInfo.InvariantCulture,
            $"{label},\"{options.Query}\",{options.Concurrency},{options.Requests},{statuses},{elapsed.TotalSeconds:0.0},{options.Requests / elapsed.TotalSeconds:0.00}," +
            $"{P(0.5):0},{P(0.95):0},{P(0.99):0},{(ok.Count > 0 ? ok[^1] : 0):0},{(results.Length > 0 ? results.Average(r => r.Bytes) / 1024 : 0):0.0}," +
            $"{Num(start, "rssMb"):0},{Num(end, "rssMb"):0},{Num(end, "peakRssMb"):0},{Num(idle, "rssMb"):0},{Num(trim, "afterGcMb"):0},{Num(trim, "afterTrimMb"):0}");
        if (!File.Exists(summaryPath))
        {
            await File.WriteAllTextAsync(summaryPath, header + "\n");
        }

        await File.AppendAllTextAsync(summaryPath, line + "\n");
        Console.WriteLine(header);
        Console.WriteLine(line);
        return 0;
    }

    private static double Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : double.NaN;
}
