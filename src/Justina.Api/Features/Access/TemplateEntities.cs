namespace Justina.Api.Features.Access;

public static class TemplateKinds
{
    public const string Contract = "contract";
    public const string Opinion = "opinion";
}

public static class TemplateVersionStates
{
    public const string Draft = "draft";
    public const string Approved = "approved";
}

public abstract class TemplateRules
{
    private readonly List<TemplateVersionRule> _versions;

    protected TemplateRules(
        Guid id,
        string name,
        bool isActive,
        long revision,
        IEnumerable<TemplateVersionRule>? versions = null)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("A template ID is required.", nameof(id));
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("A template name is required.", nameof(name));
        }

        if (revision < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(revision), "A template revision must be positive.");
        }

        Id = id;
        Name = name.Trim();
        IsActive = isActive;
        Revision = revision;
        _versions = versions?.OrderBy(version => version.Number).ToList() ?? [];
    }

    public Guid Id { get; }
    public string Name { get; private set; }
    public bool IsActive { get; private set; }
    public long Revision { get; private set; }
    public IReadOnlyList<TemplateVersionRule> Versions => _versions.AsReadOnly();

    public TemplateVersionRule AddDraftVersion(
        string serviceKey,
        string typeKey,
        string contentReference,
        Guid author,
        DateTimeOffset createdAt)
    {
        if (string.IsNullOrWhiteSpace(serviceKey))
        {
            throw new ArgumentException("A service key is required.", nameof(serviceKey));
        }

        if (string.IsNullOrWhiteSpace(typeKey))
        {
            throw new ArgumentException("A type key is required.", nameof(typeKey));
        }

        if (string.IsNullOrWhiteSpace(contentReference))
        {
            throw new ArgumentException("A content reference is required.", nameof(contentReference));
        }

        if (author == Guid.Empty)
        {
            throw new ArgumentException("A template author is required.", nameof(author));
        }

        var number = _versions.Count == 0 ? 1 : checked(_versions[^1].Number + 1);
        var version = new TemplateVersionRule(number, serviceKey, typeKey, contentReference, author, createdAt);
        _versions.Add(version);
        AdvanceRevision();
        return version;
    }

    public void ApproveVersion(int versionNumber, Guid approver, DateTimeOffset approvedAt)
    {
        var version = _versions.SingleOrDefault(item => item.Number == versionNumber)
            ?? throw new InvalidOperationException("The requested template version does not exist.");
        version.Approve(approver, approvedAt);
    }

    public void Deactivate()
    {
        if (!IsActive)
        {
            return;
        }

        IsActive = false;
        AdvanceRevision();
    }

    public bool CanSelect(int versionNumber) =>
        IsActive && _versions.Any(version => version.Number == versionNumber && version.IsApproved);

    public void ApplyMetadataChange(
        string? name,
        bool updateName,
        bool updateDescription,
        bool deactivate)
    {
        if (updateName)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("A template name is required.", nameof(name));
            }

            Name = name.Trim();
        }

        var deactivated = deactivate && IsActive;
        if (deactivated)
        {
            IsActive = false;
        }

        if (updateName || updateDescription || deactivated)
        {
            AdvanceRevision();
        }
    }

    private void AdvanceRevision() => Revision = checked(Revision + 1);
}

public sealed class ContractTemplate : TemplateRules
{
    private ContractTemplate(Guid id, string name)
        : base(id, name, isActive: true, revision: 1)
    {
    }

    private ContractTemplate(
        Guid id,
        string name,
        bool isActive,
        long revision,
        IEnumerable<TemplateVersionRule> versions)
        : base(id, name, isActive, revision, versions)
    {
    }

    public static ContractTemplate Create(Guid id, string name) => new(id, name);

    internal static ContractTemplate Restore(
        Guid id,
        string name,
        bool isActive,
        long revision,
        IEnumerable<TemplateVersionRule> versions) => new(id, name, isActive, revision, versions);
}

public sealed class OpinionTemplate : TemplateRules
{
    private OpinionTemplate(Guid id, string name)
        : base(id, name, isActive: true, revision: 1)
    {
    }

    private OpinionTemplate(
        Guid id,
        string name,
        bool isActive,
        long revision,
        IEnumerable<TemplateVersionRule> versions)
        : base(id, name, isActive, revision, versions)
    {
    }

    public static OpinionTemplate Create(Guid id, string name) => new(id, name);

