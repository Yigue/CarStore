using Application.Platform.Metrics.GetSaasMetrics;
using MediatR;
using SharedKernel;
using Web.Api.Extensions;
using Web.Api.Infrastructure;

namespace Web.Api.Endpoints.Platform;

/// <summary>saas-v2 F6.3: MRR by plan, trial conversion, churn, activation and cancellation reasons.</summary>
internal sealed class GetSaasMetrics : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("platform/metrics/saas", async (int? windowDays, ISender sender, CancellationToken ct) =>
            {
                Result<SaasMetricsResponse> result = await sender.Send(new GetSaasMetricsQuery(windowDays ?? 30), ct);
                return result.Match(Results.Ok, CustomResults.Problem);
            })
            .HasPermission(Permissions.MetricsRead)
            .WithTags(Tags.Platform)
            .WithName("GetSaasMetrics")
            .Produces<SaasMetricsResponse>(StatusCodes.Status200OK);
    }
}
