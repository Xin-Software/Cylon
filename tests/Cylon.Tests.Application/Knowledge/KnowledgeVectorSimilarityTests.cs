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

    [Fact]
    public void ComputeCosineSimilarity_WithLargeFiniteComponents_ReturnsOne()
    {
        var similarity = KnowledgeVectorSimilarity.ComputeCosineSimilarity(
            [1e20f, 2e20f],
            [2e20f, 4e20f]);

        Assert.Equal(1d, similarity, 12);
    }

    [Fact]
    public void ComputeCosineSimilarity_WithSmallFiniteComponents_ReturnsOne()
    {
        var similarity = KnowledgeVectorSimilarity.ComputeCosineSimilarity(
            [1e-25f, 2e-25f],
            [2e-25f, 4e-25f]);

        Assert.Equal(1d, similarity, 12);
    }
}
