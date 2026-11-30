using System.Reflection;
using Cylon.Domain.Knowledge;
using Cylon.Domain.Plans;
using Cylon.Domain.Projects;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Cylon.Domain.WorkReviews;
using FluentValidation;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain;

public sealed class DomainArchitectureTests
{
    private static readonly Type[] DomainTypes = typeof(WorkItem).Assembly.GetTypes().Where(type => !type.IsNested).ToArray();

    [Fact]
    public void DomainObjectsWithIdentityHaveExactlyOneMarker()
    {
        Type[] roots =
        [
            typeof(AgentProfile), typeof(KnowledgeDocument), typeof(Plan), typeof(Project), typeof(WorkActor),
            typeof(WorkExecution), typeof(WorkItem), typeof(WorkReview)
        ];
        Type[] entities =
        [
            typeof(KnowledgeAlias), typeof(KnowledgeRelationship), typeof(PlanChecklistItem),
            typeof(VerificationCriterion)
        ];

        Assert.Empty(typeof(IAggregateRoot).GetMembers());
        Assert.Empty(typeof(IEntity).GetMembers());
        Assert.Empty(typeof(IAggregateRoot).GetInterfaces());
        Assert.Empty(typeof(IEntity).GetInterfaces());

        // The child specification carries a proposed identity into a domain operation.
        var identityTypes = DomainTypes.Where(type => type != typeof(WorkItemChildSpecification)
            && type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Any(property => IsIdentity(type, property)));

        Assert.Equal(
            roots.Concat(entities).OrderBy(type => type.FullName),
            identityTypes.OrderBy(type => type.FullName));
        Assert.Equal(
            roots.OrderBy(type => type.FullName),
            DomainTypes.Where(typeof(IAggregateRoot).IsAssignableFrom).OrderBy(type => type.FullName));
        Assert.Equal(
            entities.OrderBy(type => type.FullName),
            DomainTypes.Where(typeof(IEntity).IsAssignableFrom).OrderBy(type => type.FullName));
    }

    [Fact]
    public void MarkedTypesHaveAValidatorAndUseFactoryConstruction()
    {
        foreach (var type in DomainTypes.Where(IsMarked))
        {
            var scopedTypes = NestedTypes(type).Prepend(type).ToArray();
            var validators = scopedTypes.SelectMany(candidate => candidate.GetInterfaces())
                .Where(contract => contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IValidator<>))
                .Select(contract => contract.GetGenericArguments()[0]);

            Assert.Contains(validators, scopedTypes.Contains);
            Assert.Empty(type.GetConstructors());
            Assert.Contains(type.GetMethods(BindingFlags.Public | BindingFlags.Static),
                method => method.ReturnType == typeof(Result<>).MakeGenericType(type));
        }
    }

    [Fact]
    public void DomainFactoriesAndMutationOperationsUseSharedResult()
    {
        var methods = DomainTypes.SelectMany(type => type.GetMethods(DeclaredPublicStaticMembers))
            .Where(method => method.Name == "New"
                || method.IsDefined(typeof(System.Runtime.CompilerServices.ExtensionAttribute))
                || method.DeclaringType!.Name.EndsWith("Mutations", StringComparison.Ordinal)
                || method.DeclaringType.Name.EndsWith("Operations", StringComparison.Ordinal));

        foreach (var method in methods)
            Assert.True(method.ReturnType.IsGenericType && method.ReturnType.GetGenericTypeDefinition() == typeof(Result<>),
                $"{method.DeclaringType!.FullName}.{method.Name} must return Xin.Libs.Results.Result<T>.");
    }

    private static bool IsIdentity(Type owner, PropertyInfo property) =>
        (property.Name == "Id" || property.PropertyType.Name == owner.Name + "Id")
        && (property.PropertyType == typeof(Guid)
            || property.PropertyType.GetProperty("Value")?.PropertyType == typeof(Guid));

    private static bool IsMarked(Type type) =>
        typeof(IAggregateRoot).IsAssignableFrom(type) || typeof(IEntity).IsAssignableFrom(type);

    private static IEnumerable<Type> NestedTypes(Type type)
    {
        foreach (var nested in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
        {
            yield return nested;
            foreach (var descendant in NestedTypes(nested))
                yield return descendant;
        }
    }

    private const BindingFlags DeclaredPublicStaticMembers =
        BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly;
}
