using Application.Abstractions.Storage;
using Application.Dealers.LandingImages;
using Application.Dealers.LandingImages.GetPublicLandingImage;
using FluentAssertions;
using Moq;
using Xunit;

namespace Application.UnitTests.Dealers.LandingImages;

public class GetPublicLandingImageQueryHandlerTests
{
    private static readonly Guid DealerId = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly Guid ImageId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

    [Fact]
    public async Task Handle_Should_ReturnFreshPresignedUrl_ForConfirmedKey()
    {
        var storage = new Mock<IStorageService>();
        string key = LandingImagePaths.ConfirmedKey(DealerId, $"{ImageId}.png");
        storage.Setup(s => s.GetPresignedUrlAsync(key, TimeSpan.FromMinutes(5), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Uri("https://storage.example/landing/x.png?sig=1"));

        var handler = new GetPublicLandingImageQueryHandler(storage.Object);
        var result = await handler.Handle(new GetPublicLandingImageQuery(DealerId, $"{ImageId}.png"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be("https://storage.example/landing/x.png?sig=1");
        storage.VerifyAll();
    }

    [Theory]
    [InlineData("../../secrets.png")]
    [InlineData("landing-confirmed/x.png")]
    [InlineData("not-a-guid.png")]
    [InlineData("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee.exe")]
    [InlineData("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee.png/../../x")]
    public async Task Handle_Should_NotFound_AndNeverTouchStorage_ForNonImageNames(string fileName)
    {
        var storage = new Mock<IStorageService>(MockBehavior.Strict);
        var handler = new GetPublicLandingImageQueryHandler(storage.Object);

        var result = await handler.Handle(new GetPublicLandingImageQuery(DealerId, fileName), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("LandingImage.NotFound");
    }
}
