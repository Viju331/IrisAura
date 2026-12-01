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
    public void Enrolment_frame_gap_never_overflows_and_waits_between_views()
    {
        var gap = TimeSpan.FromMilliseconds(250);

        FaceCheck.TooSoon(TimeSpan.FromMilliseconds(400), lastUsed: null, gap).Should().BeFalse("the first view is taken at once");
        FaceCheck.TooSoon(TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(400), gap).Should().BeTrue();
        FaceCheck.TooSoon(TimeSpan.FromMilliseconds(700), TimeSpan.FromMilliseconds(400), gap).Should().BeFalse();
        FaceCheck.TooSoon(TimeSpan.MaxValue, TimeSpan.Zero, null).Should().BeFalse("sign-in checks have no gap");
    }

    [Fact]
    public void A_frame_counts_when_any_face_in_it_is_the_owner()
    {
        var owner = Unit(0);
        var gallery = new Core.FaceGallery().WithAnchor(new Core.FaceTemplate(owner, DateTimeOffset.UtcNow, Core.FaceGallery.CurrentModel));

        FaceCheck.BestScore(gallery, [Unit(1), owner, Unit(2)]).Should().BeGreaterThan(FaceCheck.Threshold, "the owner sits among others");
        FaceCheck.BestScore(gallery, [Unit(1), Unit(2)]).Should().BeLessThan(FaceCheck.Threshold, "nobody in view is the owner");
        FaceCheck.MaxFacesPerFrame.Should().BeGreaterThan(1);
    }

    private static float[] Unit(int axis)
    {
        var v = new float[Vision.FaceEmbedder.Dimensions];
        v[axis] = 1;
        return v;
    }

    [Fact]
    public void Data_lives_in_programdata_not_in_a_user_profile() =>
        SignInStore.Folder.Should().StartWith(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
}

/// <summary>The face service's scheduled task and tile registration (ADR 0020, installed by the one MSI).</summary>
public sealed class FaceSignInInstallationTests
{
    [Fact]
    public void Task_runs_at_boot_as_system_without_a_time_limit_and_restarts()
    {
        var xml = System.Xml.Linq.XDocument.Parse(Installation.TaskXml(@"C:\Program Files\IrisAura\FaceSignIn\IrisAura.Face.SignIn.exe"));
        System.Xml.Linq.XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var task = xml.Root!;

        task.Descendants(ns + "BootTrigger").Should().ContainSingle();
        task.Descendants(ns + "UserId").Single().Value.Should().Be("S-1-5-18", "LocalSystem");
        task.Descendants(ns + "ExecutionTimeLimit").Single().Value.Should().Be("PT0S");
        task.Descendants(ns + "Count").Single().Value.Should().Be("999");
        task.Descendants(ns + "Command").Single().Value.Should().Be(@"""C:\Program Files\IrisAura\FaceSignIn\IrisAura.Face.SignIn.exe""");
        task.Descendants(ns + "Arguments").Single().Value.Should().Be("serve");
    }

    [Fact]
    public void Paths_with_xml_characters_are_escaped() =>
        Installation.TaskXml(@"C:\A&B\IrisAura.Face.SignIn.exe").Should().Contain("A&amp;B");

    [Fact]
    public void The_tile_clsid_matches_the_native_provider() =>
        Installation.Clsid.Should().Be("{34E8C82A-3C15-4890-83B3-A61819F96551}");
}

/// <summary>Mapping the stored account to the local user (ADR 0019): Microsoft accounts map to their linked local user.</summary>
public sealed class LocalAccountTests
{
    [Fact]
    public void A_microsoft_account_maps_to_the_linked_local_user_not_its_cloud_sid()
    {
        using var cache = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\IdentityCRL\UserExtendedProperties");
        var email = cache?.GetSubKeyNames().FirstOrDefault(n => n.Contains('@', StringComparison.Ordinal));
        if (email is null)
        {
            return; // not a Microsoft-account PC: nothing to compare
        }

        LocalAccounts.SidFor("MicrosoftAccount", email).Should().Be(System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value);
    }

    [Fact]
    public void A_local_account_maps_through_its_name() =>
        LocalAccounts.SidFor(Environment.MachineName, "NoSuchUser_IrisAura_123").Should().BeNull();
}
