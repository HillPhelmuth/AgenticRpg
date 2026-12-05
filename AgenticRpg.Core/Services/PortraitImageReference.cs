using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace AgenticRpg.Core.Services;

internal static class PortraitImageReference
{
    internal const string ImageOrigin = "https://npcimages.z20.web.core.windows.net/";
    private const int MaxInlineBytes = 8 * 1024 * 1024;

    internal static async Task<OpenRouterVideoInputReference[]?> CreateAsync(
        string? portraitUrl, BlobContainerClient images, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(portraitUrl))
            return null;

        // Only resolve our own public image URLs through the application's storage account.
        if (!Uri.TryCreate(portraitUrl, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0
            || !uri.Host.Equals(new Uri(ImageOrigin).Host, StringComparison.OrdinalIgnoreCase))
            return [OpenRouterVideoInputReference.FromUrl(portraitUrl)];

        var blobName = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
        var blob = images.GetBlobClient(blobName);
        var properties = (await blob.GetPropertiesAsync(cancellationToken: cancellationToken)).Value;
        if (properties.ContentType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true)
            return [OpenRouterVideoInputReference.FromUrl(portraitUrl)];

        // Older uploads were stored without a media type. Keep the original blob untouched.
        if (properties.ContentLength > MaxInlineBytes)
            throw new InvalidOperationException("The existing portrait is too large to send inline. Regenerate the portrait and try again.");

        var download = (await blob.DownloadContentAsync(
            new BlobDownloadOptions { Conditions = new BlobRequestConditions { IfMatch = properties.ETag } },
            cancellationToken)).Value;
        var bytes = download.Content.ToMemory();
        var contentType = DetectContentType(bytes.Span)
            ?? throw new InvalidOperationException("The stored portrait is not a supported image. Regenerate the portrait and try again.");

        return [OpenRouterVideoInputReference.FromUrl($"data:{contentType};base64,{Convert.ToBase64String(bytes.Span)}")];
    }

    internal static string? DetectContentType(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
            return "image/png";
        if (bytes.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF }))
            return "image/jpeg";
        if (bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8))
            return "image/webp";
        if (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8))
            return "image/gif";
        return null;
    }
}

