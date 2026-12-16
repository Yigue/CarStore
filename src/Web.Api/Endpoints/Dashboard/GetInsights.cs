using Application.Dashboard.GetDashboardInsights;
using MediatR;
using SharedKernel;
using Web.Api.Extensions;
using Web.Api.Infrastructure;

namespace Web.Api.Endpoints.Dashboard;

internal sealed class GetInsights : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("dashboard/insights", async (
            ISender sender,
            CancellationToken cancellationToken) =>
        {
            Result<DashboardInsightsDto> result =
                await sender.Send(new GetDashboardInsightsQuery(), cancellationToken);

            return result.Match(Results.Ok, CustomResults.Problem);
        })
        // Revenue, margin and rankings: same permission as the financial reports.
        .HasPermission("financial:read")
        .WithTags(Tags.Dashboard)
        .WithName("GetDashboardInsights")
        .Produces<DashboardInsightsDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status403Forbidden);
    }
}
