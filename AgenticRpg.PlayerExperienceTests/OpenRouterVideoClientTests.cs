using AgenticRpg.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace AgenticRpg.PlayerExperienceTests;

public class OpenRouterVideoClientTests
{
    [Fact]
    public async Task SubmitsHeyGenJobWithLegacyPortraitPollsUntilCompleteAndDownloadsMp4()
    {
        byte[] mp4 = [0, 0, 0, 24, 102, 116, 121, 112];
        using var handler = new ScriptedHandler(
            async (request, token) =>
            {
                AssertRequest(request, HttpMethod.Post, "/api/v1/videos", "application/json");
                using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                var body = json.RootElement;
                Assert.Equal("heygen/heygen-video-1", body.GetProperty("model").GetString());
                Assert.Equal("A wizard enters the town square.", body.GetProperty("prompt").GetString());
                Assert.Equal(10, body.GetProperty("duration").GetInt32());
                Assert.False(body.TryGetProperty("generate_audio", out _));
                var reference = Assert.Single(body.GetProperty("input_references").EnumerateArray());
                Assert.Equal("image_url", reference.GetProperty("type").GetString());
                Assert.Equal(PortraitImageReferenceTests.LegacyJpegReference, reference.GetProperty("image_url").GetProperty("url").GetString());
                Assert.False(body.TryGetProperty("seed", out _));
                return Json(HttpStatusCode.Accepted, """{"id":"job-one","status":"pending","polling_url":"/api/v1/videos/job-one"}""");
            },
            (request, _) =>
            {
                AssertRequest(request, HttpMethod.Get, "/api/v1/videos/job-one", "application/json");
                return Task.FromResult(Json(HttpStatusCode.OK, """{"id":"job-one","status":"in_progress"}"""));
            },
            (request, _) =>
            {
                AssertRequest(request, HttpMethod.Get, "/api/v1/videos/job-one", "application/json");
                return Task.FromResult(Json(HttpStatusCode.OK, """
                    {"id":"job-one","status":"completed","unsigned_urls":["https://gateway.example/api/v1/videos/job-one/content?index=0"]}
                    """));
            },
            (request, _) =>
            {
                AssertRequest(request, HttpMethod.Get, "/api/v1/videos/job-one/content?index=0", "video/mp4");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(mp4) { Headers = { ContentType = new MediaTypeHeaderValue("video/mp4") } }
                });
            });
        using var http = new HttpClient(handler);
        var client = NewClient(http);

        var submitted = await client.CreateVideoGenerationAsync(new()
        {
            Prompt = "A wizard enters the town square.",
            Duration = 10,
            InputReferences = await PortraitImageReference.CreateAsync(
                PortraitImageReferenceTests.LegacyUrl, PortraitImageReferenceTests.LegacyStorage(), TestContext.Current.CancellationToken)
        }, TestContext.Current.CancellationToken);
        var completed = await client.WaitForCompletionAsync(submitted.Id, TimeSpan.Zero, cancellationToken: TestContext.Current.CancellationToken);
        var downloaded = await client.DownloadVideoAsync(completed.Id, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(mp4, downloaded);
        Assert.Equal(0, handler.Remaining);
    }

    [Fact]
    public async Task TextOnlyRequestOmitsUnsetOptions()
    {
        using var handler = new ScriptedHandler(async (request, token) =>
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.All(json.RootElement.EnumerateObject(), property => Assert.Contains(property.Name, new[] { "model", "prompt" }));
            return Json(HttpStatusCode.Accepted, """{"id":"job-one","status":"pending"}""");
        });
        using var http = new HttpClient(handler);

        await NewClient(http).CreateVideoGenerationAsync(new() { Prompt = "A castle at sunset." }, TestContext.Current.CancellationToken);

        Assert.Equal(0, handler.Remaining);
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("cancelled")]
    [InlineData("expired")]
    public async Task TerminalStatusStopsPollingAndReportsProviderError(string status)
    {
        using var handler = new ScriptedHandler((request, _) =>
        {
            AssertRequest(request, HttpMethod.Get, "/api/v1/videos/job-one", "application/json");
            return Task.FromResult(Json(HttpStatusCode.OK, $$"""{"id":"job-one","status":"{{status}}","error":"Provider detail"}"""));
        });
        using var http = new HttpClient(handler);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            NewClient(http).WaitForCompletionAsync("job-one", TimeSpan.Zero, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Contains(status, error.Message);
        Assert.Contains("Provider detail", error.Message);
        Assert.Equal(0, handler.Remaining);
    }

    private static OpenRouterVideoClient NewClient(HttpClient http) =>
        new(http, "https://gateway.example/api/v1/chat/completions", "test-key", NullLogger.Instance);

    private static void AssertRequest(HttpRequestMessage request, HttpMethod method, string path, string accept)
    {
        Assert.Equal(method, request.Method);
        Assert.Equal("gateway.example", request.RequestUri!.Host);
        Assert.Equal(path, request.RequestUri.PathAndQuery);
        Assert.Equal("Bearer test-key", request.Headers.Authorization?.ToString());
        Assert.Equal(accept, Assert.Single(request.Headers.Accept).MediaType);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class ScriptedHandler(params Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>[] steps) : HttpMessageHandler
    {
        private readonly Queue<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> responses = new(steps);
        public int Remaining => responses.Count;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responses.Dequeue()(request, cancellationToken);
    }
}

