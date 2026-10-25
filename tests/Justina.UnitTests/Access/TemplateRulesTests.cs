using System.Collections;
using System.Reflection;
using System.Runtime.ExceptionServices;

namespace Justina.UnitTests.Access;

/// <summary>
/// T022 API proposal exercised by these tests: public ContractTemplate and
/// OpinionTemplate types in Justina.Api.Features.Access, each with Create,
/// AddDraftVersion, ApproveVersion, Deactivate, CanSelect, Revision, and Versions.
/// A version exposes Number, ServiceKey, TypeKey, and ContentReference. Reflection
/// keeps this tests-first draft compilable while T022 defines the persistence model.
/// </summary>
public sealed class TemplateRulesTests
{
    private static readonly Assembly ApiAssembly = Assembly.Load("Justina.Api");

    private static readonly DateTimeOffset Now = new(2026, 10, 21, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("ContractTemplate")]
    [InlineData("OpinionTemplate")]
    public void Approved_content_changes_create_a_new_immutable_version(string templateTypeName)
    {
        var template = CreateTemplate(templateTypeName);
        var firstVersion = AddDraftVersion(
            template,
            serviceKey: "consultoria",
            typeKey: "padrao",
            contentReference: "private/templates/v1",
            createdAt: Now);

        Assert.Equal(1, Convert.ToInt32(Read(firstVersion, "Number")));
        Assert.False(CanSelect(template, versionNumber: 1));

        CallVoid(template, "ApproveVersion", 1, Guid.NewGuid(), Now.AddMinutes(1));
        Assert.True(CanSelect(template, versionNumber: 1));

        var secondVersion = AddDraftVersion(
            template,
            serviceKey: "consultoria",
            typeKey: "personalizado",
            contentReference: "private/templates/v2",
            createdAt: Now.AddMinutes(2));

        Assert.Equal(2, Convert.ToInt32(Read(secondVersion, "Number")));
        Assert.Equal("padrao", Read(firstVersion, "TypeKey"));
        Assert.Equal("private/templates/v1", Read(firstVersion, "ContentReference"));
        Assert.True(CanSelect(template, versionNumber: 1));
        Assert.False(CanSelect(template, versionNumber: 2));
        Assert.Equal(3, Convert.ToInt64(Read(template, "Revision")));
    }

    [Theory]
    [InlineData("ContractTemplate")]
    [InlineData("OpinionTemplate")]
    public void Deactivation_blocks_future_selection_and_preserves_version_history(string templateTypeName)
    {
        var template = CreateTemplate(templateTypeName);
        var approvedVersion = AddDraftVersion(
            template,
            serviceKey: "consultoria",
            typeKey: "padrao",
            contentReference: "private/templates/v1",
            createdAt: Now);
        CallVoid(template, "ApproveVersion", 1, Guid.NewGuid(), Now.AddMinutes(1));

        Assert.True(CanSelect(template, versionNumber: 1));
        Assert.True(Convert.ToBoolean(Read(template, "IsActive")));
        var revisionBeforeDeactivation = Convert.ToInt64(Read(template, "Revision"));

        CallVoid(template, "Deactivate");

        Assert.False(Convert.ToBoolean(Read(template, "IsActive")));
        Assert.False(CanSelect(template, versionNumber: 1));
        Assert.Equal(revisionBeforeDeactivation + 1, Convert.ToInt64(Read(template, "Revision")));
        Assert.Contains(
            ReadObjects(template, "Versions"),
            version => Convert.ToInt32(Read(version, "Number")) == 1);
        Assert.Equal("private/templates/v1", Read(approvedVersion, "ContentReference"));
    }

    private static object CreateTemplate(string simpleName) =>
        CallStatic(
            TemplateType(simpleName),
            "Create",
            Guid.NewGuid(),
            simpleName == "ContractTemplate" ? "Modelo de contrato" : "Modelo de parecer");

    private static object AddDraftVersion(
        object template,
        string serviceKey,
        string typeKey,
        string contentReference,
        DateTimeOffset createdAt) =>
        Call(
            template,
            "AddDraftVersion",
            serviceKey,
            typeKey,
            contentReference,
            Guid.NewGuid(),
            createdAt)
        ?? throw new InvalidOperationException("AddDraftVersion must return the created version.");

    private static bool CanSelect(object template, int versionNumber) =>
        Convert.ToBoolean(Call(template, "CanSelect", versionNumber));

    private static Type TemplateType(string simpleName) =>
        ApiAssembly.GetType($"Justina.Api.Features.Access.{simpleName}")
        ?? throw new InvalidOperationException(
            $"T022 must add the template rule type 'Justina.Api.Features.Access.{simpleName}'.");

    private static object? Read(object owner, string propertyName)
    {
        var property = owner.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public)
            ?? throw new InvalidOperationException($"Expected public property {owner.GetType().FullName}.{propertyName}.");
        return property.GetValue(owner);
    }

    private static IReadOnlyList<object> ReadObjects(object owner, string propertyName)
    {
        if (Read(owner, propertyName) is not IEnumerable enumerable)
        {
            throw new InvalidOperationException($"{owner.GetType().FullName}.{propertyName} must be enumerable.");
        }

        return enumerable.Cast<object>().ToArray();
    }

    private static object CallStatic(Type type, string methodName, params object?[] arguments) =>
        CallCore(type, null, methodName, arguments)
        ?? throw new InvalidOperationException($"{type.FullName}.{methodName} must return a value.");

    private static object? Call(object target, string methodName, params object?[] arguments) =>
        CallCore(target.GetType(), target, methodName, arguments);

    private static void CallVoid(object target, string methodName, params object?[] arguments) =>
        _ = Call(target, methodName, arguments);

    private static object? CallCore(Type type, object? target, string methodName, object?[] arguments)
    {
        var methods = type.GetMethods(BindingFlags.Public | (target is null ? BindingFlags.Static : BindingFlags.Instance))
            .Where(method => method.Name == methodName && Accepts(method.GetParameters(), arguments))
            .ToArray();
        if (methods.Length != 1)
        {
            throw new InvalidOperationException(
                $"Expected one public method {type.FullName}.{methodName} with {arguments.Length} arguments; found {methods.Length}.");
        }

        return InvokeUnwrapped(() => methods[0].Invoke(target, arguments));
    }

    private static bool Accepts(ParameterInfo[] parameters, object?[] arguments) =>
        parameters.Length == arguments.Length
        && parameters.Select((parameter, index) => (parameter, argument: arguments[index])).All(pair =>
            pair.argument is null
                ? !pair.parameter.ParameterType.IsValueType
                    || Nullable.GetUnderlyingType(pair.parameter.ParameterType) is not null
                : pair.parameter.ParameterType.IsInstanceOfType(pair.argument));

    private static object? InvokeUnwrapped(Func<object?> invocation)
    {
        try
        {
            return invocation();
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }
}
