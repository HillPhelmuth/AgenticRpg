using AgenticRpg.Core.Agents;
using AgenticRpg.Core.Models.Game;
using Azure.Storage.Blobs;
using Microsoft.Extensions.Logging;
using Microsoft.SemanticKernel;
using System.Text.Json.Serialization;
using static AgenticRpg.Core.Services.ImageGenService;

namespace AgenticRpg.Core.Services;

public class OpenRouterVideoGenService
{
    private const string VideoContainerUrl = "https://npcimages.z20.web.core.windows.net/";
    public const string DefaultModel = "heygen/heygen-video-1";
    private static readonly AgentConfiguration Configuration = AgentStaticConfiguration.Default;
    private static readonly BlobServiceClient BlobServiceClient = new(Configuration.BlobStorageConnectionString);
    private static readonly BlobContainerClient BlobContainerClient = BlobServiceClient.GetBlobContainerClient("$web");
    private static readonly ILogger<OpenRouterVideoGenService> _logger = Configuration.LoggerFactory.CreateLogger<OpenRouterVideoGenService>();
    private static readonly OpenRouterVideoClient VideoClient = new(new HttpClient(), Configuration.OpenRouterEndpoint, Configuration.OpenRouterApiKey, _logger);

    /// <summary>
    /// Submits an OpenRouter video generation job and persists the completed MP4 to blob storage.
    /// </summary>
    /// <param name="request">The OpenRouter video generation request payload.</param>
    /// <param name="campaignId">The campaign identifier used to organize uploaded videos.</param>
    /// <param name="filePrefix">The blob file name prefix to use for the uploaded MP4.</param>
    /// <param name="pollInterval">Optional polling interval for checking job completion.</param>
    /// <param name="timeout">Optional timeout for the polling loop.</param>
    /// <param name="cancellationToken">Cancellation token for the request.</param>
    /// <returns>The blob URL of the persisted video.</returns>
    public static async Task<string> GenerateVideoAsync(
        OpenRouterVideoGenerationRequest request,
        string campaignId,
        string filePrefix = "OpenRouterVideo",
        TimeSpan? pollInterval = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var createdJob = await CreateVideoGenerationAsync(request, cancellationToken);
        var completedJob = await WaitForCompletionAsync(createdJob.Id, pollInterval, timeout, cancellationToken);
        var videoBytes = await DownloadVideoAsync(completedJob.Id, cancellationToken: cancellationToken);
        var blobName = BuildBlobName(campaignId, filePrefix);

        return await SaveAsUrl(blobName, videoBytes);
    }

    /// <summary>
    /// Submits an OpenRouter video generation job using the supplied prompt and common video options.
    /// </summary>
    /// <param name="prompt">The text prompt for the video.</param>
    /// <param name="campaignId">The campaign identifier used to organize uploaded videos.</param>
    /// <param name="model">The OpenRouter model slug.</param>
    /// <param name="durationSeconds">Optional video duration in seconds.</param>
    /// <param name="resolution">Optional resolution such as 720p or 1080p.</param>
    /// <param name="aspectRatio">Optional aspect ratio such as 16:9.</param>
    /// <param name="size">Optional explicit size such as 1280x720.</param>
    /// <param name="generateAudio">Whether audio should be co-generated when supported.</param>
    /// <param name="seed">Optional deterministic seed.</param>
    /// <param name="inputReferences">Optional image references for image-to-video generation.</param>
    /// <param name="pollInterval">Optional polling interval for checking job completion.</param>
    /// <param name="timeout">Optional timeout for the polling loop.</param>
    /// <param name="cancellationToken">Cancellation token for the request.</param>
    /// <returns>The blob URL of the persisted video.</returns>
    public static Task<string> GenerateVideoAsync(
        string prompt,
        string campaignId,
        string model = DefaultModel,
        int? durationSeconds = null,
        string? resolution = null,
        string? aspectRatio = null,
        string? size = null,
        bool? generateAudio = null,
        int? seed = null,
        IReadOnlyList<OpenRouterVideoInputReference>? inputReferences = null,
        int pollInterval = 30,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var request = new OpenRouterVideoGenerationRequest
        {
            Model = model,
            Prompt = prompt,
            Duration = durationSeconds,
            Resolution = resolution,
            AspectRatio = aspectRatio,
            Size = size,
            GenerateAudio = generateAudio,
            Seed = seed,
            InputReferences = inputReferences?.ToArray()
        };

        return GenerateVideoAsync(request, campaignId, pollInterval: TimeSpan.FromSeconds(pollInterval), timeout: timeout, cancellationToken: cancellationToken);
    }

