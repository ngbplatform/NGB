using System.Buffers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Minio;
using Minio.DataModel.Args;
using Minio.Exceptions;
using NGB.Communications.Messages;
using NGB.Communications.Storage;
using NGB.Tools.Exceptions;

namespace NGB.Attachments.MinIO;

public static class MinioCommunicationExtensions
{
    public const string BucketKey = "Communications:Bucket";
    public const string DefaultBucket = "ngb-communications";

    public static IServiceCollection AddNgbMinioCommunications(this IServiceCollection services,
        Action<MinioAttachmentOptions> configure,
        string bucket)
    {
        var options = new MinioAttachmentOptions();
        configure(options);
        if (string.IsNullOrWhiteSpace(options.InternalEndpoint))
            return services;

        options.PublicEndpoint = options.InternalEndpoint;
        var attachments = options.Bucket;
        options.Bucket = bucket;
        if (!options.IsValid() || bucket == attachments)
            throw new NgbConfigurationViolationException("Invalid private communication storage configuration.");

        services.TryAddSingleton(_ => new MinioCommunicationStorage(options, attachments));
        services.TryAddSingleton<ICommunicationSnapshotStorage>(sp => sp.GetRequiredService<MinioCommunicationStorage>());
        services.TryAddSingleton<ISealedAttachmentReader>(sp => sp.GetRequiredService<MinioCommunicationStorage>());

        return services;
    }
}

internal sealed class MinioCommunicationStorage(MinioAttachmentOptions options, string attachments)
    : ICommunicationSnapshotStorage, ISealedAttachmentReader, IDisposable
{
    private const int CopyBufferSize = 64 * 1024;

    private readonly IMinioClient _client = MinioAttachmentObjectStorage.CreateClient(options.InternalEndpoint, options);
    private bool _disposed;

    public async Task WriteAsync(string key, Stream source, long length, CancellationToken ct)
    {
        try
        {
            await _client.PutObjectAsync(new PutObjectArgs()
                .WithBucket(options.Bucket)
                .WithObject(key)
                .WithStreamData(source)
                .WithObjectSize(length)
                .WithContentType("application/octet-stream"), ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            throw new AttachmentStorageUnavailableException();
        }
    }

    public Task<Stream> OpenReadAsync(string key, long length, CancellationToken ct)
        => ReadAsync(options.Bucket, key, length, ct);

    Task<Stream> ISealedAttachmentReader.OpenReadAsync(string storageKey, long length, CancellationToken ct)
        => ReadAsync(attachments, storageKey, length, ct);

    private async Task<Stream> ReadAsync(string bucket, string key, long length, CancellationToken ct)
    {
        if (length is < 0 or > CommunicationMessageLimits.MaxAttachmentBytes)
        {
            throw new NgbArgumentOutOfRangeException(
                nameof(length),
                length,
                $"Expected a length between 0 and {CommunicationMessageLimits.MaxAttachmentBytes} bytes.");
        }

        ct.ThrowIfCancellationRequested();

        var fileOptions = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
            Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose | FileOptions.SequentialScan
        };

        if (!OperatingSystem.IsWindows())
            fileOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        FileStream? file = null;
        try
        {
            file = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), fileOptions);
            var received = false;
            await _client.GetObjectAsync(new GetObjectArgs()
                .WithBucket(bucket)
                .WithObject(key)
                .WithCallbackStream(async (source, token) =>
                {
                    var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
                    try
                    {
                        var remaining = length;
                        while (remaining > 0)
                        {
                            var chunk = buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length));
                            await source.ReadExactlyAsync(chunk, token);
                            await file.WriteAsync(chunk, token);
                            remaining -= chunk.Length;
                        }

                        if (await source.ReadAsync(buffer.AsMemory(0, 1), token) != 0)
                            throw new InvalidCommunicationSnapshotException();

                        file.Position = 0;
                        received = true;
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
                    }
                }), ct);

            if (!received)
                throw new AttachmentStorageUnavailableException();

            return file;
        }
        catch (Exception error)
        {
            if (file is not null)
                await file.DisposeAsync();

            ct.ThrowIfCancellationRequested();

            if (error is InvalidCommunicationSnapshotException or AttachmentStorageUnavailableException)
                throw;

            if (error is ObjectNotFoundException)
                throw new CommunicationSnapshotNotFoundException();

            if (error is InvalidDataException or EndOfStreamException)
                throw new InvalidCommunicationSnapshotException();

            throw new AttachmentStorageUnavailableException();
        }
    }

    public async Task DeleteAsync(string key, CancellationToken ct)
    {
        try
        {
            await _client.RemoveObjectAsync(new RemoveObjectArgs().WithBucket(options.Bucket).WithObject(key), ct);
        }
        catch (ObjectNotFoundException)
        {
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            throw new AttachmentStorageUnavailableException();
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _client.Dispose();
    }
}
