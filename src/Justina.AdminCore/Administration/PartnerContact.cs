using System.Net.Mail;

namespace Justina.AdminCore.Administration;

public enum PartnerContactState
{
    Pending,
    Active,
    Blocked
}

public sealed class PartnerContact
{
    private PartnerContact(Guid id, Guid partnerId, string name, string email, PartnerContactState state, long accessRevision)
    {
        Id = id;
        PartnerId = partnerId;
        Name = name;
        Email = email;
        State = state;
        AccessRevision = accessRevision;
    }

    public Guid Id { get; }

    public Guid PartnerId { get; }

    public string Name { get; }

    public string Email { get; }

    public PartnerContactState State { get; }

    public long AccessRevision { get; }

    public static PartnerContact Create(Guid id, Guid partnerId, string name, string email)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Contact ID cannot be empty.", nameof(id));
        }

        if (partnerId == Guid.Empty)
        {
            throw new ArgumentException("A contact must belong to a partner.", nameof(partnerId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new PartnerContact(id, partnerId, name.Trim(), NormalizeEmail(email), PartnerContactState.Pending, 1);
    }

    /// <summary>Rehydrates a persisted contact after validating its state and access relationship.</summary>
    public static PartnerContact Restore(
        Guid id,
        Guid partnerId,
        string name,
        string email,
        PartnerContactState state,
        long accessRevision,
        ContactAccessAssignment? assignment)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Contact ID cannot be empty.", nameof(id));
        }

        if (partnerId == Guid.Empty)
        {
            throw new ArgumentException("A contact must belong to a partner.", nameof(partnerId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!Enum.IsDefined(state))
        {
            throw new ArgumentOutOfRangeException(nameof(state));
        }

        if (accessRevision < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(accessRevision));
        }

        if (assignment is not null
            && (assignment.ContactId != id || assignment.PartnerId != partnerId))
        {
            throw new InvalidOperationException("The persisted access assignment belongs to a different partner contact.");
        }

        if (state == PartnerContactState.Active
            && (assignment is null || !assignment.HasEffectiveGrants))
        {
            throw new InvalidOperationException("An active contact must have effective access grants.");
        }

        return new PartnerContact(id, partnerId, name.Trim(), NormalizeEmail(email), state, accessRevision);
    }

    public PartnerContact Activate(ContactAccessAssignment access)
        => AssignAccess(access, AccessRevision);

    public PartnerContact AssignAccess(ContactAccessAssignment access, long expectedRevision)
    {
        ArgumentNullException.ThrowIfNull(access);
        EnsureExpectedRevision(expectedRevision);
        if (access.ContactId != Id || access.PartnerId != PartnerId)
        {
            throw new InvalidOperationException("The access assignment belongs to a different partner contact.");
        }

        if (!access.HasEffectiveGrants)
        {
            throw new InvalidOperationException("A contact needs at least one effective permission before activation.");
        }

        if (State == PartnerContactState.Blocked)
        {
            throw new InvalidOperationException("A blocked contact must be explicitly unblocked before activation.");
        }

        return Copy(state: PartnerContactState.Active, accessRevision: checked(AccessRevision + 1));
    }

    public PartnerContact Block()
        => Block(AccessRevision);

    public PartnerContact Block(long expectedRevision)
    {
        EnsureExpectedRevision(expectedRevision);
        if (State == PartnerContactState.Blocked)
        {
            return this;
        }

        return Copy(state: PartnerContactState.Blocked, accessRevision: checked(AccessRevision + 1));
    }

    public PartnerContact Unblock()
        => Unblock(AccessRevision);

    public PartnerContact Unblock(long expectedRevision)
    {
        EnsureExpectedRevision(expectedRevision);
        if (State != PartnerContactState.Blocked)
        {
            return this;
        }

        return Copy(state: PartnerContactState.Pending, accessRevision: checked(AccessRevision + 1));
    }

    public bool CanAuthenticate(ContactAccessAssignment? access) =>
        State == PartnerContactState.Active
        && access is not null
        && access.ContactId == Id
        && access.PartnerId == PartnerId
        && access.HasEffectiveGrants;

    private PartnerContact Copy(PartnerContactState? state = null, long? accessRevision = null) =>
        new(Id, PartnerId, Name, Email, state ?? State, accessRevision ?? AccessRevision);

    private void EnsureExpectedRevision(long expectedRevision)
    {
        if (expectedRevision != AccessRevision)
        {
            throw new AccessRevisionConflictException(expectedRevision, AccessRevision);
        }
    }

    private static string NormalizeEmail(string email)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        var normalized = email.Trim().ToLowerInvariant();
        try
        {
            var parsed = new MailAddress(normalized);
            if (!string.Equals(parsed.Address, normalized, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("A contact email must be a single mailbox address.", nameof(email));
            }
        }
        catch (FormatException exception)
        {
            throw new ArgumentException("Contact email is invalid.", nameof(email), exception);
        }

        return normalized;
    }
}
