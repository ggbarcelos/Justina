using System.Text;

namespace Justina.AdminCore.Administration;

public enum PartnerKind
{
    Individual,
    Company
}

public enum PartnerState
{
    Active,
    Inactive
}

public sealed record PartnerAddress
{
    public PartnerAddress(string street, string city, string state)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(street);
        ArgumentException.ThrowIfNullOrWhiteSpace(city);
        ArgumentException.ThrowIfNullOrWhiteSpace(state);
        var normalizedState = state.Trim().ToUpperInvariant();
        if (normalizedState.Length != 2 || normalizedState.Any(character => character is < 'A' or > 'Z'))
        {
            throw new ArgumentException("State must be a two-letter Brazilian UF code.", nameof(state));
        }

        Street = street.Trim();
        City = city.Trim();
        State = normalizedState;
    }

    public string Street { get; }

    public string City { get; }

    public string State { get; }
}

public sealed class Partner
{
    private Partner(
        Guid id,
        PartnerKind kind,
        string name,
        string? cpf,
        string? cnpj,
        PartnerAddress address,
        PartnerScope maximumScope,
        PartnerState state,
        long accessRevision)
    {
        Id = id;
        Kind = kind;
        Name = name;
        Cpf = cpf;
        Cnpj = cnpj;
        Address = address;
        MaximumScope = maximumScope;
        State = state;
        AccessRevision = accessRevision;
    }

    public Guid Id { get; }

    public PartnerKind Kind { get; }

    public string Name { get; }

    public string? Cpf { get; }

    public string? Cnpj { get; }

    public PartnerAddress Address { get; }

    public PartnerScope MaximumScope { get; }

    public PartnerState State { get; }

    public long AccessRevision { get; }

    public static Partner CreateIndividual(
        Guid id,
        string fullName,
        string cpf,
        PartnerAddress address,
        PartnerScope maximumScope)
    {
        ValidateCommon(id, fullName, address, maximumScope);
        var normalizedCpf = BrazilianDocument.NormalizeAndValidateCpf(cpf);
        return new Partner(id, PartnerKind.Individual, fullName.Trim(), normalizedCpf, null, address, maximumScope, PartnerState.Active, 1);
    }

    public static Partner CreateCompany(
        Guid id,
        string legalName,
        string cnpj,
        PartnerAddress address,
        PartnerScope maximumScope)
    {
        ValidateCommon(id, legalName, address, maximumScope);
        var normalizedCnpj = BrazilianDocument.NormalizeAndValidateCnpj(cnpj);
        return new Partner(id, PartnerKind.Company, legalName.Trim(), null, normalizedCnpj, address, maximumScope, PartnerState.Active, 1);
    }

    /// <summary>Rehydrates a persisted partner after validating its complete identity and revision.</summary>
    public static Partner Restore(
        Guid id,
        PartnerKind kind,
        string name,
        string? cpf,
        string? cnpj,
        PartnerAddress address,
        PartnerScope maximumScope,
        PartnerState state,
        long accessRevision)
    {
        ValidateCommon(id, name, address, maximumScope);
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }

        if (!Enum.IsDefined(state))
        {
            throw new ArgumentOutOfRangeException(nameof(state));
        }

