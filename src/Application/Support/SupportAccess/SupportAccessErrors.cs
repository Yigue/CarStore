using SharedKernel;

namespace Application.Support.SupportAccess;

internal static class SupportAccessErrors
{
    public static readonly Error AlreadyActive = Error.Conflict(
        "SupportAccess.AlreadyActive",
        "Ya hay un acceso de soporte activo. Revocalo antes de otorgar uno nuevo.");

    public static Error NotFound(Guid grantId) => Error.NotFound(
        "SupportAccess.NotFound",
        $"No existe el acceso de soporte {grantId}.");
}
