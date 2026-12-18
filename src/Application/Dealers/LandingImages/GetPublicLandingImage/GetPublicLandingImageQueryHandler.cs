using System.Text.RegularExpressions;
using Application.Abstractions.Messaging;
using Application.Abstractions.Storage;
using SharedKernel;

namespace Application.Dealers.LandingImages.GetPublicLandingImage;

internal sealed partial class GetPublicLandingImageQueryHandler(IStorageService storage)
    : IQueryHandler<GetPublicLandingImageQuery, string>
{
    // Presigned read URLs are short-lived; the public route itself is stable and redirects here.
    private static readonly TimeSpan ReadTtl = TimeSpan.FromMinutes(5);

    public async Task<Result<string>> Handle(GetPublicLandingImageQuery query, CancellationToken cancellationToken)
    {
        if (!FileNamePattern().IsMatch(query.FileName))
        {
            return Result.Failure<string>(Error.NotFound("LandingImage.NotFound", "La imagen no existe."));
        }

        string key = LandingImagePaths.ConfirmedKey(query.DealerId, query.FileName);
        Uri url = await storage.GetPresignedUrlAsync(key, ReadTtl, cancellationToken);
        return url.ToString();
    }

    [GeneratedRegex(@"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\.(jpg|jpeg|png|webp)$", RegexOptions.IgnoreCase)]
    private static partial Regex FileNamePattern();
}
