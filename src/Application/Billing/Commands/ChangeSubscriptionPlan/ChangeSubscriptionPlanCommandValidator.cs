using FluentValidation;

namespace Application.Billing.Commands.ChangeSubscriptionPlan;

public sealed class ChangeSubscriptionPlanCommandValidator : AbstractValidator<ChangeSubscriptionPlanCommand>
{
    public ChangeSubscriptionPlanCommandValidator()
    {
        RuleFor(x => x.PlanCode)
            .NotEmpty()
            .MaximumLength(64)
            .WithMessage("El código de plan es obligatorio.");

        RuleFor(x => x.Interval).IsInEnum();
    }
}
