namespace BackgroundCheck.Domain;

/// <summary>
/// The person being screened. Only the last four digits of the national ID are kept,
/// and <see cref="ToString"/> never prints personal data, so a stray log line cannot leak it.
/// </summary>
public sealed record Candidate
{
    public Candidate(string fullName, string email, DateOnly dateOfBirth, string nationalIdLast4)
    {
        if (string.IsNullOrWhiteSpace(fullName))
        {
            throw new DomainException("Candidate name is required.");
        }

        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@'))
        {
            throw new DomainException("A valid candidate email is required.");
        }

        if (nationalIdLast4 is not { Length: 4 } || !nationalIdLast4.All(char.IsDigit))
        {
            throw new DomainException("Exactly the last 4 digits of the national ID are required.");
        }

        FullName = fullName.Trim();
        Email = email.Trim();
        DateOfBirth = dateOfBirth;
        NationalIdLast4 = nationalIdLast4;
    }

    public string FullName { get; }

    public string Email { get; }

    public DateOnly DateOfBirth { get; }

    public string NationalIdLast4 { get; }

    public string MaskedNationalId => $"***-**-{NationalIdLast4}";

    public override string ToString() => $"Candidate({Initials()}, id {MaskedNationalId})";

    private string Initials() => string.Concat(
        FullName.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(p => char.ToUpperInvariant(p[0]) + "."));
}
