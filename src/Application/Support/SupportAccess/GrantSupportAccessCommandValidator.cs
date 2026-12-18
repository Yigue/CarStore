using FluentValidation;

namespace Application.Support.SupportAccess;

public sealed class GrantSupportAccessCommandValidator : AbstractValidator<GrantSupportAccessCommand>
{
    public GrantSupportAccessCommandValidator()
    {
        RuleFor(x => x.DurationHours)
            .InclusiveBetween(1, 72)
            .WithMessage("La duración debe estar entre 1 y 72 horas.");

        RuleFor(x => x.Reason)
            .NotEmpty().WithMessage("Indicá el motivo del acceso.")
            .MaximumLength(500).WithMessage("El motivo no puede superar los 500 caracteres.");
    }
}
