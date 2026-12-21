using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Amazon;
using Amazon.BedrockRuntime;
using Amazon.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using NGB.AiAssistant.Anthropic;
using NGB.AiAssistant.Bedrock;
using NGB.AiAssistant.Ollama;
using NGB.AiAssistant.OpenAI;
using Xunit;

namespace NGB.AiAssistant.Providers.Tests;

[Collection("AWS credential configuration")]
public sealed class ProviderPropagationTests
{
    [Theory]
    [InlineData(OpenAI.DependencyInjection.HttpClientName)]
    [InlineData(Anthropic.DependencyInjection.HttpClientName)]
    [InlineData(Ollama.DependencyInjection.HttpClientName)]
    public async Task ExternalClientsKeepLocalSpansWithoutForwardingContext(string name)
    {
        using var services = new ServiceCollection()
            .AddNgbOpenAiChatClient(_ => { })
            .AddNgbAnthropicChatClient(_ => { })
            .AddNgbOllamaChatClient(_ => { })
            .BuildServiceProvider();
        using var http = services.GetRequiredService<IHttpClientFactory>().CreateClient(name);

        await VerifyRequestAsync(http);
    }

    [Fact]
    public async Task BedrockTransportKeepsLocalSpansWithoutForwardingContext()
    {
        var original = AWSConfigs.AWSCredentialsGenerators;
        try
        {
            AWSConfigs.AWSCredentialsGenerators = [() => new AnonymousAWSCredentials()];
            using var services = new ServiceCollection().AddNgbBedrockChatClient(options =>
            {
                options.Model = "test-model";
                options.Region = "us-east-1";
            }).BuildServiceProvider();
            using var scope = services.CreateScope();
            var config = scope.ServiceProvider.GetRequiredService<IAmazonBedrockRuntime>().Config;
            var timed = Mock.Of<IClientConfig>(settings => settings.Timeout == TimeSpan.FromSeconds(45));
            using var bounded = config.HttpClientFactory.CreateHttpClient(timed);
            Assert.Equal(TimeSpan.FromSeconds(45), bounded.Timeout);
            using var http = config.HttpClientFactory.CreateHttpClient(Mock.Of<IClientConfig>());
            Assert.Equal(Timeout.InfiniteTimeSpan, http.Timeout);

            await VerifyRequestAsync(http);
        }
        finally
        {
            AWSConfigs.AWSCredentialsGenerators = original;
        }
    }

    private static async Task VerifyRequestAsync(HttpClient http)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ct = timeout.Token;
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        using var parent = new Activity("model-call").SetIdFormat(ActivityIdFormat.W3C).Start();
        parent.TraceStateString = "vendor=canary";
        parent.AddBaggage("private", "canary");
        Activity? client = null;
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "System.Net.Http",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => client = activity
        };
        ActivitySource.AddActivityListener(listener);

        var pending = http.GetAsync($"http://{server.LocalEndpoint}/model", ct);
        using var peer = await server.AcceptTcpClientAsync(ct);
        await using var stream = peer.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        var headers = new List<string>();
        while (await reader.ReadLineAsync(ct) is { Length: > 0 } line)
            headers.Add(line);

        await stream.WriteAsync("HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n"u8.ToArray(), ct);
        using var response = await pending;
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(parent.TraceId, client?.TraceId);
        Assert.DoesNotContain(headers, line => line.Contains("canary", StringComparison.Ordinal));
        foreach (var key in new[] { "traceparent", "tracestate", "baggage", "Correlation-Context", "Request-Id" })
            Assert.DoesNotContain(headers, line => line.StartsWith(key + ":", StringComparison.OrdinalIgnoreCase));
    }
}