        if (accessRevision < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(accessRevision));
        }

        var normalizedCpf = kind == PartnerKind.Individual
            ? BrazilianDocument.NormalizeAndValidateCpf(cpf ?? throw new ArgumentNullException(nameof(cpf)))
            : null;
        var normalizedCnpj = kind == PartnerKind.Company
            ? BrazilianDocument.NormalizeAndValidateCnpj(cnpj ?? throw new ArgumentNullException(nameof(cnpj)))
            : null;
        if (kind == PartnerKind.Individual && cnpj is not null)
        {
            throw new ArgumentException("An individual partner cannot have a CNPJ.", nameof(cnpj));
        }

        if (kind == PartnerKind.Company && cpf is not null)
        {
            throw new ArgumentException("A company partner cannot have a CPF.", nameof(cpf));
        }

        return new Partner(
            id,
            kind,
            name.Trim(),
            normalizedCpf,
            normalizedCnpj,
            address,
            maximumScope,
            state,
            accessRevision);
    }

    public Partner ReviseAccess(long expectedRevision, PartnerScope maximumScope)
    {
        ArgumentNullException.ThrowIfNull(maximumScope);
        EnsureExpectedRevision(expectedRevision);
        return Copy(maximumScope: maximumScope, accessRevision: checked(AccessRevision + 1));
    }

    public Partner ReviseProfile(
        long expectedRevision,
        string name,
        string? cpf,
        string? cnpj,
        PartnerAddress address,
        PartnerScope maximumScope)
    {
        EnsureExpectedRevision(expectedRevision);
        ValidateCommon(Id, name, address, maximumScope);

        var normalizedCpf = Kind == PartnerKind.Individual
            ? BrazilianDocument.NormalizeAndValidateCpf(cpf ?? throw new ArgumentNullException(nameof(cpf)))
            : null;
        var normalizedCnpj = Kind == PartnerKind.Company
            ? BrazilianDocument.NormalizeAndValidateCnpj(cnpj ?? throw new ArgumentNullException(nameof(cnpj)))
            : null;
        if (Kind == PartnerKind.Individual && cnpj is not null)
        {
            throw new ArgumentException("An individual partner cannot have a CNPJ.", nameof(cnpj));
        }

        if (Kind == PartnerKind.Company && cpf is not null)
        {
            throw new ArgumentException("A company partner cannot have a CPF.", nameof(cpf));
        }

        return Copy(
            name: name.Trim(),
            cpf: normalizedCpf,
            cnpj: normalizedCnpj,
            address: address,
            maximumScope: maximumScope,
            accessRevision: checked(AccessRevision + 1));
    }

    public Partner ChangeState(long expectedRevision, PartnerState state)
    {
        EnsureExpectedRevision(expectedRevision);
        if (!Enum.IsDefined(state))
        {
            throw new ArgumentOutOfRangeException(nameof(state));
        }

        if (State == state)
        {
            return this;
        }

        return Copy(state: state, accessRevision: checked(AccessRevision + 1));
    }

    private static void ValidateCommon(Guid id, string name, PartnerAddress address, PartnerScope maximumScope)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Partner ID cannot be empty.", nameof(id));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(maximumScope);
    }

    private Partner Copy(
        string? name = null,
        string? cpf = null,
        string? cnpj = null,
        PartnerAddress? address = null,
        PartnerScope? maximumScope = null,
        PartnerState? state = null,
        long? accessRevision = null) =>
        new(Id, Kind, name ?? Name, cpf ?? Cpf, cnpj ?? Cnpj, address ?? Address, maximumScope ?? MaximumScope, state ?? State, accessRevision ?? AccessRevision);

    private void EnsureExpectedRevision(long expectedRevision)
    {
        if (expectedRevision != AccessRevision)
        {
            throw new AccessRevisionConflictException(expectedRevision, AccessRevision);
        }
    }
}

internal static class BrazilianDocument
{
    public static string NormalizeAndValidateCpf(string value)
    {
        var digits = Digits(value, nameof(value));
        if (digits.Length != 11 || digits.All(character => character == digits[0]))
        {
            throw new ArgumentException("CPF must contain eleven valid digits.", nameof(value));
        }

        var first = CheckDigit(digits[..9], [10, 9, 8, 7, 6, 5, 4, 3, 2]);
        var second = CheckDigit(digits[..10], [11, 10, 9, 8, 7, 6, 5, 4, 3, 2]);
        if (digits[9] - '0' != first || digits[10] - '0' != second)
        {
            throw new ArgumentException("CPF check digits are invalid.", nameof(value));
        }

        return digits;
    }

    public static string NormalizeAndValidateCnpj(string value)
    {
        var cnpj = Alphanumeric(value, nameof(value));
        if (cnpj.Length != 14
            || cnpj[..12].Any(character => !char.IsAsciiLetterOrDigit(character))
            || !cnpj[12..].All(char.IsAsciiDigit)
            || cnpj.All(character => character == cnpj[0]))
        {
            throw new ArgumentException("CNPJ must contain twelve letters or digits followed by two valid digits.", nameof(value));
        }

        var first = CnpjCheckDigit(cnpj[..12], [5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2]);
        var second = CnpjCheckDigit(cnpj[..13], [6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2]);
        if (cnpj[12] - '0' != first || cnpj[13] - '0' != second)
        {
            throw new ArgumentException("CNPJ check digits are invalid.", nameof(value));
        }

        return cnpj;
    }

    private static string Alphanumeric(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (char.IsAsciiLetterOrDigit(character))
            {
                builder.Append(char.ToUpperInvariant(character));
            }
            else if (character is not '.' and not '-' and not '/' and not ' ')
            {
                throw new ArgumentException("CNPJ may contain only letters, digits, and standard punctuation.", parameterName);
            }
        }

        return builder.ToString();
    }

    private static int CnpjCheckDigit(string source, IReadOnlyList<int> weights)
    {
        var sum = source.Select((character, index) =>
        {
            var value = char.IsAsciiDigit(character) ? character - '0' : character - 'A' + 17;
            return value * weights[index];
        }).Sum();
        var remainder = sum % 11;
        return remainder < 2 ? 0 : 11 - remainder;
    }

    private static string Digits(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (character is >= '0' and <= '9')
            {
                builder.Append(character);
            }
            else if (character is not '.' and not '-' and not '/' and not ' ')
            {
                throw new ArgumentException("Document may contain only digits and standard punctuation.", parameterName);
            }
        }

        return builder.ToString();
    }

    private static int CheckDigit(string source, IReadOnlyList<int> weights)
    {
        var sum = source.Select((character, index) => (character - '0') * weights[index]).Sum();
        var remainder = sum % 11;
        return remainder < 2 ? 0 : 11 - remainder;
    }
}
