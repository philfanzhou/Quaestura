using Moq;
using Quaestura.Common.Oss;
using Xunit;

namespace Quaestura.Tests.Oss;

public class ThumbnailHelperTests
{
    [Theory]
    [InlineData("thumbnail", 200)]
    [InlineData("small", 400)]
    [InlineData("medium", 800)]
    public void GetThumbnailPath_PreservesHistoricalDirectorySuffixAndSize(string size, int pixels)
    {
        Assert.Equal(pixels, ThumbnailHelper.SizeMap[size]);
        Assert.Equal($"questions/2026/10/image_{size}.jpg",
            ThumbnailHelper.GetThumbnailPath("questions/2026/10/image.png", size));
        Assert.Equal($"image_{size}.jpg", ThumbnailHelper.GetThumbnailPath("image.png", size));
    }

    [Fact]
    public void GetAllThumbnailPaths_ReturnsExactlyTheThreeHistoricalPaths()
    {
        Assert.Equal(new[]
        {
            "questions/image_thumbnail.jpg",
            "questions/image_small.jpg",
            "questions/image_medium.jpg",
        }, ThumbnailHelper.GetAllThumbnailPaths("questions/image.png"));
    }

    [Theory]
    [InlineData("questions/image_thumbnail.jpg", true)]
    [InlineData("questions/image_small.jpg", true)]
    [InlineData("questions/image_medium.jpg", true)]
    [InlineData("questions/IMAGE_THUMBNAIL.JPG", true)]
    [InlineData("questions/IMAGE_SMALL.JPG", true)]
    [InlineData("questions/IMAGE_MEDIUM.JPG", true)]
    [InlineData("questions/image.jpg", false)]
    [InlineData("questions/image_large.jpg", false)]
    [InlineData("questions/image_small.png", false)]
    [InlineData("questions/image_small.jpg.png", false)]
    public void IsThumbnailPath_RecognizesOnlyHistoricalJpegSuffixes(string path, bool expected)
    {
        Assert.Equal(expected, ThumbnailHelper.IsThumbnailPath(path));
    }

}
