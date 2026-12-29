using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NGB.OpenTelemetry.Http;
using NGB.Tools.Diagnostics;
using NGB.Tools.Exceptions;
using Xunit;

namespace NGB.OpenTelemetry.Tests;

public sealed class HttpPayloadTests
{
    [Theory]
    [InlineData("/integrations/assistant", true)]
    [InlineData("/base/Integrations/%61ssistant/", true)]
    [InlineData("/base/integrations/assistant/sse", true)]
    [InlineData("/integrations/assistant-report", false)]
    [InlineData("/other-integrations/assistant", false)]
    public void Custom_mcp_routes_match_whole_segments_only(string path, bool expected)
        => HttpPayload.IsPrivatePath(path, null, "/integrations/assistant").Should().Be(expected);

    [Theory]
    [InlineData("0")]
    [InlineData("65537")]
    [InlineData("8kb")]
    public void Invalid_capture_limit_is_rejected_only_when_needed(string value)
    {
        var settings = Settings();
        settings["Observability:Http:MaxRequestBodyBytes"] = value;
        ObservabilityOptions.Read(settings, "test")!.RequestBodyBytes.Should().Be(0);
        settings["Observability:Http:CaptureRequestBody"] = "true";
        var read = () => ObservabilityOptions.Read(settings, "test");
        read.Should().Throw<NgbConfigurationViolationException>().WithMessage("*Http:MaxRequestBodyBytes*");

        settings["Observability:Tracing:Enabled"] = "false";
        read()!.RequestBodyBytes.Should().Be(0);
    }

    [Fact]
    public void Explicit_switches_override_environment_defaults_independently()
    {
        var settings = Settings();
        settings["Observability:Http:CaptureQueryString"] = "true";
        settings["Observability:Http:CaptureRequestBody"] = "false";
        var options = ObservabilityOptions.Read(settings, "test", true)!;
        options.CaptureQueryString.Should().BeTrue();
        options.RequestBodyBytes.Should().Be(0);

        settings["Observability:Http:CaptureQueryString"] = "false";
        settings["Observability:Http:CaptureRequestBody"] = "true";
        settings["Observability:Http:MaxRequestBodyBytes"] = "65536";
        options = ObservabilityOptions.Read(settings, "test")!;
        options.CaptureQueryString.Should().BeFalse();
        options.RequestBodyBytes.Should().Be(65536);
    }

    [Theory]
    [InlineData("?")]
    [InlineData("?opaque")]
    [InlineData("?foo=ok&=private")]
    public void Ambiguous_queries_are_omitted(string query)
    {
        HttpPayload.Query(query).Should().BeNull();
    }

    [Fact]
    public void Query_preserves_order_and_encoding_and_redacts_decoded_names_and_values()
    {
        HttpPayload.Query("?a=first%20item&a=2&Api%5FKey=private&code=private&k=Bearer+private&x=Basic+private")
            .Should().Be("a=first%20item&a=2&Api%5FKey=[REDACTED]&code=[REDACTED]&k=[REDACTED]&x=[REDACTED]");
        HttpPayload.Query("?page=1&accessToken=" + new string('x', 4096)).Should().BeNull();
    }

    [Theory]
    [InlineData("false")]
    [InlineData("42")]
    [InlineData("\"secret\"")]
    [InlineData("{\"x\":")]
    [InlineData("{\"x\":\"\\uD800\"}")]
    public void Invalid_or_unstructured_json_is_not_exported(string json)
    {
        HttpPayload.Json(Encoding.UTF8.GetBytes(json)).Should().BeNull();
    }

    [Fact]
    public void Secret_properties_are_redacted_in_arrays_at_any_depth()
    {
        const string json = """
            [{"name":"тест","profile":{"Client-Secret":"private","api_key":"private","cookie":"private",
              "Pa\u0073sword":"private","Authorization":"private","refresh_token":{"value":"private"},
              "pin":12,"key":"private","code":"private","cvv":"private"},"credentials":["private"]},
              "Bearer private","Basic private","eyJprivate",true,null,12]
            """;

        var projected = HttpPayload.Json(Encoding.UTF8.GetBytes(json));
        projected.Should().Contain("тест").And.Contain("[REDACTED]").And.NotContain("private");
        projected.Should().Contain("true,null,12");
    }

    [Theory]
    [InlineData("/api/%63ommunications/preview")]
    [InlineData("/proxy/api/Communications/history/search")]
    [InlineData("/api/me/delivery-preferences")]
    [InlineData("/api/attachments/upload")]
    [InlineData("/private-bucket/snapshots/test.xlsx")]
    [InlineData("/ngb-communications/key")]
    [InlineData("/api/ai-assistant/chat")]
    [InlineData("/mcp")]
    [InlineData("/HUBS/work-center")]
    [InlineData("/hubs/work-center/negotiate")]
    [InlineData("/logout-callback")]
    [InlineData("/signout-oidc")]
    [InlineData("/protocol/openid-connect/token")]
    [InlineData("/api/%61uth/reset")]
    [InlineData("/v1/CHAT/completions")]
    public void Credential_and_protocol_endpoints_do_not_capture_path_query_or_body(string path)
    {
        var context = Server(path);
        var body = context.Request.Body;
        using var span = new Activity("request");
        Enrichment().ServerRequest(span, context.Request);

        context.Request.Body.Should().BeSameAs(body);
        var data = HttpSpanDetails.From(span)!;
        data.Path.Should().BeNull();
        data.Query.Should().BeNull();
        data.Port.Should().Be(443);
    }

