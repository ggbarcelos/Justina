using System.Collections;
using System.Reflection;
using System.Runtime.ExceptionServices;

namespace Justina.UnitTests.Access;

/// <summary>
/// T017 public API proposal exercised by these tests:
/// PartnerAddress; Partner.CreateIndividual/CreateCompany; PartnerScope.Create;
/// PartnerContact.Create (pending by default, with its own partner/name/email);
/// PermissionGrant(module, resource, action);
/// PermissionAdjustment(grant, isGranted); AccessLevelDefinition.Create/AddVersion;
/// ContactAccessAssignment.Create/Revise with SelectedLevelVersion, SnapshotGrants,
/// VisibleMenus, AccessRevision, and Allows(resource, action).
/// Reflection keeps this tests-first draft compilable while T017 defines the contract.
/// </summary>
public sealed class AdministrationRulesTests
{
    private static readonly Assembly AdminCoreAssembly = Assembly.Load("Justina.AdminCore");

    [Fact]
    public void Partner_identity_keeps_pf_and_pj_documents_distinct_and_contacts_individual()
    {
        var emptyScope = CreatePartnerScope();
        var address = Construct(
            DomainType("PartnerAddress"),
            "Av. Paulista, 1000",
            "São Paulo",
            "SP");
        var individualId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var individual = CallStatic(
            DomainType("Partner"),
            "CreateIndividual",
            individualId,
            "Ana Costa",
            "52998224725",
            address,
            emptyScope);
        var company = CallStatic(
            DomainType("Partner"),
            "CreateCompany",
            companyId,
            "Costa Consultoria Ltda.",
            "11222333000181",
            address,
            emptyScope);

        Assert.Equal("Individual", Read(individual, "Kind")?.ToString());
        Assert.Equal("52998224725", Read(individual, "Cpf"));
        Assert.Null(Read(individual, "Cnpj"));
        Assert.Equal("Company", Read(company, "Kind")?.ToString());
        Assert.Equal("11222333000181", Read(company, "Cnpj"));
        Assert.Null(Read(company, "Cpf"));

        var contactType = DomainType("PartnerContact");
        var firstContact = CallStatic(
            contactType,
            "Create",
            Guid.NewGuid(),
            companyId,
            "Marina Costa",
            "marina@example.test");
        var secondContact = CallStatic(
            contactType,
            "Create",
            Guid.NewGuid(),
            companyId,
            "Rafael Costa",
            "rafael@example.test");

        Assert.NotEqual(Read(firstContact, "Id"), Read(secondContact, "Id"));
        Assert.Equal(companyId, Read(firstContact, "PartnerId"));
        Assert.Equal(companyId, Read(secondContact, "PartnerId"));
        Assert.NotEqual(Read(firstContact, "Email"), Read(secondContact, "Email"));
        Assert.Equal("Pending", Read(firstContact, "State")?.ToString());
    }

    [Fact]
    public void Contact_requires_a_partner_link_name_and_email()
    {
        var contactType = DomainType("PartnerContact");

        AssertRejected(contactType, "Create", Guid.NewGuid(), Guid.Empty, "Marina Costa", "marina@example.test");
        AssertRejected(contactType, "Create", Guid.NewGuid(), Guid.NewGuid(), " ", "marina@example.test");
        AssertRejected(contactType, "Create", Guid.NewGuid(), Guid.NewGuid(), "Marina Costa", " ");
    }