    internal static OpinionTemplate Restore(
        Guid id,
        string name,
        bool isActive,
        long revision,
        IEnumerable<TemplateVersionRule> versions) => new(id, name, isActive, revision, versions);
}

internal static class TemplateRulesFactory
{
    public static TemplateRules Restore(
        string kind,
        Guid id,
        string name,
        bool isActive,
        long revision,
        IEnumerable<TemplateVersionRule> versions) => kind switch
    {
        TemplateKinds.Contract => ContractTemplate.Restore(id, name, isActive, revision, versions),
        TemplateKinds.Opinion => OpinionTemplate.Restore(id, name, isActive, revision, versions),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), "Unknown template kind.")
    };
}

public sealed class TemplateVersionRule
{
    internal TemplateVersionRule(
        int number,
        string serviceKey,
        string typeKey,
        string contentReference,
        Guid author,
        DateTimeOffset createdAt,
        bool isApproved = false,
        Guid? approver = null,
        DateTimeOffset? approvedAt = null)
    {
        Number = number;
        ServiceKey = serviceKey;
        TypeKey = typeKey;
        ContentReference = contentReference;
        Author = author;
        CreatedAt = createdAt;
        IsApproved = isApproved;
        Approver = approver;
        ApprovedAt = approvedAt;
    }

    public int Number { get; }
    public string ServiceKey { get; }
    public string TypeKey { get; }
    public string ContentReference { get; }
    public Guid Author { get; }
    public DateTimeOffset CreatedAt { get; }
    public bool IsApproved { get; private set; }
    public Guid? Approver { get; private set; }
    public DateTimeOffset? ApprovedAt { get; private set; }

    internal void Approve(Guid approver, DateTimeOffset approvedAt)
    {
        if (IsApproved)
        {
            throw new InvalidOperationException("Only a draft template version can be approved.");
        }

        if (approver == Guid.Empty)
        {
            throw new ArgumentException("An approver is required.", nameof(approver));
        }

        if (approvedAt < CreatedAt)
        {
            throw new ArgumentOutOfRangeException(nameof(approvedAt), "Approval cannot precede version creation.");
        }

        IsApproved = true;
        Approver = approver;
        ApprovedAt = approvedAt;
    }
}

internal static class TemplateVersionRuleFactory
{
    public static TemplateVersionRule Restore(TemplateVersionEntity version) => new(
        version.Version,
        version.Service,
        version.Type,
        version.ArtifactReference ?? version.Content ?? string.Empty,
        version.CreatedByUserId,
        version.CreatedAt,
        version.State == TemplateVersionStates.Approved,
        version.ApprovedByUserId,
        version.ApprovedAt);
}

public sealed class TemplateDefinitionEntity
{
    private TemplateDefinitionEntity() { }

    public TemplateDefinitionEntity(
        Guid id,
        string kind,
        string name,
        string? description,
        bool isActive,
        long revision,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt)
    {
        Id = id;
        Kind = kind;
        Name = name;
        Description = description;
        IsActive = isActive;
        Revision = revision;
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
    }

    public Guid Id { get; private set; }
    public string Kind { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public string? Description { get; private set; }
    public bool IsActive { get; private set; }
    public long Revision { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public void ApplyRules(string name, string? description, bool isActive, long revision, DateTimeOffset now)
    {
        Name = name;
        Description = description;
        IsActive = isActive;
        Revision = revision;
        UpdatedAt = now;
    }
}

public sealed class TemplateVersionEntity
{
    private TemplateVersionEntity() { }

    public TemplateVersionEntity(
        Guid templateId,
        int version,
        string service,
        string type,
        string? content,
        string? artifactReference,
        Guid createdByUserId,
        DateTimeOffset createdAt)
    {
        TemplateId = templateId;
        Version = version;
        Service = service;
        Type = type;
        Content = content;
        ArtifactReference = artifactReference;
        State = TemplateVersionStates.Draft;
        CreatedByUserId = createdByUserId;
        CreatedAt = createdAt;
    }

    public Guid TemplateId { get; private set; }
    public int Version { get; private set; }
    public string Service { get; private set; } = string.Empty;
    public string Type { get; private set; } = string.Empty;
    public string? Content { get; private set; }
    public string? ArtifactReference { get; private set; }
    public string State { get; private set; } = TemplateVersionStates.Draft;
    public Guid CreatedByUserId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public Guid? ApprovedByUserId { get; private set; }
    public DateTimeOffset? ApprovedAt { get; private set; }

}