    public static Task<OpenRouterVideoJob> CreateVideoGenerationAsync(
        OpenRouterVideoGenerationRequest request, CancellationToken cancellationToken = default) =>
        VideoClient.CreateVideoGenerationAsync(request, cancellationToken);

    public static Task<OpenRouterVideoJob> GetVideoGenerationAsync(
        string jobId, CancellationToken cancellationToken = default) =>
        VideoClient.GetVideoGenerationAsync(jobId, cancellationToken);

    public static Task<OpenRouterVideoJob> WaitForCompletionAsync(
        string jobId,
        TimeSpan? pollInterval = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default) =>
        VideoClient.WaitForCompletionAsync(jobId, pollInterval, timeout, cancellationToken);

    public static Task<byte[]> DownloadVideoAsync(
        string jobId, int index = 0, CancellationToken cancellationToken = default) =>
        VideoClient.DownloadVideoAsync(jobId, index, cancellationToken);

    public static async Task<string> GenerateCharacterIntroVideo(Character character, IntroPromptType promptType, string model = DefaultModel)
    {
        var promptTemplateFactory = new KernelPromptTemplateFactory();
        var args = new KernelArguments() { ["CHARACTER_NAME"] = character.Name, ["Race"] = character.Race.ToString(), ["Class"] = character.Class.ToString() };
        var kernel = Kernel.CreateBuilder().Build();
        var template = IntroPrompts.GetPrompt(promptType);
        var templateConfig = new PromptTemplateConfig(template);
        var instructions = await promptTemplateFactory.Create(templateConfig).RenderAsync(kernel, args);
        _logger.LogDebug("Rendered instructions for {CharacterName} Intro: {Instructions}", character.Name, instructions);
        var references = await PortraitImageReference.CreateAsync(character.PortraitUrl, BlobContainerClient);
        return await GenerateVideoAsync(
            prompt: instructions,
            campaignId: character.CampaignId,
            model: model,
            durationSeconds: 10,
            inputReferences: references,
            // HeyGen synthesizes sound without accepting a generate_audio option.
            generateAudio: string.Equals(model, DefaultModel, StringComparison.OrdinalIgnoreCase) ? null : true,
            timeout: TimeSpan.FromMinutes(10));
    }

    /// <summary>
    /// Downloads a completed OpenRouter video and stores it in blob storage.
    /// </summary>
    /// <param name="jobId">The OpenRouter video job identifier.</param>
    /// <param name="campaignId">The campaign identifier used to organize uploaded videos.</param>
    /// <param name="filePrefix">The blob file name prefix to use for the uploaded MP4.</param>
    /// <param name="index">The output video index to download.</param>
    /// <param name="cancellationToken">Cancellation token for the request.</param>
    /// <returns>The blob URL of the persisted video.</returns>
    public static async Task<string> DownloadVideoToBlobAsync(
        string jobId,
        string campaignId,
        string filePrefix = "OpenRouterVideo",
        int index = 0,
        CancellationToken cancellationToken = default)
    {
        var bytes = await DownloadVideoAsync(jobId, index, cancellationToken);
        var blobName = BuildBlobName(campaignId, filePrefix);

        return await SaveAsUrl(blobName, bytes);
    }

