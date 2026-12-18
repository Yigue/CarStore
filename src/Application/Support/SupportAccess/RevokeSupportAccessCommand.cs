using Application.Abstractions.Messaging;

namespace Application.Support.SupportAccess;

public sealed record RevokeSupportAccessCommand(Guid GrantId) : ICommand;
