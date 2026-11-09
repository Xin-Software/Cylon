using Cylon.Application.Knowledge;

namespace Cylon.Tests.Application.Knowledge;

public sealed class KnowledgeVectorSimilarityTests
{
    [Fact]
    public void ComputeCosineSimilarity_WithMatchingDirections_ReturnsOne()
    {
        var similarity = KnowledgeVectorSimilarity.ComputeCosineSimilarity([1, 2], [2, 4]);

        Assert.Equal(1d, similarity, 12);
    }

    [Fact]
    public void ComputeCosineSimilarity_WithOppositeDirections_ReturnsNegativeOne()
    {
        var similarity = KnowledgeVectorSimilarity.ComputeCosineSimilarity([1, 2], [-2, -4]);

        Assert.Equal(-1d, similarity, 12);
    }

    [Fact]
    public void ComputeCosineSimilarity_WithDifferentDimensions_Throws()
    {
        Assert.Throws<ArgumentException>(() =>
            KnowledgeVectorSimilarity.ComputeCosineSimilarity([1, 2], [1]));
    }
}
