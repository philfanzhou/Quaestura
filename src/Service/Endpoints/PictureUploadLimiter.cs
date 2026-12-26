using System;
using System.Threading;
using System.Threading.Tasks;

namespace Quaestura.Service.Endpoints;

/// <summary>Process-local backpressure for uploads. Database locks remain authoritative across replicas.</summary>
public sealed class PictureUploadLimiter
{
    private readonly SemaphoreSlim _capacity;
    private readonly SemaphoreSlim[] _edits = new SemaphoreSlim[128];

    public PictureUploadLimiter(int maximumPoolSize)
    {
        // Leave headroom for reads on small pools. Bound memory even with a large pool.
        var slots = Math.Clamp(maximumPoolSize / 2, 1, 4);
        _capacity = new SemaphoreSlim(slots, slots);
        // Fixed stripes avoid retaining a dictionary entry per question. Collisions only delay work.
        for (var i = 0; i < _edits.Length; i++) _edits[i] = new SemaphoreSlim(1, 1);
    }

    public async Task<IDisposable> EnterAsync(Guid? questionId, CancellationToken ct)
    {
        var edit = questionId is Guid id ? _edits[(uint)id.GetHashCode() % _edits.Length] : null;
        if (edit != null) await edit.WaitAsync(ct);
        try
        {
            await _capacity.WaitAsync(ct);
            return new Lease(_capacity, edit);
        }
        catch
        {
            edit?.Release();
            throw;
        }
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
