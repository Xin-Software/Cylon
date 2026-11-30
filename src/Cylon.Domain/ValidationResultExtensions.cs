using FluentValidation.Results;
using Xin.Libs.Results;

namespace Cylon.Domain;

public static class ValidationResultExtensions
{
    public static Result<Unit> ToResult(this ValidationResult validationResult) =>
        validationResult.IsValid
            ? Result<Unit>.Success(Unit.Value)
            : Result<Unit>.Failure(
                Error.Validation(validationResult.Errors.Select(e => e.ErrorMessage).ToArray())
            );
}
