namespace Xin.Libs.Results;

public static class DecisionExtensions
{
    extension(Decision decision)
    {
        public bool IsDeniedGetReason(out string reason)
        {
            if (decision.IsDenied)
            {
                reason = decision.Reason ?? "No reason provided.";
                return true;
            }

            reason = string.Empty;
            return false;
        }

        public Result<T> ToFailedResult<T>()
        {
            if (decision.IsAllowed)
                throw new InvalidOperationException(
                    "Cannot convert an allowed decision to a failed result."
                );
            return Result<T>.Failure(
                Error.Business(decision.Reason ?? "Action denied without a reason.")
            );
        }
    }
}
