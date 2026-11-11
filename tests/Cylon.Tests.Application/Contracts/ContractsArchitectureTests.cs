using System.Reflection;
using Cylon.Application.Contracts.WorkActors;
using Cylon.Application.Contracts.WorkExecutions;
using Cylon.Application.Contracts.Knowledge;
using Cylon.Application.Contracts.WorkItems;
using Cylon.Application.Contracts.WorkReviews;
using Cylon.Application.Contracts.Plans;
using Cylon.Application.WorkItems;
using Xin.Libs.Framework;

namespace Cylon.Tests.Application.Contracts;

public sealed class ContractsArchitectureTests
{
    private static readonly Assembly Contracts = typeof(CreateWorkItemCommand).Assembly;

    [Fact]
    public void AssemblyDependencies_ExcludeImplementationLayersTransitively()
    {
        var visited = new HashSet<string>();
        Visit(Contracts);

        void Visit(Assembly assembly)
        {
            if (!visited.Add(assembly.FullName!))
                return;
            Assert.DoesNotContain(assembly.GetName().Name,
                new[] { "Cylon.Domain", "Cylon.Application", "Cylon.Infrastructure" });
            foreach (var reference in assembly.GetReferencedAssemblies())
                Visit(Assembly.Load(reference));
        }
    }

    [Fact]
    public void PublicMemberGraph_UsesOnlyContractsFrameworkAndBclTypes()
    {
        foreach (var type in Contracts.GetExportedTypes())
        {
            AssertPermitted(type.BaseType);
            foreach (var contract in type.GetInterfaces())
                AssertPermitted(contract);
            foreach (var property in type.GetProperties())
                AssertPermitted(property.PropertyType);
            foreach (var field in type.GetFields())
                AssertPermitted(field.FieldType);
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                AssertPermitted(method.ReturnType);
                foreach (var parameter in method.GetParameters())
                    AssertPermitted(parameter.ParameterType);
            }
            foreach (var constructor in type.GetConstructors())
                foreach (var parameter in constructor.GetParameters())
                    AssertPermitted(parameter.ParameterType);
        }
    }

    [Fact]
    public void KnownMessagesAndResponses_LiveInContracts()
    {
        Type[] messages =
        [
            typeof(CreateWorkItemCommand), typeof(CancelWorkItemCommand), typeof(MarkWorkItemReadyCommand),
            typeof(UnblockWorkItemCommand),
            typeof(SetWorkItemDependenciesCommand), typeof(SetWorkItemVerificationCriteriaCommand),
            typeof(DecomposeWorkItemCommand), typeof(GetWorkItemQuery), typeof(ListWorkItemsQuery),
            typeof(CreateWorkActorCommand), typeof(CreateAgentProfileCommand),
            typeof(GetWorkActorQuery), typeof(EnsureDefaultHumanCommand),
            typeof(StartWorkExecutionCommand), typeof(CompleteWorkExecutionCommand),
            typeof(GetWorkExecutionHistoryQuery), typeof(GetWorkReviewHistoryQuery),
            typeof(RecordSuccessfulWorkReviewCommand), typeof(RecordFailedWorkReviewCommand),
            typeof(RecordFailedWorkReviewAndDecomposeCommand),
            typeof(ImportKnowledgeCommand), typeof(PreviewKnowledgeImportCommand),
            typeof(GetKnowledgeImportCommand), typeof(ApplyKnowledgeImportCommand), typeof(GetKnowledgeDocumentQuery),
            typeof(ListKnowledgeDocumentsQuery), typeof(SearchKnowledgeQuery),
            typeof(GetKnowledgeRelationshipsQuery), typeof(GetKnowledgeRelationshipHistoryQuery),
            typeof(GetKnowledgeSourceImpactQuery), typeof(GetKnowledgeHistoryQuery),
            typeof(GetKnowledgePathQuery), typeof(GetKnowledgeSharedSourcesQuery),
            typeof(CreateKnowledgeConceptCommand), typeof(UpdateKnowledgeConceptCommand),
            typeof(MoveKnowledgeConceptCommand),
            typeof(CreatePlanCommand), typeof(SetPlanTitleCommand), typeof(SetPlanBodyCommand),
            typeof(AddPlanChecklistItemCommand), typeof(EditPlanChecklistItemCommand),
            typeof(RemovePlanChecklistItemCommand), typeof(ReorderPlanChecklistCommand),
            typeof(SetPlanChecklistItemCheckedCommand), typeof(AgreePlanCommand),
            typeof(WithdrawPlanAgreementCommand), typeof(ClosePlanCommand), typeof(AbandonPlanCommand),
            typeof(GetPlanQuery), typeof(ListPlansQuery)
        ];
        Assert.Equal(messages.OrderBy(type => type.FullName),
            Contracts.GetExportedTypes().Where(IsMessage).OrderBy(type => type.FullName));
        foreach (var message in messages)
        {
            Assert.Same(Contracts, message.Assembly);
            var response = Assert.Single(message.GetInterfaces(), IsMessageInterface).GetGenericArguments()[0];
            AssertPermitted(response);
            var responseValue = response.HasElementType ? response.GetElementType()!
                : response.IsGenericType ? response.GetGenericArguments()[0] : response;
            Assert.Same(Contracts, responseValue.Assembly);
        }
        Assert.DoesNotContain(typeof(CreateWorkItemHandler).Assembly.GetExportedTypes(), IsMessage);
    }

    private static bool IsMessage(Type type) => type.GetInterfaces().Any(IsMessageInterface);

    private static bool IsMessageInterface(Type type) =>
        type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(ICommand<>)
            || type.GetGenericTypeDefinition() == typeof(IQuery<>));

    private static void AssertPermitted(Type? type)
    {
        if (type is null || type.IsGenericParameter)
            return;
        if (type.HasElementType)
        {
            AssertPermitted(type.GetElementType());
            return;
        }
        var assembly = type.Assembly.GetName().Name!;
        Assert.True(type.Assembly == Contracts || assembly is "Xin.Libs.Framework" or "Xin.Libs.Results"
            or "System.Private.CoreLib" or "mscorlib" or "netstandard" || assembly.StartsWith("System."),
            $"The public contract graph contains {type.FullName} from {assembly}.");
        foreach (var argument in type.GetGenericArguments())
            AssertPermitted(argument);
    }
}
