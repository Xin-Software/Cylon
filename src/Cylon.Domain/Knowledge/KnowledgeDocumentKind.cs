namespace Cylon.Domain.Knowledge;

public enum KnowledgeDocumentKind
{
    Concept = 10,
    Index = 20,
    Log = 30,
    Source = 40
}

public enum KnowledgeDocumentLifecycle
{
    Draft = 10,
    Stable = 20,
    Deprecated = 30
}
