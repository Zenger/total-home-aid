using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;
using TotalHomeAid.Api.Options;

namespace TotalHomeAid.Api.Media;

public interface IMediaStorage
{
    Task PutAsync(string key, Stream content, string contentType, long length, CancellationToken ct);
    Task DeleteAsync(string key, CancellationToken ct);
    /// <summary>A short-lived URL the app can download the object from without signing in.</summary>
    Task<string> GetDownloadUrlAsync(string key, CancellationToken ct);
    Task EnsureBucketAsync(CancellationToken ct);
}

/// <summary>S3 storage. Works with AWS and S3-compatible servers (SeaweedFS locally).</summary>
public sealed class S3MediaStorage : IMediaStorage, IDisposable
{
    private readonly IAmazonS3 _client;
    private readonly IAmazonS3 _presignClient;
    private readonly StorageOptions _options;

    public S3MediaStorage(IOptions<StorageOptions> options)
    {
        _options = options.Value;
        var s3 = _options.S3;
        _client = CreateClient(s3, s3.ServiceUrl);
        _presignClient = string.IsNullOrWhiteSpace(s3.PublicServiceUrl) ? _client : CreateClient(s3, s3.PublicServiceUrl);
    }

    private static AmazonS3Client CreateClient(S3StorageOptions s3, string? serviceUrl)
    {
        var config = new AmazonS3Config
        {
            ForcePathStyle = s3.ForcePathStyle,
            // S3-compatible servers don't all support the newer default checksums.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
        };
        if (string.IsNullOrWhiteSpace(serviceUrl))
        {
            config.RegionEndpoint = RegionEndpoint.GetBySystemName(s3.Region);
        }
        else
        {
            config.ServiceURL = serviceUrl;
            config.AuthenticationRegion = s3.Region;
        }

        return string.IsNullOrWhiteSpace(s3.AccessKey)
            ? new AmazonS3Client(config) // instance role / environment credentials on AWS
            : new AmazonS3Client(new BasicAWSCredentials(s3.AccessKey, s3.SecretKey), config);
    }

    public Task PutAsync(string key, Stream content, string contentType, long length, CancellationToken ct) =>
        _client.PutObjectAsync(new PutObjectRequest
        {
            BucketName = _options.S3.Bucket,
            Key = key,
            InputStream = content,
            ContentType = contentType,
            AutoCloseStream = false,
            UseChunkEncoding = false,
            Headers = { ContentLength = length },
        }, ct);

    public Task DeleteAsync(string key, CancellationToken ct) =>
        _client.DeleteObjectAsync(_options.S3.Bucket, key, ct);

    public Task<string> GetDownloadUrlAsync(string key, CancellationToken ct) =>
        _presignClient.GetPreSignedURLAsync(new GetPreSignedUrlRequest
        {
            BucketName = _options.S3.Bucket,
            Key = key,
            Verb = HttpVerb.GET,
            Expires = DateTime.UtcNow.AddMinutes(_options.DownloadUrlMinutes),
            Protocol = (_options.S3.PublicServiceUrl ?? _options.S3.ServiceUrl ?? "https:").StartsWith("http:", StringComparison.OrdinalIgnoreCase)
                ? Protocol.HTTP : Protocol.HTTPS,
        });

    public async Task EnsureBucketAsync(CancellationToken ct)
    {
        var buckets = await _client.ListBucketsAsync(ct);
        if (buckets.Buckets?.Any(b => b.BucketName == _options.S3.Bucket) == true) return;
        await _client.PutBucketAsync(_options.S3.Bucket, ct);
    }

    public void Dispose()
    {
        if (!ReferenceEquals(_presignClient, _client)) _presignClient.Dispose();
        _client.Dispose();
    }
}
