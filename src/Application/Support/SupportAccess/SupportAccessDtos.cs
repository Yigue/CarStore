using Domain.Users;

namespace Application.Support.SupportAccess;

/// <summary>F6.2: a support-access grant as the dealer and the platform see it.</summary>
public sealed record SupportAccessGrantDto(
    Guid Id,
    string SupportIdentifier,
    int DurationHours,
    string Reason,
    DateTime GrantedAtUtc,
    DateTime ExpiresAtUtc,
    DateTime? RevokedAtUtc,
    bool IsActive);

internal static class SupportAccessGrantMapper
{
    public static SupportAccessGrantDto ToDto(SupportAccessGrant grant, DateTime nowUtc) =>
        new(
            grant.Id,
            grant.SupportIdentifier,
            grant.DurationHours,
            grant.Reason,
            grant.GrantedAtUtc,
            grant.ExpiresAtUtc,
            grant.RevokedAtUtc,
            grant.IsActive(nowUtc));
}
