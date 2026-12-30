using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using NGB.Communications.Messages;
using NGB.Communications.Storage;
using NGB.Testing.Minio;
using NGB.Tools.Exceptions;
using Xunit;

namespace NGB.Attachments.MinIO.IntegrationTests;

public sealed class MinioStorageTests : IAsyncLifetime
{
    private readonly MinioIntegrationFixture _fixture = new(communications: true);
    private ServiceProvider? _provider;
    private IAttachmentObjectStorage _storage = null!;

    public async Task InitializeAsync()
    {
        await _fixture.InitializeAsync();

        var services = new ServiceCollection();
        void Configure(MinioAttachmentOptions options)
        {
            options.InternalEndpoint = _fixture.Endpoint;
            options.PublicEndpoint = _fixture.Endpoint;
            options.AccessKey = _fixture.AccessKey;
            options.SecretKey = _fixture.SecretKey;
            options.Bucket = _fixture.Bucket;
            options.AllowInsecureHttp = true;
        }

        services.AddNgbMinioAttachments(Configure);
        services.AddNgbMinioCommunications(Configure, "ngb-communications");

        _provider = services.BuildServiceProvider();
        _storage = _provider.GetRequiredService<IAttachmentObjectStorage>();
    }

    [Fact]
    public async Task Presigned_upload_seals_private_bytes_and_application_cannot_delete_them()
    {
        using var http = new HttpClient();
        Assert.Null(await _storage.GetObjectInfoAsync("uploads/missing", default));

        var upload = await _storage.CreateUploadTargetAsync(
            "uploads/test", "text/plain", TimeSpan.FromMinutes(10), default);
        Assert.StartsWith(_fixture.Endpoint, upload.Url);

        using var put = new HttpRequestMessage(HttpMethod.Put, upload.Url)
        {
            Content = new StringContent("abc", Encoding.UTF8, "text/plain")
        };
        put.Content.Headers.ContentType = new MediaTypeHeaderValue("text/plain");

        using var uploaded = await http.SendAsync(put);
        uploaded.EnsureSuccessStatusCode();

        var info = await _storage.GetObjectInfoAsync("uploads/test", default);
        Assert.NotNull(info);
        Assert.Equal(3, info.SizeBytes);
        Assert.Equal("text/plain", info.ContentType);

        await _storage.SealUploadAsync("uploads/test", "attachments/test", info.ETag, default);

        // A still-valid signed PUT must not mutate the sealed resource.
        using var replay = await http.PutAsync(upload.Url, new StringContent("replaced"));
        replay.EnsureSuccessStatusCode();

        var reader = _provider!.GetRequiredService<ISealedAttachmentReader>();
        await using (var sealedFile = await reader.OpenReadAsync("attachments/test", 3, default))
        {
            using var text = new StreamReader(sealedFile);
            Assert.Equal("abc", await text.ReadToEndAsync());
        }

        // Bootstrap removes the old expiry rule while retaining both stored objects.
        await _fixture.AddLegacyStagingExpiryAsync();
        Assert.True(await _fixture.HasLegacyStagingExpiryAsync());
        await _fixture.ProvisionAsync();
        Assert.False(await _fixture.HasLegacyStagingExpiryAsync());

        var download = await _storage.CreateDownloadTargetAsync(
            "attachments/test", "résumé.txt", TimeSpan.FromMinutes(3), default);
        using var downloaded = await http.GetAsync(download);
        downloaded.EnsureSuccessStatusCode();
        Assert.Equal("abc", await downloaded.Content.ReadAsStringAsync());
        Assert.Equal("attachment", downloaded.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("résumé.txt", downloaded.Content.Headers.ContentDisposition?.FileNameStar);
        Assert.Equal("application/octet-stream", downloaded.Content.Headers.ContentType?.MediaType);

        using var anonymous = await http.GetAsync($"{_fixture.Endpoint}/{_fixture.Bucket}/attachments/test");
        Assert.Equal(HttpStatusCode.Forbidden, anonymous.StatusCode);

        await Assert.ThrowsAsync<AttachmentStorageUnavailableException>(() =>
            _storage.DeleteObjectAsync("attachments/test", default));
        await Assert.ThrowsAsync<AttachmentStorageUnavailableException>(() =>
            _storage.DeleteObjectAsync("uploads/test", default));
        Assert.NotNull(await _storage.GetObjectInfoAsync("attachments/test", default));
        Assert.NotNull(await _storage.GetObjectInfoAsync("uploads/test", default));

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _storage.GetObjectInfoAsync("anything", cancellation.Token));
    }

    [Fact]
    public async Task Private_snapshots_use_bounded_streams_and_independent_deletion_rights()
    {
        const string key = "snapshots/test";
        var storage = _provider!.GetRequiredService<ICommunicationSnapshotStorage>();
        var bytes = new byte[15 * 1024 * 1024];
        new Random(370).NextBytes(bytes);
        await using var source = new MemoryStream(bytes, writable: false);
        await storage.WriteAsync(key, source, bytes.Length, default);
        using var http = new HttpClient();
        using var anonymous = await http.GetAsync($"{_fixture.Endpoint}/ngb-communications/{key}");
        Assert.Equal(HttpStatusCode.Forbidden, anonymous.StatusCode);

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => VerifyReadAsync()));

        foreach (var length in new[] { -1L, CommunicationMessageLimits.MaxAttachmentBytes + 1 })
        {
            var error = await Assert.ThrowsAsync<NgbArgumentOutOfRangeException>(() =>
                storage.OpenReadAsync(key, length, default));
            Assert.Equal("length", error.ParamName);
            Assert.Equal(length, error.ActualValue);
        }

        foreach (var length in new[] { bytes.Length - 1, bytes.Length + 1 })
        {
            var error = await Assert.ThrowsAsync<InvalidCommunicationSnapshotException>(() =>
                storage.OpenReadAsync(key, length, default));
            Assert.Equal(InvalidCommunicationSnapshotException.Code, error.ErrorCode);
            Assert.DoesNotContain(key, error.ToString());
        }

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            storage.OpenReadAsync(key, bytes.Length, cancellation.Token));

        await storage.DeleteAsync(key, default);
        await storage.DeleteAsync(key, default);

        var missing = await Assert.ThrowsAsync<CommunicationSnapshotNotFoundException>(() =>
            storage.OpenReadAsync(key, bytes.Length, default));
        Assert.Equal(CommunicationSnapshotNotFoundException.Code, missing.ErrorCode);
        Assert.DoesNotContain(key, missing.ToString());

        async Task VerifyReadAsync()
        {
            string path;
            await using (var file = await storage.OpenReadAsync(key, bytes.Length, default))
            {
                path = Assert.IsType<FileStream>(file).Name;
                Assert.Equal(0, file.Position);
                Assert.Equal(bytes.Length, file.Length);
                var buffer = new byte[64 * 1024];
                for (var offset = 0; offset < bytes.Length; offset += buffer.Length)
                {
                    await file.ReadExactlyAsync(buffer);
                    Assert.True(buffer.AsSpan().SequenceEqual(bytes.AsSpan(offset, buffer.Length)));
                }
            }

            Assert.False(File.Exists(path));
        }
    }

    public async Task DisposeAsync()
    {
        if (_provider is not null)
            await _provider.DisposeAsync();

        await _fixture.DisposeAsync();
    }
}
