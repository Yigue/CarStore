namespace Application.Dealers.LandingImages;

/// <summary>
/// Single source of truth for where a confirmed landing-carousel image lives in storage and the
/// stable public route that serves it. The stored landing config keeps the stable route, never a
/// presigned URL, because presigned URLs expire (see GetPublicLandingImageQueryHandler).
/// </summary>
public static class LandingImagePaths
{
    public const string PublicRouteTemplate = "/api/v1/public/landing-images/{0}/{1}";

    public static string ConfirmedKey(Guid dealerId, string fileName) =>
        $"landing-confirmed/{dealerId}/{fileName}";

    public static string PublicRoute(Guid dealerId, string fileName) =>
        string.Format(PublicRouteTemplate, dealerId, fileName);

    public static string FileNameFor(Guid imageId, string originalFileName)
    {
        string ext = Path.GetExtension(originalFileName).TrimStart('.');
        if (string.IsNullOrEmpty(ext)) ext = "jpg";
        return $"{imageId}.{ext}";
    }
}
