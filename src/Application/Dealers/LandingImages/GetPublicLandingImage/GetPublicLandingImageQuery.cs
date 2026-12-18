using Application.Abstractions.Messaging;

namespace Application.Dealers.LandingImages.GetPublicLandingImage;

/// <summary>
/// Resolves a stable landing-image route to a short-lived storage URL. Anonymous by design: the
/// image is already public on the dealer's landing page. <c>FileName</c> must be exactly
/// <c>{guid}.{jpg|jpeg|png|webp}</c>, so the handler never builds an arbitrary storage key.
/// </summary>
public sealed record GetPublicLandingImageQuery(Guid DealerId, string FileName) : IQuery<string>;
