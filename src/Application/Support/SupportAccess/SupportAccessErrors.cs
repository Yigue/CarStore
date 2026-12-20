using SharedKernel;

namespace Application.Support.SupportAccess;

internal static class SupportAccessErrors
{
    public static readonly Error AlreadyActive = Error.Conflict(
        "SupportAccess.AlreadyActive",
        "Ya hay un acceso de soporte activo. Revocalo antes de otorgar uno nuevo.");

    /// <summary>F6.2: a super-admin reading one dealer's history needs the dealer's live consent.</summary>
    public static readonly Error ConsentRequired = Error.Forbidden(
        "SupportAccess.ConsentRequired",
        "La concesionaria no tiene un acceso de soporte activo. Pedile que lo otorgue desde Configuración.");

    public static Error NotFound(Guid grantId) => Error.NotFound(
        "SupportAccess.NotFound",
        $"No existe el acceso de soporte {grantId}.");
}
