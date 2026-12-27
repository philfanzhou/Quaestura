using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Threading;
using System.Threading.Tasks;

namespace Quaestura.Service.Endpoints;

/// <summary>Process-local backpressure for uploads. Database locks remain authoritative across replicas.</summary>
public sealed class PictureUploadLimiter
{
    private static readonly Meter Meter = new("Quaestura.Pictures");
    private static readonly Histogram<double> Admission = Meter.CreateHistogram<double>("quaestura.picture.wait", "ms");
    private static readonly Histogram<double> Upload = Meter.CreateHistogram<double>("quaestura.picture.storage_write", "ms");

    private readonly SemaphoreSlim _capacity;
    private readonly SemaphoreSlim[] _edits = new SemaphoreSlim[128];

    public bool OverlapReplacements { get; }

    public PictureUploadLimiter(int maximumPoolSize)
    {
        // Leave headroom for reads on small pools. Bound memory even with a large pool.
        var slots = Math.Clamp(maximumPoolSize / 2, 1, 4);
        _capacity = new SemaphoreSlim(slots, slots);
        // Fixed stripes avoid retaining a dictionary entry per question. Collisions only delay work.
        // One busy question must leave at least one slot for independent uploads.
        OverlapReplacements = slots >= 3;
        var writers = OverlapReplacements ? 2 : 1;
        for (var i = 0; i < _edits.Length; i++) _edits[i] = new SemaphoreSlim(writers, writers);
    }

    public async Task<IDisposable> EnterAsync(Guid? questionId, CancellationToken ct)
    {
        var start = Stopwatch.GetTimestamp();
        var edit = questionId is Guid id ? _edits[(uint)id.GetHashCode() % _edits.Length] : null;
        if (edit != null) await edit.WaitAsync(ct);
        try
        {
            await _capacity.WaitAsync(ct);
            Record(Admission, start);
            return new Lease(_capacity, edit);
        }
        catch
        {
            edit?.Release();
            throw;
        }
    }

    public static async Task<List<string>> UploadAsync(Func<Task<List<string>>> write,
        Func<IReadOnlyList<string>, Task> discardAsync, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var start = Stopwatch.GetTimestamp();
        List<string> paths;
        try { paths = await write(); }
        finally { Record(Upload, start); }

        // A timeout during PUT can strand a create whose ID the caller never
        // received. The returned keys still belong solely to this attempt.
        if (ct.IsCancellationRequested)
        {
            await discardAsync(paths);
            ct.ThrowIfCancellationRequested();
        }
        return paths;
    }

    private static void Record(Histogram<double> metric, long start)
    {
        // A failing in-process listener must never leak a slot or turn a successful PUT into a failed edit.
        try { metric.Record(Stopwatch.GetElapsedTime(start).TotalMilliseconds); }
        catch (Exception) { }
    }

    private sealed class Lease(SemaphoreSlim capacity, SemaphoreSlim? edit) : IDisposable
    {
        private int _released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            capacity.Release();
            edit?.Release();
        }
    }
}