    // Uses the same campaign-scoped blob naming pattern as the existing video generation service.
    private static string BuildBlobName(string campaignId, string filePrefix)
    {
        var campaignIdWithUscore = ConvertNonAlphaNumericToUnderscore(campaignId);
        if (string.IsNullOrWhiteSpace(campaignIdWithUscore))
        {
            campaignIdWithUscore = "UnknownCampaign";
        }
        return @$"{campaignIdWithUscore}\{filePrefix}_{Guid.NewGuid():N}.mp4";
    }

    // Uploads the generated MP4 to blob storage and returns its public URL.
    private static async Task<string> SaveAsUrl(string fileName, byte[] bytes)
    {
        var blobClient = BlobContainerClient.GetBlobClient(fileName);
        await blobClient.UploadAsync(new BinaryData(bytes), overwrite: true);
        return $"{VideoContainerUrl}/{fileName}";
    }
}

/// <summary>
/// Represents an OpenRouter v1 video generation request.
/// </summary>
public class OpenRouterVideoGenerationRequest
{
    [JsonPropertyName("model")]
    public string Model { get; set; } = OpenRouterVideoGenService.DefaultModel;

    [JsonPropertyName("prompt")]
    public required string Prompt { get; set; }

    [JsonPropertyName("duration")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Duration { get; set; }

    [JsonPropertyName("resolution")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Resolution { get; set; }

    [JsonPropertyName("aspect_ratio")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AspectRatio { get; set; }

    [JsonPropertyName("size")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Size { get; set; }

    [JsonPropertyName("input_references")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<OpenRouterVideoInputReference>? InputReferences { get; set; }

    [JsonPropertyName("generate_audio")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? GenerateAudio { get; set; }

    [JsonPropertyName("seed")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Seed { get; set; }
}

/// <summary>
/// Represents an OpenRouter v1 video generation job.
/// </summary>
public class OpenRouterVideoJob
{
    [JsonPropertyName("id")]
    public required string Id { get; set; }

    [JsonPropertyName("polling_url")]
    public string? PollingUrl { get; set; }

    [JsonPropertyName("status")]
    public required string Status { get; set; }

    [JsonPropertyName("unsigned_urls")]
    public IReadOnlyList<string>? UnsignedUrls { get; set; }

    [JsonPropertyName("usage")]
    public OpenRouterVideoUsage? Usage { get; set; }

    [JsonPropertyName("generation_id")]
    public string? GenerationId { get; set; }

    [JsonPropertyName("error")]
    public object? Error { get; set; }
}

/// <summary>
/// Represents a reference image payload for OpenRouter image-to-video requests.
/// </summary>
public class OpenRouterVideoInputReference
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = "image_url";

    [JsonPropertyName("image_url")]
    public required OpenRouterImageUrlReference ImageUrl { get; set; }

    /// <summary>
    /// Creates an HTTPS image reference that OpenRouter can consume for image-to-video generation.
    /// </summary>
    /// <param name="url">The HTTPS or data URI image reference.</param>
    /// <returns>A populated input reference instance.</returns>
    public static OpenRouterVideoInputReference FromUrl(string url)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        return new OpenRouterVideoInputReference { ImageUrl = new OpenRouterImageUrlReference { Url = url } };
    }
}

/// <summary>
/// Represents the image_url content part structure for OpenRouter video inputs.
/// </summary>
public class OpenRouterImageUrlReference
{
    [JsonPropertyName("url")]
    public required string Url { get; set; }
}

/// <summary>
/// Represents OpenRouter billing usage returned for a completed video generation.
/// </summary>
public class OpenRouterVideoUsage
{
    [JsonPropertyName("cost")]
    public decimal? Cost { get; set; }

    [JsonPropertyName("is_byok")]
    public bool? IsByok { get; set; }
}

/// <summary>
/// Known terminal and transitional statuses returned by OpenRouter video generation jobs.
/// </summary>
public static class OpenRouterVideoStatus
{
    public const string Pending = "pending";
    public const string InProgress = "in_progress";
    public const string Completed = "completed";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";
    public const string Expired = "expired";
}