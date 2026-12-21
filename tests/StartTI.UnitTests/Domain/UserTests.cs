using StartTI.Domain.Users;

namespace StartTI.UnitTests.Domain;

public sealed class UserTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
    private static readonly Email AnyEmail = Email.Create("ana@example.com").Value;

    [Fact]
    public void Register_normalizes_the_name_and_records_the_consent()
    {
        var user = User.Register("  Ana   Maria  Silva ", AnyEmail, "hash", "2026-12", Now);

        Assert.True(user.IsSuccess);
        Assert.Equal("Ana Maria Silva", user.Value.Name);
        Assert.Equal("Ana", user.Value.FirstName);
        var consent = Assert.Single(user.Value.Consents);
        Assert.Equal("2026-12", consent.TermsVersion);
        Assert.Equal(Now, consent.AcceptedAt);
        Assert.Equal(user.Value.Id, consent.UserId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void Register_rejects_an_empty_name(string? name)
    {
        var user = User.Register(name, AnyEmail, "hash", "2026-12", Now);

        Assert.False(user.IsSuccess);
        Assert.Equal("name", Assert.Single(user.Error.Fields).Key);
    }

    [Fact]
    public void Register_rejects_a_name_longer_than_the_limit()
    {
        var user = User.Register(new string('a', User.NameMaxLength + 1), AnyEmail, "hash", "2026-12", Now);

        Assert.False(user.IsSuccess);
    }

    [Fact]
    public void Accepting_a_new_terms_version_adds_a_consent_once()
    {
        var user = User.Register("Ana", AnyEmail, "hash", "2026-12", Now).Value;

        Assert.False(user.HasAccepted("2027-01"));
        Assert.True(user.AcceptTerms("2027-01", Now.AddDays(10)));
        Assert.False(user.AcceptTerms("2027-01", Now.AddDays(11)));

        Assert.True(user.HasAccepted("2027-01"));
        Assert.Equal(["2026-12", "2027-01"], user.Consents.Select(c => c.TermsVersion));
    }

    [Fact]
    public void New_accounts_are_members_and_curatorship_is_granted_once()
    {
        var user = User.Register("Ana Silva", AnyEmail, "hash", "2026-12", Now).Value;
        Assert.Equal(UserRole.Member, user.Role);

        Assert.True(user.GrantCurator());
        Assert.False(user.GrantCurator());
        Assert.Equal(UserRole.Curator, user.Role);
        Assert.Equal("curator", user.Role.ToValue());
    }
}
