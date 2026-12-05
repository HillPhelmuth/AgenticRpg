using AgenticRpg.Core.Services;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Moq;

namespace AgenticRpg.PlayerExperienceTests;

public class PortraitImageReferenceTests
{
    internal const string LegacyUrl = PortraitImageReference.ImageOrigin + "/player/portrait.png";
    internal const string LegacyJpegReference = "data:image/jpeg;base64,/9j/2Q==";

    internal static BlobContainerClient LegacyStorage(string path = "player/portrait.png")
    {
        var key = new ETag("portrait-version");
        byte[] bytes = [0xff, 0xd8, 0xff, 0xd9];
        var blob = new Mock<BlobClient>(MockBehavior.Strict);
        blob.Setup(x => x.GetPropertiesAsync(null, It.IsAny<CancellationToken>())).ReturnsAsync(
            Response.FromValue(BlobsModelFactory.BlobProperties(contentType: "application/octet-stream", contentLength: bytes.Length, eTag: key),
                Mock.Of<Response>()));
        blob.Setup(x => x.DownloadContentAsync(It.Is<BlobDownloadOptions>(o => o.Conditions.IfMatch == key), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Response.FromValue(BlobsModelFactory.BlobDownloadResult(content: new BinaryData(bytes), details: null),
                Mock.Of<Response>()));
        var store = new Mock<BlobContainerClient>(MockBehavior.Strict);
        store.Setup(x => x.GetBlobClient(path)).Returns(blob.Object);
        return store.Object;
    }

    [Fact]
    public async Task HostedPortraitWithImageContentTypeKeepsItsUrlWithoutDownloading()
    {
        const string url = PortraitImageReference.ImageOrigin + "player/portrait.png";
        var blob = new Mock<BlobClient>(MockBehavior.Strict);
        blob.Setup(x => x.GetPropertiesAsync(null, It.IsAny<CancellationToken>())).ReturnsAsync(
            Response.FromValue(BlobsModelFactory.BlobProperties(contentType: "image/png"), Mock.Of<Response>()));
        var store = new Mock<BlobContainerClient>(MockBehavior.Strict);
        store.Setup(x => x.GetBlobClient("player/portrait.png")).Returns(blob.Object);

        var references = await PortraitImageReference.CreateAsync(url, store.Object, TestContext.Current.CancellationToken);

        Assert.Equal(url, Assert.Single(references!).ImageUrl.Url);
        blob.Verify(x => x.DownloadContentAsync(It.IsAny<BlobDownloadOptions>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("https://assets.example/portrait.png")]
    [InlineData("https://npcimages.z20.web.core.windows.net.example.com/player/portrait.png")]
    public async Task ExternalPortraitDoesNotUseTheAppsStorageCredentials(string url)
    {
        var store = new Mock<BlobContainerClient>(MockBehavior.Strict);

        var references = await PortraitImageReference.CreateAsync(url, store.Object, TestContext.Current.CancellationToken);

        Assert.Equal(url, Assert.Single(references!).ImageUrl.Url);
        Assert.Empty(store.Invocations);
    }

    [Fact]
    public void IdentifiesPngByItsBytes()
    {
        Assert.Equal("image/png", PortraitImageReference.DetectContentType([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]));
        Assert.Null(PortraitImageReference.DetectContentType("not an image"u8));
    }
}

