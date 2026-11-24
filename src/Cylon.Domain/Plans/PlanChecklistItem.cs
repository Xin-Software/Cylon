using FluentValidation;

namespace Cylon.Domain.Plans;

public sealed record PlanChecklistItem : IEntity
{
    private static readonly ChecklistItemValidator Validator = new();

    private PlanChecklistItem(PlanChecklistItemId id, string text, bool isChecked)
    {
        Id = id;
        Text = text;
        IsChecked = isChecked;
    }

    public PlanChecklistItemId Id { get; }
    public string Text { get; }
    public bool IsChecked { get; }

    public static Result<PlanChecklistItem> New(PlanChecklistItemId id, string text, bool isChecked)
    {
        var item = new PlanChecklistItem(id, text, isChecked);
        var validation = Validator.Validate(item).ToResult();
        return validation.IsFailure ? validation.Error.ToFailureResult<PlanChecklistItem>() : item.ToResult();
    }

    private sealed class ChecklistItemValidator : AbstractValidator<PlanChecklistItem>
    {
        public ChecklistItemValidator()
        {
            RuleFor(item => item).Must(item => item.Id.Value != Guid.Empty && !string.IsNullOrWhiteSpace(item.Text))
                .WithMessage("A checklist item requires a nonempty ID and nonblank text.");
        }
    }
}