    [Fact]
    public void Reusable_level_is_snapshotted_until_contact_is_explicitly_revised()
    {
        var view = Grant("attendance", "attendance", "view");
        var manage = Grant("attendance", "attendance", "manage");
        var ceiling = CreatePartnerScope(view, manage);
        var definition = CallStatic(
            DomainType("AccessLevelDefinition"),
            "Create",
            Guid.NewGuid(),
            "Operacional");
        var firstLevelVersion = Call(
            definition,
            "AddVersion",
            Grants(view),
            Strings("attendances"));
        var partnerId = Guid.NewGuid();
        var contact = CreateContact(partnerId, "Marina Costa", "marina@example.test");
        var otherContact = CreateContact(partnerId, "Rafael Costa", "rafael@example.test");
        var assignment = CreateAssignment(contact, firstLevelVersion, ceiling);
        var otherAssignment = CreateAssignment(otherContact, firstLevelVersion, ceiling);

        var secondLevelVersion = Call(
            definition,
            "AddVersion",
            Grants(view, manage),
            Strings("attendances", "administration"));

        Assert.Equal(1, Convert.ToInt32(Read(firstLevelVersion, "Version")));
        Assert.Equal(2, Convert.ToInt32(Read(secondLevelVersion, "Version")));
        Assert.Equal(1, Convert.ToInt32(Read(Read(assignment, "SelectedLevelVersion")!, "Version")));
        Assert.True(ContainsGrant(assignment, "attendance", "view"));
        Assert.False(ContainsGrant(assignment, "attendance", "manage"));

        var manageAdjustment = Adjustment(manage, isGranted: true);
        var revised = Call(
            assignment,
            "Revise",
            Convert.ToInt64(Read(assignment, "AccessRevision")),
            Adjustments(manageAdjustment),
            Strings("attendances", "administration"));

        Assert.Equal(1, Convert.ToInt64(Read(assignment, "AccessRevision")));
        Assert.Equal(2, Convert.ToInt64(Read(revised, "AccessRevision")));
        Assert.False(ContainsGrant(assignment, "attendance", "manage"));
        Assert.True(ContainsGrant(revised, "attendance", "manage"));
        Assert.False(ContainsGrant(otherAssignment, "attendance", "manage"));
    }

    [Fact]
    public void Per_contact_adjustments_cannot_exceed_the_partner_ceiling()
    {
        var view = Grant("attendance", "attendance", "view");
        var export = Grant("reports", "reports", "export");
        var ceiling = CreatePartnerScope(view);
        var definition = CallStatic(
            DomainType("AccessLevelDefinition"),
            "Create",
            Guid.NewGuid(),
            "Consulta");
        var level = Call(definition, "AddVersion", Grants(view), Strings("attendances"));
        var contact = CreateContact(Guid.NewGuid(), "Marina Costa", "marina@example.test");
        var outOfScopeAdjustment = Adjustment(export, isGranted: true);
        var arguments = new object?[]
        {
            contact,
            level,
            ceiling,
            Adjustments(outOfScopeAdjustment),
            Strings("attendances")
        };
        var createMethod = ResolveMethod(
            DomainType("ContactAccessAssignment"),
            isStatic: true,
            "Create",
            arguments);

        var rejection = Record.Exception(() =>
            InvokeUnwrapped(() => createMethod.Invoke(null, arguments)));

        Assert.NotNull(rejection);
    }

    [Fact]
    public void Visible_menu_does_not_grant_a_resource_action()
    {
        var ceiling = CreatePartnerScope();
        var definition = CallStatic(
            DomainType("AccessLevelDefinition"),
            "Create",
            Guid.NewGuid(),
            "Navegação");
        var level = Call(definition, "AddVersion", Grants(), Strings("attendances"));
        var contact = CreateContact(Guid.NewGuid(), "Marina Costa", "marina@example.test");
        var assignment = CreateAssignment(contact, level, ceiling, visibleMenus: Strings("attendances"));

        Assert.Contains("attendances", ReadStrings(assignment, "VisibleMenus"));
        Assert.False(Convert.ToBoolean(Call(assignment, "Allows", "attendance", "view")));
    }

