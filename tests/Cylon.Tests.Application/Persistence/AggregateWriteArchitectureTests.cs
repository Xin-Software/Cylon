using System.Reflection;
using Cylon.Application.Knowledge;
using Cylon.Application.WorkItems;
using Cylon.Domain.Knowledge;
using Cylon.Domain.Plans;
using Cylon.Domain.WorkItems;
using PersistenceRegistration = Cylon.Infrastructure.ServiceCollectionExtensions;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Tests.Application.Persistence;

public sealed class AggregateWriteArchitectureTests
{
    private static readonly Type[] EntityIds = typeof(WorkItem).Assembly.GetTypes()
        .Where(typeof(IEntity).IsAssignableFrom)
        .Select(entity => entity.GetProperty("Id")!.PropertyType)
        .ToArray();

    [Fact]
    public void SharedStoreConstraintRejectsEntities()
    {
        var constraint = typeof(IStore<,>).GetGenericArguments()[0];
        Assert.Contains(typeof(IAggregateRoot), constraint.GetGenericParameterConstraints());
        Assert.Throws<ArgumentException>(() => typeof(IStore<,>).MakeGenericType(
            typeof(PlanChecklistItem), typeof(PlanChecklistItemId)));
    }

    [Fact]
    public void PersistenceBoundariesDoNotAcceptEntitiesDirectly()
    {
        var assemblies = new[] { typeof(IStore<,>).Assembly, typeof(IKnowledgeCorpusStore).Assembly,
            typeof(PersistenceRegistration).Assembly };
        var interfaces = assemblies.SelectMany(assembly => assembly.GetTypes()).Where(type => type.IsInterface);
        var infrastructure = typeof(PersistenceRegistration).Assembly.GetTypes()
            .Where(type => type.IsClass && !type.IsAbstract && !type.IsNested);

        foreach (var boundary in interfaces.Concat(infrastructure))
        {
            var methods = boundary.GetMethods(BoundaryMembers).Where(method => !method.IsSpecialName
                && (method.IsPublic || method.IsAssembly || method.IsFamilyOrAssembly));

            foreach (var method in methods)
            {
                Assert.False(HasDirectEntityWrite(method),
                    $"{method.DeclaringType!.FullName}.{method.Name} exposes a direct entity write.");
            }

            foreach (var property in boundary.GetProperties(BoundaryMembers))
            {
                if (property.PropertyType.IsGenericType
                    && property.PropertyType.GetGenericTypeDefinition() == typeof(Microsoft.EntityFrameworkCore.DbSet<>))
                    Assert.False(ContainsEntity(property.PropertyType));
            }
        }
    }

    [Fact]
    public void CustomWriteCheckUsesSignatures()
    {
        var methods = typeof(RenamedEntityBoundary).GetMethods();
        Assert.All(methods, method => Assert.True(HasDirectEntityWrite(method)));
    }

    private static bool HasDirectEntityWrite(MethodInfo method)
    {
        var parameters = method.GetParameters();
        return parameters.Any(parameter => ContainsEntity(parameter.ParameterType))
            || (IsUnitResult(method.ReturnType)
                && parameters.Any(parameter => EntityIds.Contains(parameter.ParameterType)));
    }

    private static bool IsUnitResult(Type type) =>
        type == typeof(Result<Unit>) || type == typeof(Task<Result<Unit>>)
        || type == typeof(ValueTask<Result<Unit>>);

    private interface RenamedEntityBoundary
    {
        Task<Result<Unit>> Record(IReadOnlyList<PlanChecklistItem> checklist);
        ValueTask<Result<Unit>> Forget(VerificationCriterionId criterionId);
    }

    private const BindingFlags BoundaryMembers =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    [Fact]
    public void CustomDomainWritesAcceptTheOwningAggregate()
    {
        var hierarchy = typeof(IWorkItemHierarchyStore).GetMethods();
        var add = Assert.Single(hierarchy, method => method.ReturnType == typeof(Result<Unit>));
        Assert.Equal(typeof(WorkItem[]), Assert.Single(add.GetParameters()).ParameterType);

        var mutations = typeof(IKnowledgeCorpusStore).GetMethods().Where(method =>
            method.GetParameters().Any(parameter => parameter.ParameterType == typeof(KnowledgeDocument))).ToArray();
        Assert.Equal(4, mutations.Length);
        Assert.All(mutations, method => Assert.Equal(typeof(KnowledgeDocument), method.GetParameters()[0].ParameterType));
    }

    private static bool ContainsEntity(Type type)
    {
        if (typeof(IEntity).IsAssignableFrom(type))
            return true;
        if (type.HasElementType)
            return ContainsEntity(type.GetElementType()!);
        return type.IsGenericType && type.GetGenericArguments().Any(ContainsEntity);
    }
}
