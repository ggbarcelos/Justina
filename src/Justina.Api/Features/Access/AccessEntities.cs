using Justina.AdminCore.Administration;

namespace Justina.Api.Features.Access;

public static class AdministrativeAudiences
{
    public const string Internal = "internal";
    public const string Partner = "partner";
}

public sealed class PartnerEntity
{
    private PartnerEntity() { }

    public PartnerEntity(
        Guid id,
        string kind,
        string name,
        string? cpf,
        string? cnpj,
        string street,
        string city,
        string state,
        string status,
        long accessRevision,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt)
    {
        Id = id;
        Kind = kind;
        Name = name;
        Cpf = cpf;
        Cnpj = cnpj;
        Street = street;
        City = city;
        State = state;
        Status = status;
        AccessRevision = accessRevision;
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
    }

    public Guid Id { get; private set; }
    public string Kind { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public string? Cpf { get; private set; }
    public string? Cnpj { get; private set; }
    public string Street { get; private set; } = string.Empty;
    public string City { get; private set; } = string.Empty;
    public string State { get; private set; } = string.Empty;
    public string Status { get; private set; } = string.Empty;
    public long AccessRevision { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
}

public sealed class PartnerScopeGrantEntity
{
    private PartnerScopeGrantEntity() { }

    public PartnerScopeGrantEntity(Guid partnerId, string moduleKey, string resourceKey, string actionKey)
    {
        PartnerId = partnerId;
        ModuleKey = moduleKey;
        ResourceKey = resourceKey;
        ActionKey = actionKey;
    }

    public Guid PartnerId { get; private set; }
    public string ModuleKey { get; private set; } = string.Empty;
    public string ResourceKey { get; private set; } = string.Empty;
    public string ActionKey { get; private set; } = string.Empty;
}

public sealed class PartnerContactEntity
{
    private PartnerContactEntity() { }

    public PartnerContactEntity(
        Guid id,
        Guid partnerId,
        string name,
        string normalizedEmail,
        string state,
        long accessRevision,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt)
    {
        Id = id;
        PartnerId = partnerId;
        Name = name;
        NormalizedEmail = normalizedEmail;
        State = state;
        AccessRevision = accessRevision;
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
    }

    public Guid Id { get; private set; }
    public Guid PartnerId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string NormalizedEmail { get; private set; } = string.Empty;
    public string State { get; private set; } = string.Empty;
    public long AccessRevision { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
}

public sealed class PartnerContactStateRevisionEntity
{
    private PartnerContactStateRevisionEntity() { }

    public PartnerContactStateRevisionEntity(
        Guid contactId,
        Guid partnerId,
        long revision,
        string previousState,
        string newState,
        Guid changedByUserId,
        DateTimeOffset changedAt)
    {
        if (contactId == Guid.Empty)
        {
            throw new ArgumentException("Contact ID cannot be empty.", nameof(contactId));
        }

        if (partnerId == Guid.Empty)
        {
            throw new ArgumentException("Partner ID cannot be empty.", nameof(partnerId));
        }

        if (revision < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(revision));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(previousState);
        ArgumentException.ThrowIfNullOrWhiteSpace(newState);
        if (string.Equals(previousState, newState, StringComparison.Ordinal))
        {
            throw new ArgumentException("A contact state revision must record a state transition.", nameof(newState));
        }

        if (changedByUserId == Guid.Empty)
        {
            throw new ArgumentException("Changed-by user ID cannot be empty.", nameof(changedByUserId));
        }

        ContactId = contactId;
        PartnerId = partnerId;
        Revision = revision;
        PreviousState = previousState;
        NewState = newState;
        ChangedByUserId = changedByUserId;
        ChangedAt = changedAt;
    }

    public Guid ContactId { get; private set; }
    public Guid PartnerId { get; private set; }
    public long Revision { get; private set; }
    public string PreviousState { get; private set; } = string.Empty;
    public string NewState { get; private set; } = string.Empty;
    public Guid ChangedByUserId { get; private set; }
    public DateTimeOffset ChangedAt { get; private set; }
}

public sealed class AdminUserEntity
{
    private AdminUserEntity() { }

    public AdminUserEntity(
        Guid id,
        string audience,
        string state,
        Guid? partnerContactId,
        long revision,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt,
        string? displayName = null)
    {
        Id = id;
        Audience = audience;
        State = state;
        PartnerContactId = partnerContactId;
        DisplayName = string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim();
        Revision = revision;
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
    }

    public Guid Id { get; private set; }
    public string Audience { get; private set; } = string.Empty;
    public string State { get; private set; } = string.Empty;
    public Guid? PartnerContactId { get; private set; }
    public string? DisplayName { get; private set; }
    public long Revision { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public void Revise(
        long expectedRevision,
        string? displayName,
        string? state,
        DateTimeOffset updatedAt)
    {
        if (expectedRevision < 1 || Revision != expectedRevision)
        {
            throw new AccessRevisionConflictException(expectedRevision, Revision);
        }

        if (updatedAt < UpdatedAt)
        {
            throw new ArgumentOutOfRangeException(nameof(updatedAt), "An internal user cannot be updated before its current revision.");
        }

        if (displayName is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
            if (displayName.Trim().Length > 256)
            {
                throw new ArgumentException("Name must be at most 256 characters.", nameof(displayName));
            }

            DisplayName = displayName.Trim();
        }

        if (state is not null)
        {
            if (state is not ("pending" or "invited" or "active" or "blocked"))
            {
                throw new ArgumentException("The internal user state is invalid.", nameof(state));
            }

            if (!string.Equals(state, State, StringComparison.Ordinal)
                && (State is not ("active" or "blocked") || state is not ("active" or "blocked")))
            {
                throw new InvalidOperationException(
                    "Only an activated internal user can transition between active and blocked states.");
            }

            State = state;
        }

        Revision = checked(Revision + 1);
        UpdatedAt = updatedAt;
    }
}

public sealed class AccessLevelDefinitionEntity
{
    private AccessLevelDefinitionEntity() { }

    public AccessLevelDefinitionEntity(
        Guid id,
        string name,
        bool isActive,
        long revision,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt)
    {
        Id = id;
        Name = name;
        IsActive = isActive;
        Revision = revision;
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
    }

    public Guid Id { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public bool IsActive { get; private set; }
    public long Revision { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
}

public sealed class AccessLevelVersionEntity
{
    private AccessLevelVersionEntity() { }

    public AccessLevelVersionEntity(Guid id, Guid definitionId, int version, Guid? createdByUserId, DateTimeOffset createdAt)
    {
        Id = id;
        DefinitionId = definitionId;
        Version = version;
        CreatedByUserId = createdByUserId;
        CreatedAt = createdAt;
    }

    public Guid Id { get; private set; }
    public Guid DefinitionId { get; private set; }
    public int Version { get; private set; }
    public Guid? CreatedByUserId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
}

public sealed class AccessLevelVersionGrantEntity
{
    private AccessLevelVersionGrantEntity() { }

    public AccessLevelVersionGrantEntity(Guid versionId, string moduleKey, string resourceKey, string actionKey)
    {
        VersionId = versionId;
        ModuleKey = moduleKey;
        ResourceKey = resourceKey;
        ActionKey = actionKey;
    }

    public Guid VersionId { get; private set; }
    public string ModuleKey { get; private set; } = string.Empty;
    public string ResourceKey { get; private set; } = string.Empty;
    public string ActionKey { get; private set; } = string.Empty;
}

public sealed class AccessLevelVersionMenuEntity
{
    private AccessLevelVersionMenuEntity() { }

    public AccessLevelVersionMenuEntity(Guid versionId, string menuKey)
    {
        VersionId = versionId;
        MenuKey = menuKey;
    }

    public Guid VersionId { get; private set; }
    public string MenuKey { get; private set; } = string.Empty;
}

public sealed class ContactAccessAssignmentEntity
{
    private ContactAccessAssignmentEntity() { }

    public ContactAccessAssignmentEntity(
        Guid id,
        Guid partnerId,
        Guid contactId,
        long revision,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt)
    {
        Id = id;
        PartnerId = partnerId;
        ContactId = contactId;
        Revision = revision;
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
    }

    public Guid Id { get; private set; }
    public Guid PartnerId { get; private set; }
    public Guid ContactId { get; private set; }
    public long Revision { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
}

public sealed class ContactAccessRevisionEntity
{
    private ContactAccessRevisionEntity() { }

    public ContactAccessRevisionEntity(
        Guid assignmentId,
        long revision,
        Guid selectedLevelVersionId,
        Guid changedByUserId,
        DateTimeOffset changedAt)
    {
        if (changedByUserId == Guid.Empty)
        {
            throw new ArgumentException("Changed-by user ID cannot be empty.", nameof(changedByUserId));
        }

        AssignmentId = assignmentId;
        Revision = revision;
        SelectedLevelVersionId = selectedLevelVersionId;
        ChangedByUserId = changedByUserId;
        ChangedAt = changedAt;
    }

    public Guid AssignmentId { get; private set; }
    public long Revision { get; private set; }
    public Guid SelectedLevelVersionId { get; private set; }
    public Guid ChangedByUserId { get; private set; }
    public DateTimeOffset ChangedAt { get; private set; }
}

public sealed class ContactAccessRevisionGrantEntity
{
    private ContactAccessRevisionGrantEntity() { }

    public ContactAccessRevisionGrantEntity(
        Guid assignmentId,
        long revision,
        string moduleKey,
        string resourceKey,
        string actionKey)
    {
        AssignmentId = assignmentId;
        Revision = revision;
        ModuleKey = moduleKey;
        ResourceKey = resourceKey;
        ActionKey = actionKey;
    }

    public Guid AssignmentId { get; private set; }
    public long Revision { get; private set; }
    public string ModuleKey { get; private set; } = string.Empty;
    public string ResourceKey { get; private set; } = string.Empty;
    public string ActionKey { get; private set; } = string.Empty;
}

public sealed class ContactAccessRevisionMenuEntity
{
    private ContactAccessRevisionMenuEntity() { }

    public ContactAccessRevisionMenuEntity(Guid assignmentId, long revision, string menuKey)
    {
        AssignmentId = assignmentId;
        Revision = revision;
        MenuKey = menuKey;
    }

    public Guid AssignmentId { get; private set; }
    public long Revision { get; private set; }
    public string MenuKey { get; private set; } = string.Empty;
}
