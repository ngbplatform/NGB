using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using NGB.Testing.Containers;

namespace NGB.Testing.Minio;

/// <summary>
/// Owns isolated object storage and provisions the same bucket policy as local Compose.
/// </summary>
public sealed class MinioIntegrationFixture : IAsyncDisposable
{
    private const string DefaultImage =
        "ghcr.io/coollabsio/minio:RELEASE.2025-10-15T17-29-55Z" +
        "@sha256:69b55a1c1c5dc285ce04db96689f5b2102317fc77a50680a1874ca6efd1c87f9";
    private readonly IContainer _container;

    public MinioIntegrationFixture(string? browserOrigin = null, bool communications = false)
    {
        var image = Environment.GetEnvironmentVariable("NGB_TEST_MINIO_IMAGE");
        if (string.IsNullOrWhiteSpace(image))
            image = DefaultImage;

        _container = new ContainerBuilder(image)
            .WithPortBinding(9000, true)
            .WithEnvironment("MINIO_ROOT_USER", "ngb-test-root")
            .WithEnvironment("MINIO_ROOT_PASSWORD", Guid.NewGuid().ToString("N"))
            .WithEnvironment("MINIO_ENDPOINT", "http://localhost:9000")
            .WithEnvironment("MINIO_BUCKET", Bucket)
            .WithEnvironment("FEATURE_COMMUNICATIONS", communications ? "true" : "false")
            .WithEnvironment("MINIO_APP_ACCESS_KEY", AccessKey)
            .WithEnvironment("MINIO_APP_SECRET_KEY", SecretKey)
            .WithEnvironment("MINIO_API_CORS_ALLOW_ORIGIN", browserOrigin ?? "http://localhost")
            .WithResourceMapping(
                FilePath.Of(Path.Combine(AppContext.BaseDirectory, "Infrastructure", "minio-init.sh")),
                FilePath.Of("/tmp/minio-init.sh"))
            .WithCommand("server", "/data")
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request
                .ForPort(9000).ForPath("/minio/health/live")))
            .Build();
    }

    public string Bucket { get; } = "attachments-tests";

    public string AccessKey { get; } = $"ngb-app-{Guid.NewGuid():N}";

    public string SecretKey { get; } = $"-{Guid.NewGuid():N}";

    public string Endpoint => $"http://{_container.Hostname}:{_container.GetMappedPublicPort(9000)}";

    public async Task InitializeAsync()
    {
        try
        {
            await using (var startupLease = await TestcontainerStartupGate.AcquireAsync())
                await _container.StartAsync();

            await ProvisionAsync();
        }
        catch
        {
            await _container.DisposeAsync();
            throw;
        }
    }

    public Task StopAsync(CancellationToken ct) => _container.StopAsync(ct);

    public Task RestartAsync(CancellationToken ct) => _container.StartAsync(ct);

    public async Task ProvisionAsync()
    {
        var result = await _container.ExecAsync(["sh", "/tmp/minio-init.sh"]);

        if (result.ExitCode != 0)
            throw new InvalidOperationException($"MinIO test bootstrap failed: {result.Stderr}");
    }

    public async Task AddLegacyStagingExpiryAsync()
    {
        const string command = """
            mc alias set retention-test "$MINIO_ENDPOINT" "$MINIO_ROOT_USER" "$MINIO_ROOT_PASSWORD" >/dev/null
            mc ilm rule import "retention-test/$MINIO_BUCKET" <<'LIFECYCLE'
            {"Rules":[{"ID":"ngb-upload-staging","Status":"Enabled","Filter":{"Prefix":"uploads/"},"Expiration":{"Days":2}}]}
            LIFECYCLE
            """;
        var result = await _container.ExecAsync(["sh", "-eu", "-c", command]);
        if (result.ExitCode != 0)
            throw new InvalidOperationException("Could not prepare the legacy MinIO lifecycle rule.");
    }

    public async Task<bool> HasLegacyStagingExpiryAsync()
    {
        var result = await _container.ExecAsync(["sh", "-c", "mc --json ilm rule ls retention-test/$MINIO_BUCKET"]);
        if (result.ExitCode != 0 && !result.Stdout.Contains("NoSuchLifecycleConfiguration", StringComparison.Ordinal))
            throw new InvalidOperationException("Could not inspect the MinIO lifecycle configuration.");

        return result.Stdout.Contains("ngb-upload-staging", StringComparison.Ordinal);
    }

    public ValueTask DisposeAsync() => _container.DisposeAsync();
}
