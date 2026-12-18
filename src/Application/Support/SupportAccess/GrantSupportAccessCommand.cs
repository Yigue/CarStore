using Application.Abstractions.Messaging;

namespace Application.Support.SupportAccess;

/// <summary>
/// F6.2: the dealer grants CarStore support read-only access for a limited time, from Configuración.
/// Default duration is 24 hours (the spec); the domain caps it at 72.
/// </summary>
public sealed record GrantSupportAccessCommand(int DurationHours, string Reason) : ICommand<SupportAccessGrantDto>;
