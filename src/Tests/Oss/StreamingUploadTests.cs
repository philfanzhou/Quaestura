using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Quaestura.Common.Oss;
using Xunit;

namespace Quaestura.Tests.Oss;

public sealed class StreamingUploadTests
{
    [Theory]
    [InlineData("NoSuchBucket", 404)]
    [InlineData("AccessDenied", 403)]
    public async Task RetryRewindsOnlyAfterMissingBucket(string code, int status)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        var keys = new ConcurrentQueue<string>();
        using var received = new MemoryStream();
        app.Run(async context =>
        {
            if (HttpMethods.IsGet(context.Request.Method))
                await context.Response.WriteAsync("<LocationConstraint>us-east-1</LocationConstraint>");
            if (!HttpMethods.IsPut(context.Request.Method)) return;
            keys.Enqueue(context.Request.Path.Value!);
            if (keys.Count == 1)
            {
                await context.Request.Body.CopyToAsync(Stream.Null);
                context.Response.StatusCode = status;
                context.Response.ContentType = "application/xml";
                await context.Response.WriteAsync($"<Error><Code>{code}</Code></Error>");
            }
            else
            {
                await context.Request.Body.CopyToAsync(received);
            }
        });
        await app.StartAsync();
        using var store = new S3OssService(new OssOptions
        {
            InternalEndpoint = new Uri(app.Urls.Single()).Authority,
            AccessKey = Guid.NewGuid().ToString("N"),
            SecretKey = Guid.NewGuid().ToString("N"),
            BucketName = "fixture"
        });
        byte[] data = [1, 2, 3, 4];
        using var source = new MemoryStream(data);
        var upload = store.UploadManyAsync([(source, QuestionUploadKey.NewFileName(".png"), "image/png")],
            OssBucket.Questions);
        if (status == 403)
        {
            await Assert.ThrowsAsync<Amazon.S3.AmazonS3Exception>(() => upload);
            Assert.Single(keys);
        }
        else
        {
            var key = Assert.Single(await upload);
            Assert.Equal(2, keys.Count);
            Assert.All(keys, path => Assert.Equal("/fixture/" + key, path));
            Assert.Equal(data, received.ToArray());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedBatchOnlyCompensatesNewExclusiveKeys(bool fixedFolder)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        string? payloadHash = null;
        var calls = new ConcurrentQueue<(string Method, string Key)>();
        using var received = new MemoryStream();
        app.Run(async context =>
        {
            var request = context.Request;
            calls.Enqueue((request.Method, request.Path.Value!));
            if (HttpMethods.IsPut(request.Method))
            {
                payloadHash = request.Headers["x-amz-content-sha256"];
                await request.Body.CopyToAsync(received);
            }
            if (HttpMethods.IsGet(request.Method))
                await context.Response.WriteAsync("<LocationConstraint>us-east-1</LocationConstraint>");
            if (HttpMethods.IsDelete(request.Method))
                context.Response.StatusCode = StatusCodes.Status204NoContent;
        });
        await app.StartAsync();
        using var store = new S3OssService(new OssOptions
        {
            InternalEndpoint = new Uri(app.Urls.Single()).Authority,
            AccessKey = Guid.NewGuid().ToString("N"),
            SecretKey = Guid.NewGuid().ToString("N"),
            BucketName = "fixture"
        });
        var data = new byte[1024 * 1024 + 13];
        new Random(1).NextBytes(data);
        using var source = new MemoryStream(data, writable: false);
        IEnumerable<(Stream, string, string)> Files()
        {
            yield return (source, QuestionUploadKey.NewFileName(".png"), "image/png");
            throw new IOException("Second file failed");
        }

        await Assert.ThrowsAsync<IOException>(() =>
            store.UploadManyAsync(Files(), OssBucket.Questions, fixedFolder ? "shared" : null));
        Assert.True(source.CanRead);
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(data)), payloadHash);
        Assert.True(data.AsSpan().SequenceEqual(received.ToArray()));
        Assert.Equal("PUT", calls.First().Method);
        var key = Assert.Single(calls, c => c.Method == "PUT").Key;
        var deletes = calls.Where(c => c.Method == "DELETE").ToArray();
        if (fixedFolder) Assert.Empty(deletes);
        else Assert.Equal(key, Assert.Single(deletes).Key);
    }
}