    [Fact]
    public void Ai_action_grants_are_independent()
    {
        var minutesGeneration = Grant("ai", "workflow", "minutes.generate");
        var preContractGeneration = Grant("ai", "workflow", "precontract.generate");
        var ceiling = CreatePartnerScope(minutesGeneration, preContractGeneration);
        var definition = CallStatic(
            DomainType("AccessLevelDefinition"),
            "Create",
            Guid.NewGuid(),
            "Atas");
        var level = Call(definition, "AddVersion", Grants(minutesGeneration), Strings());
        var contact = CreateContact(Guid.NewGuid(), "Marina Costa", "marina@example.test");
        var assignment = CreateAssignment(contact, level, ceiling);

        Assert.True(Convert.ToBoolean(Call(assignment, "Allows", "workflow", "minutes.generate")));
        Assert.False(Convert.ToBoolean(Call(assignment, "Allows", "workflow", "precontract.generate")));
    }

    [Fact]
    public void Persisted_assignment_restores_identity_revision_grants_and_menus()
    {
        var grant = Grant("leads", "lead", "create");
        var partnerId = Guid.NewGuid();
        var contact = CreateContact(partnerId, "Marina Costa", "marina@example.test");
        var ceiling = CreatePartnerScope(grant);
        var definition = CallStatic(
            DomainType("AccessLevelDefinition"),
            "Create",
            Guid.NewGuid(),
            "Sem permissões iniciais");
        var level = Call(definition, "AddVersion", Grants(), Strings());
        var assignmentId = Guid.NewGuid();
        var restored = CallStatic(
            DomainType("ContactAccessAssignment"),
            "Restore",
            assignmentId,
            Read(contact, "Id"),
            partnerId,
            level,
            ceiling,
            Grants(grant),
            Strings("leads", "meetings"),
            7L);

        Assert.Equal(assignmentId, Read(restored, "Id"));
        Assert.Equal(7L, Read(restored, "AccessRevision"));
        var restoredLevel = Read(restored, "SelectedLevelVersion")!;
        Assert.Equal(Read(level, "DefinitionId"), Read(restoredLevel, "DefinitionId"));
        Assert.Equal(Read(level, "Version"), Read(restoredLevel, "Version"));
        Assert.True(Convert.ToBoolean(Call(restored, "Allows", "leads", "lead", "create")));
        Assert.Equal(new[] { "leads", "meetings" }, ReadStrings(restored, "VisibleMenus"));

        var revised = Call(
            restored,
            "Revise",
            7L,
            Adjustments(Adjustment(grant, isGranted: false)),
            Strings("meetings"));

        Assert.Equal(assignmentId, Read(revised, "Id"));
        Assert.Equal(8L, Read(revised, "AccessRevision"));
        Assert.False(Convert.ToBoolean(Call(revised, "Allows", "leads", "lead", "create")));
        Assert.Equal(new[] { "meetings" }, ReadStrings(revised, "VisibleMenus"));
    }

    private static object CreatePartnerScope(params object[] grants) =>
        CallStatic(DomainType("PartnerScope"), "Create", Grants(grants));

    private static object CreateContact(Guid partnerId, string name, string email) =>
        CallStatic(
            DomainType("PartnerContact"),
            "Create",
            Guid.NewGuid(),
            partnerId,
            name,
            email);

    private static void AssertRejected(Type type, string methodName, params object?[] arguments)
    {
        var method = ResolveMethod(type, isStatic: true, methodName, arguments);
        var rejection = Record.Exception(() => InvokeUnwrapped(() => method.Invoke(null, arguments)));
        Assert.NotNull(rejection);
    }

    private static object CreateAssignment(
        object contact,
        object level,
        object ceiling,
        Array? adjustments = null,
        Array? visibleMenus = null) =>
        CallStatic(
            DomainType("ContactAccessAssignment"),
            "Create",
            contact,
            level,
            ceiling,
            adjustments ?? Adjustments(),
            visibleMenus ?? Strings("attendances"));

    private static object Grant(string module, string resource, string action) =>
        Construct(DomainType("PermissionGrant"), module, resource, action);

    private static object Adjustment(object grant, bool isGranted) =>
        Construct(DomainType("PermissionAdjustment"), grant, isGranted);

    private static Array Grants(params object[] grants) =>
        TypedArray(DomainType("PermissionGrant"), grants);

    private static Array Adjustments(params object[] adjustments) =>
        TypedArray(DomainType("PermissionAdjustment"), adjustments);