    [Theory]
    [InlineData("/custom/return", "/prefix/CUSTOM/return/", true)]
    [InlineData("/custom/return", "/custom/return", true)]
    [InlineData("/custom/return", "/custom/return-document", false)]
    [InlineData("/", "/", true)]
    [InlineData("/", "/prefix/", true)]
    [InlineData("/", "/documents", false)]
    public void Configured_admin_callback_is_private_even_behind_a_path_base(string callback, string path, bool isPrivate)
    {
        using var services = new ServiceCollection()
            .AddSingleton(new DiagnosticCallbackPath(callback))
            .BuildServiceProvider();
        var context = Server(path);
        context.RequestServices = services;
        context.Request.QueryString = new QueryString("?id=ordinary");
        using var span = new Activity("request");
        Enrichment().ServerRequest(span, context.Request);
        var data = HttpSpanDetails.From(span)!;
        data.Query.Should().Be(isPrivate ? null : "id=ordinary");
        data.AllowBody.Should().Be(!isPrivate);
    }

    [Theory]
    [InlineData("text/plain", 30, false)]
    [InlineData("multipart/form-data", 30, false)]
    [InlineData("application/json", 30, true)]
    [InlineData("application/json", 0, false)]
    [InlineData("application/json", 8193, false)]
    public void Server_leaves_unsupported_and_oversized_streams_untouched(string type, int length, bool compressed)
    {
        var context = Server("/test");
        context.Request.Scheme = "http";
        context.Request.ContentType = type;
        context.Request.ContentLength = length;
        if (compressed)
            context.Request.Headers.ContentEncoding = "gzip";
        var body = context.Request.Body;
        using var span = new Activity("request");
        Enrichment().ServerRequest(span, context.Request);

        context.Request.Body.Should().BeSameAs(body);
        HttpSpanDetails.From(span)!.Port.Should().Be(80);
    }

    [Theory]
    [InlineData("application/octet-stream", false, false)]
    [InlineData("multipart/form-data", false, false)]
    [InlineData("application/json", true, false)]
    [InlineData("application/json", false, true)]
    [InlineData(null, false, false)]
    public void Client_skips_binary_multipart_encoded_and_custom_streaming_content(string? type, bool encoded, bool streamed)
    {
        using var span = new Activity("request");
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://test.invalid/test");
        HttpContent content = streamed ? new StreamContent(new MemoryStream([1, 2])) : new ByteArrayContent([1, 2]);
        if (type is not null)
            content.Headers.ContentType = new MediaTypeHeaderValue(type);
        if (encoded)
            content.Headers.ContentEncoding.Add("gzip");
        request.Content = content;
        Enrichment().ClientRequest(span, request);
        request.Content.Should().BeSameAs(content);
    }

    [Fact]
    public void Route_templates_preserve_a_leading_slash_without_using_actual_path_values()
    {
        var context = Server("/api/items/17");
        context.Request.QueryString = default;
        var pattern = RoutePatternFactory.Parse("/api/items/{id}");
        context.SetEndpoint(new RouteEndpoint(_ => Task.CompletedTask, pattern, 0, null, null));
        using var activity = new Activity("request");
        Enrichment().ServerRequest(activity, context.Request);
        HttpTraceEnrichment.ServerResponse(activity, context.Response);
        activity.GetTagItem("http.route").Should().Be("/api/items/{id}");
        HttpSpanDetails.From(activity)!.Query.Should().BeNull();
    }

    [Fact]
    public void Response_callbacks_can_run_without_a_request_after_propagation_only_sampling()
    {
        using var span = new Activity("request");
        using var response = new HttpResponseMessage();
        HttpTraceEnrichment.ClientResponse(span, response);
        HttpTraceEnrichment.ServerResponse(span, new DefaultHttpContext().Response);
        HttpSpanDetails.From(span).Should().BeNull();
    }

    [Fact]
    public void Partial_oversized_and_invalid_captures_are_never_published()
    {
        var partial = new RequestBodyCapture(50, 12);
        partial.Append("{}"u8);
        partial.ReadJson().Should().BeNull();

        var large = new RequestBodyCapture(2, null);
        large.Append("{}"u8);
        large.Append(" "u8);
        large.ReadJson().Should().BeNull();

        var invalid = new RequestBodyCapture(50, null);
        invalid.Append("["u8);
        invalid.ReadJson().Should().BeNull();

        var expanded = new RequestBodyCapture(12, null);
        expanded.Append("""{"pwd":"x"}"""u8);
        expanded.ReadJson().Should().BeNull();
    }

    private static ConfigurationManager Settings()
        => new() { ["Observability:Enabled"] = "true" };

    private static HttpTraceEnrichment Enrichment()
        => new(ObservabilityOptions.Read(Settings(), "test", true)!);

    private static DefaultHttpContext Server(string path)
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("test.invalid");
        context.Request.Path = path;
        context.Request.QueryString = new QueryString("?page=1");
        context.Request.ContentType = "application/json";
        return context;
    }
}
