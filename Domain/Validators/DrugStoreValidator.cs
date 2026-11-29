using Domain.Entities;
using FluentValidation;

namespace Domain.Validators;

public class DrugStoreValidator : AbstractValidator<DrugStore>
{
    public DrugStoreValidator()
    {
        RuleFor(ds => ds.DrugNetwork)
            .NotNull().WithMessage(ValidationMessage.NotNull)
            .NotEmpty().WithMessage(ValidationMessage.NotEmpty)
            .Length(2, 100).WithMessage(ValidationMessage.WrongLength);

        // 0 — номер ещё не назначен: у источника номеров нет, постоянный номер назначает
        // CreateOrGetDrugStoreCommandHandler (AssignNumber) перед сохранением. Уникальность — индекс (DrugNetwork, Number).
        RuleFor(ds => ds.Number)
            .GreaterThanOrEqualTo(0).WithMessage(ValidationMessage.IntMustBeGreaterThanZero);

        RuleFor(ds => ds.PhoneNumber)
            .NotNull().WithMessage(ValidationMessage.NotNull)
            .NotEmpty().WithMessage(ValidationMessage.NotEmpty);

        RuleFor(ds => ds.Address)
            .NotNull().WithMessage(ValidationMessage.NotNull)
            .NotEmpty().WithMessage(ValidationMessage.NotEmpty);
    }
}