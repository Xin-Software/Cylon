namespace Cylon.Application.Knowledge;

public static class KnowledgeVectorSimilarity
{
    public static double ComputeCosineSimilarity(
        IReadOnlyList<float> left,
        IReadOnlyList<float> right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        if (left.Count == 0 || left.Count != right.Count)
            throw new ArgumentException("Knowledge vectors must have matching, nonempty dimensions.");

        double dot = 0;
        double leftMagnitude = 0;
        double rightMagnitude = 0;
        for (var index = 0; index < left.Count; index++)
        {
            var leftValue = left[index];
            var rightValue = right[index];
            if (!float.IsFinite(leftValue) || !float.IsFinite(rightValue))
                throw new ArgumentException("Knowledge vectors must contain finite values.");

            var leftComponent = (double)leftValue;
            var rightComponent = (double)rightValue;
            dot += leftComponent * rightComponent;
            leftMagnitude += leftComponent * leftComponent;
            rightMagnitude += rightComponent * rightComponent;
        }

        if (leftMagnitude == 0 || rightMagnitude == 0)
            throw new ArgumentException("Knowledge vectors must not have zero magnitude.");

        return dot / (Math.Sqrt(leftMagnitude) * Math.Sqrt(rightMagnitude));
    }
}
