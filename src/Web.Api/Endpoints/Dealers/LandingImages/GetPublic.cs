using Application.Dealers.LandingImages.GetPublicLandingImage;
using MediatR;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Endpoints.Dealers.LandingImages;

/// <summary>
/// Anonymous, stable route stored in the landing config: <c>GET /api/v1/public/landing-images/{dealerId}/{fileName}</c>.
/// Answers with a 302 to a short-lived storage URL, so saved landing configs never expire.
/// </summary>
internal sealed class GetPublic : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("public/landing-images/{dealerId:guid}/{fileName}", async (
            Guid dealerId,
            string fileName,
            ISender sender,
            HttpContext httpContext,
            CancellationToken ct) =>
        {
            Result<string> result = await sender.Send(new GetPublicLandingImageQuery(dealerId, fileName), ct);

            return result.Match(
                url =>
                {
                    httpContext.Response.Headers.CacheControl = "public, max-age=300";
                    return Results.Redirect(url);
                },
                CustomResults.Problem);
        })
        .AllowAnonymous()
        .WithTags(Tags.DealerSettings)
        .WithName("GetPublicLandingImage")
        .ExcludeFromDescription();
    }
}
