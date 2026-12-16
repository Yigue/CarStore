using Domain.Billing;
using FluentValidation;

namespace Application.Billing.Commands.CancelSubscription;

public sealed class CancelSubscriptionCommandValidator : AbstractValidator<CancelSubscriptionCommand>
{
    public CancelSubscriptionCommandValidator()
    {
        RuleFor(x => x.Reason).IsInEnum();
        RuleFor(x => x.Comment)
            .MaximumLength(SubscriptionCancellation.CommentMaxLength)
            .WithMessage($"El comentario no puede superar los {SubscriptionCancellation.CommentMaxLength} caracteres.");
        RuleFor(x => x.Comment)
            .NotEmpty()
            .When(x => x.Reason == CancellationReason.Other)
            .WithMessage("Contanos el motivo cuando elegís \"Otro\".");
    }
}
