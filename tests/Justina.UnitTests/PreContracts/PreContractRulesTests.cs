using System.Collections;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Justina.Api.Features.Access;
using Justina.Api.Features.PreContracts;

namespace Justina.UnitTests.PreContracts;

/// <summary>
/// T044 test-first contract for PreContracts. The service/type keys and template
/// content below are synthetic values used only to exercise generic selection
/// mechanics; they are not an approved compatibility matrix or contract policy.
/// Reflection keeps this project buildable until T045/T049 add the feature API.
/// </summary>
public sealed class PreContractRulesTests
{
    private static readonly Assembly ApiAssembly = typeof(ContractTemplate).Assembly;
    private static readonly DateTimeOffset Now = new(2026, 10, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Unapproved_compatibility_matrix_fails_closed_even_with_a_synthetic_matching_template()
    {
        var matching = CreateTemplate("service-under-test", "type-under-test", active: true, approved: true);

        var selected = FindCompatibleTemplates(
            [matching],
            serviceKey: "service-under-test",
            typeKey: "type-under-test",
            compatibilityMatrixApproved: false);

        Assert.Empty(selected);
        Assert.False(CanGenerateAutomatically(
            compatibilityMatrixApproved: false,
            templateActive: true,
            versionApproved: true,
            allUsedFieldsConfirmed: true,
            hasGeneratePreContractPermission: true));
    }

    [Fact]
    public async Task Production_compatibility_policy_denies_every_pair_by_default()
    {
        var policy = new FailClosedPreContractCompatibilityPolicy();

        Assert.False(await policy.IsApprovedAsync(
            "service-under-test",
            "type-under-test",
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Synthetic_approved_matrix_selects_only_active_approved_compatible_models()
    {
        var matchingApproved = CreateTemplate("service-under-test", "type-under-test", active: true, approved: true);
        var matchingDraft = CreateTemplate("service-under-test", "type-under-test", active: true, approved: false);
        var matchingInactive = CreateTemplate("service-under-test", "type-under-test", active: false, approved: true);
        var unrelatedApproved = CreateTemplate("other-service-under-test", "type-under-test", active: true, approved: true);

        var selected = FindCompatibleTemplates(
            [matchingApproved, matchingDraft, matchingInactive, unrelatedApproved],
            serviceKey: "service-under-test",
            typeKey: "type-under-test",
            compatibilityMatrixApproved: true);

        Assert.Single(selected);
        Assert.Equal(matchingApproved.Id, selected[0].Id);
    }

    [Fact]
    public void Multiple_synthetic_compatible_models_remain_ambiguous_and_cannot_generate_automatically()
    {
        var first = CreateTemplate("service-under-test", "type-under-test", active: true, approved: true);
        var second = CreateTemplate("service-under-test", "type-under-test", active: true, approved: true);

        var selected = FindCompatibleTemplates(
            [first, second],
            serviceKey: "service-under-test",
            typeKey: "type-under-test",
            compatibilityMatrixApproved: true);

        Assert.Equal(2, selected.Count);
        Assert.False(CanGenerateAutomatically(
            compatibilityMatrixApproved: true,
            templateActive: true,
            versionApproved: true,
            allUsedFieldsConfirmed: true,
            hasGeneratePreContractPermission: true,
            uniqueTemplateSelected: false));
    }

    [Fact]
    public void No_synthetic_compatible_model_fails_closed_even_when_the_test_matrix_is_approved()
    {
        var unrelatedApproved = CreateTemplate("other-service-under-test", "type-under-test", active: true, approved: true);

        var selected = FindCompatibleTemplates(
            [unrelatedApproved],
            serviceKey: "service-under-test",
            typeKey: "type-under-test",
            compatibilityMatrixApproved: true);

        Assert.Empty(selected);
        Assert.False(CanGenerateAutomatically(
            compatibilityMatrixApproved: true,
            templateActive: true,
            versionApproved: true,
            allUsedFieldsConfirmed: true,
            hasGeneratePreContractPermission: true,
            uniqueTemplateSelected: false));
    }

    [Fact]
    public void Only_confirmed_inputs_and_the_specific_precontract_AI_permission_allow_generation()
    {
        Assert.True(CanGenerateAutomatically(
            compatibilityMatrixApproved: true,
            templateActive: true,
            versionApproved: true,
            allUsedFieldsConfirmed: true,
            hasGeneratePreContractPermission: true));

        Assert.False(CanGenerateAutomatically(
            compatibilityMatrixApproved: true,
            templateActive: true,
            versionApproved: true,
            allUsedFieldsConfirmed: false,
            hasGeneratePreContractPermission: true));
        Assert.False(CanGenerateAutomatically(
            compatibilityMatrixApproved: true,
            templateActive: true,
            versionApproved: true,
            allUsedFieldsConfirmed: true,
            hasGeneratePreContractPermission: false));
        Assert.False(CanGenerateAutomatically(
            compatibilityMatrixApproved: true,
            templateActive: false,
            versionApproved: true,
            allUsedFieldsConfirmed: true,
            hasGeneratePreContractPermission: true));
        Assert.False(CanGenerateAutomatically(
            compatibilityMatrixApproved: true,
            templateActive: true,
            versionApproved: false,
            allUsedFieldsConfirmed: true,
            hasGeneratePreContractPermission: true));
    }

    [Theory]
    [InlineData("generated", true)]
    [InlineData("pending", false)]
    [InlineData("processing", false)]
    [InlineData("reviewed", false)]
    [InlineData("approved", false)]
    [InlineData("complete", false)]
    [InlineData("signed", false)]
    public void Initial_precontract_artifact_state_is_only_generated(string state, bool expected)
    {
        Assert.Equal(expected, Convert.ToBoolean(CallStatic(RulesType(), "IsArtifactState", state)));
    }

    private static ContractTemplate CreateTemplate(string service, string type, bool active, bool approved)
    {
        var template = ContractTemplate.Create(Guid.NewGuid(), $"Synthetic template {Guid.NewGuid():N}");
        var version = template.AddDraftVersion(
            service,
            type,
            "synthetic-template://content-under-test",
            Guid.NewGuid(),
            Now);
        if (approved)
        {
            template.ApproveVersion(version.Number, Guid.NewGuid(), Now.AddMinutes(1));
        }

        if (!active)
        {
            template.Deactivate();
        }

        return template;
    }

    private static IReadOnlyList<TemplateRules> FindCompatibleTemplates(
        IEnumerable<TemplateRules> templates,
        string serviceKey,
        string typeKey,
        bool compatibilityMatrixApproved)
    {
        var result = CallStatic(
            RulesType(),
            "FindCompatibleTemplates",
            templates,
            serviceKey,
            typeKey,
            compatibilityMatrixApproved);
        return ReadObjects(result).Cast<TemplateRules>().ToArray();
    }

    private static bool CanGenerateAutomatically(
        bool compatibilityMatrixApproved,
        bool templateActive,
        bool versionApproved,
        bool allUsedFieldsConfirmed,
        bool hasGeneratePreContractPermission,
        bool uniqueTemplateSelected = true) =>
        Convert.ToBoolean(CallStatic(
            RulesType(),
            "CanGenerateAutomatically",
            compatibilityMatrixApproved,
            templateActive,
            versionApproved,
            allUsedFieldsConfirmed,
            hasGeneratePreContractPermission,
            uniqueTemplateSelected));

    private static Type RulesType() =>
        ApiAssembly.GetType("Justina.Api.Features.PreContracts.PreContractRules")
        ?? throw new InvalidOperationException(
            "T045/T049 must add Justina.Api.Features.PreContracts.PreContractRules for the T044 tests-first contract.");

    private static object CallStatic(Type owner, string methodName, params object?[] arguments) =>
        Invoke(owner, null, methodName, BindingFlags.Public | BindingFlags.Static, arguments)
        ?? throw new InvalidOperationException($"T044 expects {owner.FullName}.{methodName} to return a value.");

    private static object? Invoke(
        Type owner,
        object? target,
        string methodName,
        BindingFlags bindingFlags,
        object?[] arguments)
    {
        var method = owner.GetMethods(bindingFlags)
            .Where(candidate => candidate.Name == methodName && candidate.GetParameters().Length == arguments.Length)
            .SingleOrDefault(candidate => ParametersAccept(candidate.GetParameters(), arguments));
        if (method is null)
        {
            throw new InvalidOperationException(
                $"T044 expects {owner.FullName}.{methodName} with {arguments.Length} compatible parameters.");
        }

        try
        {
            return method.Invoke(target, arguments);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }

    private static bool ParametersAccept(ParameterInfo[] parameters, object?[] arguments) =>
        parameters.Zip(arguments).All(pair =>
            pair.Second is null
                ? !pair.First.ParameterType.IsValueType
                    || Nullable.GetUnderlyingType(pair.First.ParameterType) is not null
                : pair.First.ParameterType.IsInstanceOfType(pair.Second)
                    || Nullable.GetUnderlyingType(pair.First.ParameterType)?.IsInstanceOfType(pair.Second) == true);

    private static IReadOnlyList<object> ReadObjects(object owner) =>
        owner is IEnumerable enumerable
            ? enumerable.Cast<object>().ToArray()
            : throw new InvalidOperationException($"T044 expects {owner.GetType().FullName} to be enumerable.");
}
