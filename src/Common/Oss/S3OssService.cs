using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Minio;
using Minio.DataModel.Args;

namespace Quaestura.Common.Oss;

public enum OssBucket
{
    Uploads,      // uploads/
    Mistakes,     // mistakes/
    Questions,    // questions/
    Documents,    // documents/
}

public interface IOssService
{
    Task<List<string>> UploadManyAsync(IEnumerable<(Stream stream, string fileName, string contentType)> files, OssBucket bucket = OssBucket.Uploads, string? folder = null);
    Task<int> DeleteManyAsync(IEnumerable<string> objectPaths);
    Task<List<string>> GetPresignedUrlsAsync(IEnumerable<string> objectPaths, int expirySeconds = 3600);
    Task<bool> CheckConnectivityAsync();
}

public class S3OssService : IOssService
{
    private readonly IMinioClient _internalClient;
    private readonly IMinioClient _presignClient;
    private readonly string _bucketName;
    private readonly PathPrefixValidator? _prefixValidator;
    private readonly Uri? _publicBaseUri;

    public S3OssService(OssOptions options, string[]? allowedPrefixes = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        _bucketName = options.BucketName;
        _prefixValidator = allowedPrefixes != null ? new PathPrefixValidator(allowedPrefixes) : null;
        _internalClient = BuildClient(
            options.InternalEndpoint,
            options.AccessKey,
            options.SecretKey,
            options.InternalSecure);

        _publicBaseUri = ParsePublicBaseUri(options.PublicBaseUrl);
        _presignClient = _publicBaseUri == null
            ? _internalClient
            : BuildClient(
                _publicBaseUri.Authority,
                options.AccessKey,
                options.SecretKey,
                string.Equals(_publicBaseUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase));
    }

    private static IMinioClient BuildClient(string endpoint, string accessKey, string secretKey, bool secure)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            throw new ArgumentException("The S3 endpoint is required.", nameof(endpoint));
        }

        return new MinioClient()
            .WithEndpoint(endpoint)
            .WithCredentials(accessKey, secretKey)
            .WithSSL(secure)
            .Build();
    }

    public async Task<List<string>> UploadManyAsync(IEnumerable<(Stream stream, string fileName, string contentType)> files, OssBucket bucket = OssBucket.Uploads, string? folder = null)
    {
        await EnsureBucketExistsAsync();

        var paths = new List<string>();
        var index = 0;

        foreach (var (stream, fileName, contentType) in files)
        {
            var objectPath = ObjectPath.Create($"{index}_{fileName}", bucket, folder);
            _prefixValidator?.ValidateWritePath(objectPath);

            var putObjectArgs = new PutObjectArgs()
                .WithBucket(_bucketName)
                .WithObject(objectPath)
                .WithStreamData(stream)
                .WithObjectSize(stream.Length)
                .WithContentType(contentType);

            await _internalClient.PutObjectAsync(putObjectArgs);
            paths.Add(objectPath);
            index++;
        }

        return paths;
    }

    public async Task<bool> DeleteAsync(string objectPath)
    {
        try
        {
            _prefixValidator?.ValidateWritePath(objectPath);

            // If this is not a thumbnail path, delete the associated thumbnails first
            if (!ThumbnailHelper.IsThumbnailPath(objectPath))
            {
                var thumbnailPaths = ThumbnailHelper.GetAllThumbnailPaths(objectPath);
                foreach (var thumbPath in thumbnailPaths)
                {
                    try
                    {
                        var removeThumbArgs = new RemoveObjectArgs()
                            .WithBucket(_bucketName)
                            .WithObject(thumbPath);
                        await _internalClient.RemoveObjectAsync(removeThumbArgs);
                    }
                    catch
                    {
                        // Ignore missing thumbnails
                    }
                }
            }

            var removeObjectArgs = new RemoveObjectArgs()
                .WithBucket(_bucketName)
                .WithObject(objectPath);

            await _internalClient.RemoveObjectAsync(removeObjectArgs);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<int> DeleteManyAsync(IEnumerable<string> objectPaths)
    {
        var count = 0;
        foreach (var path in objectPaths)
        {
            if (await DeleteAsync(path))
            {
                count++;
            }
        }
        return count;
    }

    public async Task<string> GetPresignedUrlAsync(string objectPath, int expirySeconds = 3600)
    {
        var presignedGetObjectArgs = new PresignedGetObjectArgs()
            .WithBucket(_bucketName)
            .WithObject(objectPath)
            .WithExpiry(expirySeconds);

        var url = await _presignClient.PresignedGetObjectAsync(presignedGetObjectArgs);

        if (_publicBaseUri != null && !string.IsNullOrEmpty(url))
        {
            url = PresignedUrlPathPrefixer.AddPrefix(url, _publicBaseUri);
        }

        return url;
    }

    public async Task<List<string>> GetPresignedUrlsAsync(IEnumerable<string> objectPaths, int expirySeconds = 3600)
    {
        var urls = new List<string>();
        foreach (var p in objectPaths)
        {
            urls.Add(await GetPresignedUrlAsync(p, expirySeconds));
        }
        return urls;
    }

    public async Task<bool> CheckConnectivityAsync()
    {
        try
        {
            var beArgs = new BucketExistsArgs().WithBucket(_bucketName);
            return await _internalClient.BucketExistsAsync(beArgs);
        }
        catch
        {
            return false;
        }
    }

    private async Task EnsureBucketExistsAsync()
    {
        var beArgs = new BucketExistsArgs().WithBucket(_bucketName);
        if (!await _internalClient.BucketExistsAsync(beArgs))
        {
            var mbArgs = new MakeBucketArgs().WithBucket(_bucketName);
            await _internalClient.MakeBucketAsync(mbArgs);
        }
    }

    private static Uri? ParsePublicBaseUri(string? publicBaseUrl)
    {
        if (string.IsNullOrWhiteSpace(publicBaseUrl))
        {
            return null;
        }

        if (!Uri.TryCreate(publicBaseUrl.TrimEnd('/'), UriKind.Absolute, out var publicBaseUri) ||
            (publicBaseUri.Scheme != Uri.UriSchemeHttp && publicBaseUri.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(publicBaseUri.Query) ||
            !string.IsNullOrEmpty(publicBaseUri.Fragment) ||
            !string.IsNullOrEmpty(publicBaseUri.UserInfo))
        {
            throw new ArgumentException(
                "Oss:PublicBaseUrl must be an absolute HTTP or HTTPS URL without query, fragment, or user information.",
                nameof(publicBaseUrl));
        }

        return publicBaseUri;
    }
}

public class OssOptions
{
    public string InternalEndpoint { get; set; } = "localhost:8333";
    public bool InternalSecure { get; set; }
    public string AccessKey { get; set; } = "seaweedfs_admin";
    public string SecretKey { get; set; } = "seaweedfs_admin";
    public string BucketName { get; set; } = "ruoyu-study";
    public string? PublicBaseUrl { get; set; }
}
