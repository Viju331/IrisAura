using FluentAssertions;
using IrisAura.Face.SignIn;

namespace IrisAura.Face.Tests;

/// <summary>Face sign-in (ADR 0019): the pipe protocol the C++ credential provider parses, and the service limits.</summary>
public sealed class FaceSignInTests
{
    [Fact]
    public void A_match_carries_domain_user_and_password_as_base64_fields()
    {
        var line = Protocol.Match("MicrosoftAccount", "someone@example.com", "p@ss word with spaces ✓");

        line.Should().StartWith("OK ");
        line.Split(' ').Should().HaveCount(4, "spaces in the password must not break the C++ parser");
        Protocol.ParseVerify(line).Should().Be((true, "MicrosoftAccount", "someone@example.com", "p@ss word with spaces ✓", (string?)null));
    }

    [Theory]
    [InlineData("no-face")]
    [InlineData("no-match")]
    [InlineData("cooldown")]
    [InlineData("not-enrolled")]
    public void No_match_answers_carry_only_a_reason(string reason)
    {
        var parsed = Protocol.ParseVerify(Protocol.NoMatch(reason));

        parsed.Matched.Should().BeFalse();
        parsed.Password.Should().BeNull();
        parsed.Reason.Should().Be(reason);
    }

    [Fact]
    public void Garbage_is_never_a_match() =>
        Protocol.ParseVerify("OK onlyone").Matched.Should().BeFalse();

    [Fact]
    public void Sign_in_is_stricter_than_the_face_lab_demo_and_rate_limited()
    {
        FaceCheck.Threshold.Should().BeGreaterThan(Core.FaceMatcher.ExperimentalThreshold);
        FaceCheck.Required.Should().BeGreaterThanOrEqualTo(3);
        SignInService.MaxFailures.Should().BeLessThanOrEqualTo(5);
        SignInService.Cooldown.Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void Data_lives_in_programdata_not_in_a_user_profile() =>
        SignInStore.Folder.Should().StartWith(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
}
