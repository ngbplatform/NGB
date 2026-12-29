using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using NGB.BackgroundJobs.Communications;
using NGB.Communications.Providers;
using NGB.PropertyManagement;
using NGB.PropertyManagement.Api.IntegrationTests.Communications;
using NGB.PropertyManagement.Api.IntegrationTests.Infrastructure;
using NGB.Testing.Minio;

namespace NGB.Performance.Communications;

internal sealed class MixedRun(
    string directory,
    string workspace,
    string profile,
    PmIntegrationFixture fixture,
    PmApiFactory factory,
    MinioIntegrationFixture storage)
{
    public async Task ExecuteAsync(CommunicationProvider provider, Guid lease, CancellationToken ct)
    {
        var postingLease = await CommunicationLeaseSeed.SeedLeaseAsync(factory, "102");
        Task PostAsync() => CommunicationLeaseSeed.PostChargeAsync(factory, postingLease);

        var crmDll = Path.Combine(workspace, "communications/CrmHost/bin/Release/net10.0/NGB.Performance.CrmHost.dll");
        using var crm = Process.Start(new ProcessStartInfo("dotnet")
        {
            ArgumentList = { crmDll, directory },
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false
        })!;
        try
        {
            await Timings.RunControlAsync(directory, "pm-charge", PostAsync);
            using var startup = CancellationTokenSource.CreateLinkedTokenSource(ct);
            startup.CancelAfter(TimeSpan.FromMinutes(3));
            while (true)
            {
                var line = await crm.StandardOutput.ReadLineAsync(startup.Token);
                if (line == "CRM_READY")
                    break;

                if (line is null)
                    throw new InvalidOperationException("CRM control failed.");
            }

            var logs = crm.StandardOutput.ReadToEndAsync(ct);
            var workers = profile == "load" ? 1 : 2;
            await using var run = new DeliveryRun(directory, fixture, provider, storage, workers);
            await Recovery.SeedCleanupAsync(run.Services, lease, ct);
            await run.StartAsync(ct);
            await crm.StandardInput.WriteLineAsync("start");
            using var k6 = StartK6(lease);
            try
            {
                await ExerciseAsync(k6, crm, run, PostAsync, ct);
                await crm.StandardInput.WriteLineAsync("stop");
                await crm.WaitForExitAsync(ct);
                Console.Write(await logs);
                using var report = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "k6.json"), ct));
                var metrics = report.RootElement.GetProperty("metrics");
                int Count(string name) => metrics.GetProperty(name).GetProperty("values").GetProperty("count").GetInt32();
                if (Count("communications_queued") != Count("iterations"))
                    throw new InvalidOperationException("Some iterations did not complete the send.");

                await run.VerifyAsync(Count("communications_queued"), Count("communications_statements"), null, ct);
                if (k6.ExitCode != 0 || crm.ExitCode != 0)
                    throw new InvalidOperationException($"k6 exited with {k6.ExitCode}, CRM with {crm.ExitCode}.");
            }
            finally
            {
                if (!k6.HasExited)
                    k6.Kill(entireProcessTree: true);
            }
        }
        finally
        {
            if (!crm.HasExited)
            {
                crm.StandardInput.Close();
                if (!crm.WaitForExit(15000))
                    crm.Kill(entireProcessTree: true);
            }
        }
    }

    private Process StartK6(Guid lease)
    {
        var server = factory.Services.GetRequiredService<IServer>();
        var endpoint = new Uri(server.Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        if (!endpoint.IsLoopback || !new Uri(fixture.Keycloak.Issuer).IsLoopback
            || !PmKeycloakTestClients.TryGetClientSecret(PmKeycloakTestClients.Tester, out var secret))
            throw new InvalidOperationException("An isolated PM fixture is required.");

        var start = new ProcessStartInfo("k6")
        {
            UseShellExecute = false,
            ArgumentList =
            {
                "run", "--quiet", "--no-usage-report",
                Path.Combine(workspace, "ngb-property-management-perf/src/tests/communications-mixed.ts")
            }
        };
        var env = start.Environment;
        env.Clear();
        env["PATH"] = Environment.GetEnvironmentVariable("PATH");
        env["HOME"] = directory;
        env["NGB_API_BASE_URL"] = env["NGB_BASE_URL"] = $"http://127.0.0.1:{endpoint.Port}";
        env["NGB_K6_SUMMARY_EXPORT"] = Path.Combine(directory, "k6.json");
        env["NGB_K6_INSECURE_SKIP_TLS_VERIFY"] = "false";
        env["NGB_VERTICAL"] = "property-management";
        env["NGB_PERF_ENABLE_WRITES"] = "true";
        env["NGB_COMMUNICATIONS_PROFILE"] = profile;
        env["NGB_COMMUNICATIONS_LEASE"] = lease.ToString();
        env["NGB_COMMUNICATIONS_TYPE"] = PropertyManagementCodes.Lease;
        env["KEYCLOAK_TOKEN_URL"] = fixture.Keycloak.Issuer + "/protocol/openid-connect/token";
        env["KEYCLOAK_TESTER_CLIENT_ID"] = PmKeycloakTestClients.Tester;
        env["KEYCLOAK_TESTER_CLIENT_SECRET"] = secret;
        env["NGB_TEST_USERNAME"] = fixture.Keycloak.DefaultUser.Username;
        env["NGB_TEST_PASSWORD"] = fixture.Keycloak.DefaultUser.Password;
        return Process.Start(start)!;
    }

    private async Task ExerciseAsync(Process k6, Process crm, DeliveryRun run, Func<Task> post, CancellationToken ct)
    {
        var recovery = new Recovery(directory, run.Services);
        var timer = Stopwatch.StartNew();
        var posting = new Timings();
        var maintenance = new Timings();
        var nextCleanup = TimeSpan.FromSeconds(10);
        var faults = profile is "stress" or "soak";
        var smtpFailures = 0;
        var duringOutage = false;
        var wasDisconnected = false;
        var end = k6.WaitForExitAsync(ct);
        while (!end.IsCompleted)
        {
            ct.ThrowIfCancellationRequested();
            if (crm.HasExited)
                throw new InvalidOperationException("Concurrent CRM workload stopped.");

            var seconds = timer.Elapsed.TotalSeconds;
            var offline = faults && seconds is >= 90 and < 165;
            var disconnected = faults && seconds is >= 300 and < 330;
            if (offline != duringOutage)
            {
                if (offline)
                    smtpFailures = -run.Smtp.Connections;
                else
                {
                    smtpFailures += run.Smtp.Connections;
                    recovery.Begin("smtp");
                }

                run.Smtp.Offline = duringOutage = offline;
            }

            if (disconnected != wasDisconnected)
            {
                if (disconnected)
                    run.Relay.Disconnect();
                else
                {
                    run.Relay.Connect(storage);
                    recovery.Begin("minio");
                }

                wasDisconnected = disconnected;
            }

            var phase = offline ? "smtp-down" : disconnected ? "minio-down" : "mixed";
            await run.SampleAsync(phase, ct);
            await recovery.CheckAsync(ct);
            await posting.MeasureAsync(post);
            if (timer.Elapsed >= nextCleanup)
            {
                var cleanup = run.Services.GetRequiredService<CommunicationMaintenance>();
                await maintenance.MeasureAsync(() => cleanup.RunAsync(ct));
                nextCleanup = timer.Elapsed.Add(TimeSpan.FromMinutes(1));
            }

            await Task.WhenAny(end, Task.Delay(1000, ct));
        }

        await end;
        var minioFailures = run.Relay.RejectedConnections;
        maintenance.Save(directory, "cleanup");
        var p95 = posting.Save(directory, "pm-charge-mixed");
        Console.WriteLine($"SMTP connections during outage {smtpFailures}, MinIO rejects {minioFailures}");
        if (faults)
            recovery.Verify();

        if (run.CleanupCount != Recovery.CleanupFiles)
            throw new InvalidOperationException("Expired preview files were not removed exactly once.");

        if (p95 > 1500 || (faults && (smtpFailures is < 1 or > 20 || minioFailures == 0)))
            throw new InvalidOperationException("Unexpected posting latency or outage behavior.");
    }
}
