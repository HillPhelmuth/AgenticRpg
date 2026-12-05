using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace AgenticRpg.Core.Services;

internal sealed class OpenRouterVideoClient(HttpClient httpClient, string? configuredEndpoint, string apiKey, ILogger logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly Uri videoEndpoint = new(
        new Uri(string.IsNullOrWhiteSpace(configuredEndpoint) ? "https://openrouter.ai" : configuredEndpoint, UriKind.Absolute),
        "/api/v1/videos");

    /// <summary>
    /// Creates an OpenRouter video generation job and returns the initial job metadata.
    /// </summary>
    /// <param name="request">The OpenRouter video generation request payload.</param>
    /// <param name="cancellationToken">Cancellation token for the request.</param>
    /// <returns>The initial job metadata returned by OpenRouter.</returns>
    public async Task<OpenRouterVideoJob> CreateVideoGenerationAsync(
        OpenRouterVideoGenerationRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateRequest(request);

        using var httpRequest = CreateRequest(HttpMethod.Post, videoEndpoint);
        httpRequest.Content = JsonContent.Create(request, options: JsonOptions);

        logger.LogInformation("Submitting OpenRouter video generation request for model {Model}", request.Model);
        using var response = await httpClient.SendAsync(httpRequest, cancellationToken);

        return await ReadJsonResponseAsync<OpenRouterVideoJob>(response, cancellationToken);
    }

    /// <summary>
    /// Fetches the latest status for an OpenRouter video generation job.
    /// </summary>
    /// <param name="jobId">The OpenRouter video job identifier.</param>
    /// <param name="cancellationToken">Cancellation token for the request.</param>
    /// <returns>The latest job metadata returned by OpenRouter.</returns>
    public async Task<OpenRouterVideoJob> GetVideoGenerationAsync(
        string jobId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);

        using var request = CreateRequest(HttpMethod.Get, BuildJobUri(jobId));
        using var response = await httpClient.SendAsync(request, cancellationToken);

        return await ReadJsonResponseAsync<OpenRouterVideoJob>(response, cancellationToken);
    }

    /// <summary>
    /// Polls OpenRouter until the requested job completes or reaches a terminal error state.
    /// </summary>
    /// <param name="jobId">The OpenRouter video job identifier.</param>
    /// <param name="pollInterval">Optional polling interval. OpenRouter recommends roughly 30 seconds.</param>
    /// <param name="timeout">Optional timeout for the polling loop.</param>
    /// <param name="cancellationToken">Cancellation token for the request.</param>
    /// <returns>The completed job metadata.</returns>
    public async Task<OpenRouterVideoJob> WaitForCompletionAsync(
        string jobId,
        TimeSpan? pollInterval = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var effectivePollInterval = pollInterval ?? TimeSpan.FromSeconds(30);
        var timeoutAt = timeout is null ? (DateTimeOffset?)null : DateTimeOffset.UtcNow.Add(timeout.Value);
        var stopwatch = Stopwatch.StartNew();

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (timeoutAt is not null && DateTimeOffset.UtcNow >= timeoutAt.Value)
            {
                throw new TimeoutException($"OpenRouter video generation timed out after {stopwatch.Elapsed:g} for job '{jobId}'.");
            }

            var job = await GetVideoGenerationAsync(jobId, cancellationToken);
            logger.LogInformation("OpenRouter video job {JobId} status: {Status}. Elapsed: {Elapsed}", jobId, job.Status, stopwatch.Elapsed.ToString("g"));

            switch (job.Status)
            {
                case OpenRouterVideoStatus.Completed:
                    return job;
                case OpenRouterVideoStatus.Pending:
                case OpenRouterVideoStatus.InProgress:
                    await Task.Delay(effectivePollInterval, cancellationToken);
                    continue;
                case OpenRouterVideoStatus.Failed:
                case OpenRouterVideoStatus.Cancelled:
                case OpenRouterVideoStatus.Expired:
                    throw new InvalidOperationException($"OpenRouter video job '{jobId}' ended with status '{job.Status}'. Error: {job.Error ?? "Unknown error."}");
                default:
                    throw new InvalidOperationException($"OpenRouter video job '{jobId}' returned unexpected status '{job.Status}'.");
            }
        }
    }

    /// <summary>
    /// Downloads the generated MP4 bytes for a completed OpenRouter video job.
    /// </summary>
    /// <param name="jobId">The OpenRouter video job identifier.</param>
    /// <param name="index">The output video index to download.</param>
    /// <param name="cancellationToken">Cancellation token for the request.</param>
    /// <returns>The downloaded MP4 bytes.</returns>
    public async Task<byte[]> DownloadVideoAsync(
        string jobId,
        int index = 0,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        ArgumentOutOfRangeException.ThrowIfNegative(index);

        using var request = CreateRequest(HttpMethod.Get, BuildContentUri(jobId, index), "video/mp4");
        using var response = await httpClient.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);

        return await response.Content.ReadAsByteArrayAsync(cancellationToken);
    }

    // Creates an authenticated request message for the OpenRouter v1 video endpoint.
    private HttpRequestMessage CreateRequest(HttpMethod method, Uri uri, string acceptMediaType = "application/json")
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(acceptMediaType));
        return request;
    }

    // Use the documented routes on the configured origin rather than forwarding the key to response URLs.
    // Builds the polling URI for a specific OpenRouter video job.
    private Uri BuildJobUri(string jobId)
    {
        return new($"{videoEndpoint}/{Uri.EscapeDataString(jobId)}");
    }

    // Builds the content download URI for a specific OpenRouter video output.
    private Uri BuildContentUri(string jobId, int index)
    {
        return new($"{videoEndpoint}/{Uri.EscapeDataString(jobId)}/content?index={index}");
    }

    // Validates provider constraints that the v1 API documents explicitly.
    private static void ValidateRequest(OpenRouterVideoGenerationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Model);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Prompt);

        if (!string.IsNullOrWhiteSpace(request.Size) &&
            (!string.IsNullOrWhiteSpace(request.Resolution) || !string.IsNullOrWhiteSpace(request.AspectRatio)))
        {
            throw new ArgumentException("OpenRouter video requests cannot combine size with resolution or aspect_ratio.");
        }
    }

    // Reads a JSON response and throws with provider details when the request fails.
    private static async Task<T> ReadJsonResponseAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var content = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"OpenRouter video request failed with status {(int)response.StatusCode}: {content}");
        }

        var result = JsonSerializer.Deserialize<T>(content, JsonOptions);
        return result ?? throw new InvalidOperationException($"OpenRouter returned an empty or invalid JSON payload for {typeof(T).Name}.");
    }

    // Ensures a non-JSON endpoint completed successfully while preserving the response body in the error.
    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var content = await response.Content.ReadAsStringAsync(cancellationToken);
        throw new InvalidOperationException($"OpenRouter video request failed with status {(int)response.StatusCode}: {content}");
    }
}