    private static string[] Strings(params string[] values) => values;

    private static IReadOnlyList<string> ReadStrings(object owner, string propertyName) =>
        ReadObjects(owner, propertyName).Select(value => value.ToString()!).ToArray();

    private static bool ContainsGrant(object assignment, string resource, string action) =>
        ReadObjects(assignment, "SnapshotGrants").Any(grant =>
            Equals(Read(grant, "ResourceKey"), resource)
            && Equals(Read(grant, "ActionKey"), action));

    private static IReadOnlyList<object> ReadObjects(object owner, string propertyName)
    {
        var value = Read(owner, propertyName);
        if (value is not IEnumerable enumerable)
        {
            throw new InvalidOperationException($"{owner.GetType().FullName}.{propertyName} must be enumerable.");
        }

        return enumerable.Cast<object>().ToArray();
    }

    private static Type DomainType(string simpleName) =>
        AdminCoreAssembly.GetType($"Justina.AdminCore.Administration.{simpleName}")
        ?? throw new InvalidOperationException(
            $"T017 must add the portable AdminCore contract type 'Justina.AdminCore.Administration.{simpleName}'.");

    private static object? Read(object owner, string propertyName) =>
        owner.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public)?.GetValue(owner)
        ?? (owner.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public) is null
            ? throw new InvalidOperationException($"Expected public property {owner.GetType().FullName}.{propertyName}.")
            : null);

    private static object Construct(Type type, params object?[] arguments)
    {
        var constructors = type.GetConstructors(BindingFlags.Instance | BindingFlags.Public)
            .Where(constructor => Accepts(constructor.GetParameters(), arguments))
            .ToArray();
        if (constructors.Length != 1)
        {
            throw new InvalidOperationException(
                $"Expected one public constructor for {type.FullName} with {arguments.Length} arguments; found {constructors.Length}.");
        }

        return InvokeUnwrapped(() => constructors[0].Invoke(arguments))!;
    }

    private static object CallStatic(Type type, string methodName, params object?[] arguments) =>
        CallCore(type, null, methodName, arguments)
        ?? throw new InvalidOperationException($"{type.FullName}.{methodName} must return a value.");

    private static object Call(object target, string methodName, params object?[] arguments) =>
        CallCore(target.GetType(), target, methodName, arguments)
        ?? throw new InvalidOperationException($"{target.GetType().FullName}.{methodName} must return a value.");

    private static object? CallCore(Type type, object? target, string methodName, object?[] arguments)
    {
        var method = ResolveMethod(type, target is null, methodName, arguments);
        return InvokeUnwrapped(() => method.Invoke(target, arguments));
    }

    private static MethodInfo ResolveMethod(Type type, bool isStatic, string methodName, object?[] arguments)
    {
        var methods = type.GetMethods(BindingFlags.Public | (isStatic ? BindingFlags.Static : BindingFlags.Instance))
            .Where(method => method.Name == methodName && Accepts(method.GetParameters(), arguments))
            .ToArray();
        if (methods.Length != 1)
        {
            throw new InvalidOperationException(
                $"Expected one public method {type.FullName}.{methodName} with {arguments.Length} arguments; found {methods.Length}.");
        }

        return methods[0];
    }

    private static bool Accepts(ParameterInfo[] parameters, object?[] arguments) =>
        parameters.Length == arguments.Length
        && parameters.Select((parameter, index) => (parameter, argument: arguments[index])).All(pair =>
            pair.argument is null
                ? !pair.parameter.ParameterType.IsValueType
                    || Nullable.GetUnderlyingType(pair.parameter.ParameterType) is not null
                : pair.parameter.ParameterType.IsInstanceOfType(pair.argument));

    private static Array TypedArray(Type elementType, object[] values)
    {
        var array = Array.CreateInstance(elementType, values.Length);
        for (var index = 0; index < values.Length; index++)
        {
            array.SetValue(values[index], index);
        }

        return array;
    }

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
