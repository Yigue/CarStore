using Application.Abstractions.Messaging;

namespace Application.Support.SupportAccess.Platform;

/// <summary>
/// F6.2: a super-admin opens a dealer. Returns the live grant (or null) so the console can show the
/// banner, and records one audit entry per grant and super-admin, so the dealer's history shows who looked.
/// </summary>
public sealed record ViewSupportAccessCommand(Guid DealerId) : ICommand<SupportAccessGrantDto?>;
