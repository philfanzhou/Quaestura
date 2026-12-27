using System;
using System.Threading;
using System.Threading.Tasks;
using Quaestura.Service.Endpoints;
using Xunit;

namespace Quaestura.Tests.Services;

public sealed class PictureUploadLimiterTests
{
    [Fact]
    public async Task TwoWritersCanOverlapWithoutOccupyingTheLastSlot()
    {
        var limiter = new PictureUploadLimiter(6);
        Assert.True(limiter.OverlapReplacements);
        var id = Guid.NewGuid();
        using var first = await limiter.EnterAsync(id, default);
        using var second = await limiter.EnterAsync(id, default).WaitAsync(TimeSpan.FromSeconds(3));
        var waiting = limiter.EnterAsync(id, default);
        Assert.False(waiting.IsCompleted);
        using var create = await limiter.EnterAsync(null, default).WaitAsync(TimeSpan.FromSeconds(3));
        first.Dispose();
        using var third = await waiting.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(new PictureUploadLimiter(4).OverlapReplacements);
    }

    [Fact]
    public async Task SameQuestionWaitsOutsideCapacityAndCancellationReleasesStripe()
    {
        var limiter = new PictureUploadLimiter(4);
        var id = Guid.NewGuid();
        using var first = await limiter.EnterAsync(id, default);
        using var cancel = new CancellationTokenSource();
        var waiting = limiter.EnterAsync(id, cancel.Token);
        Assert.False(waiting.IsCompleted);
        using var other = await limiter.EnterAsync(null, default).WaitAsync(TimeSpan.FromSeconds(3));
        var third = limiter.EnterAsync(null, cancel.Token);
        Assert.False(third.IsCompleted);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => third);
        first.Dispose();
        first.Dispose();
        using var retry = await limiter.EnterAsync(id, default).WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task CancellationWhileWaitingForCapacityDoesNotBlockNextEdit()
    {
        var limiter = new PictureUploadLimiter(1);
        using var first = await limiter.EnterAsync(null, default);
        var id = Guid.NewGuid();
        using var cancel = new CancellationTokenSource();
        var waiting = limiter.EnterAsync(id, cancel.Token);
        Assert.False(waiting.IsCompleted);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        first.Dispose();
        using var retry = await limiter.EnterAsync(id, default).WaitAsync(TimeSpan.FromSeconds(3));
    }
}
