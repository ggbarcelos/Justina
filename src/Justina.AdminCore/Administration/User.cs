namespace Justina.AdminCore.Administration;

public enum UserAudience
{
    Internal,
    Partner
}

public sealed class User
{
    private User(Guid id, UserAudience audience, string hostIdentityReference, Guid? partnerContactId)
    {
        Id = id;
        Audience = audience;
        HostIdentityReference = hostIdentityReference;
        PartnerContactId = partnerContactId;
    }

    public Guid Id { get; }

    public UserAudience Audience { get; }

    /// <summary>Opaque host-owned identity reference; it is not a credential.</summary>
    public string HostIdentityReference { get; }

    public Guid? PartnerContactId { get; }

    public static User CreateInternal(Guid id, string hostIdentityReference)
    {
        Validate(id, hostIdentityReference);
        return new User(id, UserAudience.Internal, hostIdentityReference.Trim(), null);
    }

    public static User CreatePartner(Guid id, string hostIdentityReference, PartnerContact contact)
    {
        Validate(id, hostIdentityReference);
        ArgumentNullException.ThrowIfNull(contact);
        return new User(id, UserAudience.Partner, hostIdentityReference.Trim(), contact.Id);
    }

    private static void Validate(Guid id, string hostIdentityReference)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("User ID cannot be empty.", nameof(id));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(hostIdentityReference);
    }
}
