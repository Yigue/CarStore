using Application.Integrations.MercadoLibre;
using MediatR;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Endpoints.Cars;

/// <summary>saas-v2 F3.6: publish a car to MercadoLibre from its sheet, and read its listing status.</summary>
internal sealed class MercadoLibreListings : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("cars/{id:guid}/mercadolibre/publish", async (Guid id, ISender sender, CancellationToken ct) =>
        {
            Result<string> result = await sender.Send(new PublishCarToMercadoLibreCommand(id), ct);
            return result.Match(
                externalId => Results.Created($"/api/v1/cars/{id}/external-listings", new { externalId }),
                CustomResults.Problem);
        })
        .HasPermission(Permissions.CarsUpdate)
        .WithTags("Cars")
        .WithName("PublishCarToMercadoLibre")
        .Produces(StatusCodes.Status201Created)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        // Auditoría B7: reactiva el aviso pausado con el precio actual del auto.
        app.MapPost("cars/{id:guid}/mercadolibre/reactivate", async (Guid id, ISender sender, CancellationToken ct) =>
        {
            Result result = await sender.Send(new ReactivateMercadoLibreListingCommand(id), ct);
            return result.IsSuccess ? Results.NoContent() : CustomResults.Problem(result);
        })
        .HasPermission(Permissions.CarsUpdate)
        .WithTags("Cars")
        .WithName("ReactivateMercadoLibreListing")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        app.MapGet("cars/{id:guid}/external-listings", async (Guid id, ISender sender, CancellationToken ct) =>
        {
            Result<IReadOnlyList<CarExternalListingDto>> result = await sender.Send(new ListCarExternalListingsQuery(id), ct);
            return result.Match(Results.Ok, CustomResults.Problem);
        })
        .HasPermission(Permissions.CarsRead)
        .WithTags("Cars")
        .WithName("ListCarExternalListings")
        .Produces<IReadOnlyList<CarExternalListingDto>>(StatusCodes.Status200OK);
    }
}
