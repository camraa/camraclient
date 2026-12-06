namespace CamraClient.Tests;

public class CrashTests
{
    [Fact]
    public void Scrub_masks_keys_emails_paths_and_the_user_name()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var raw = $"at Foo() in {profile}\\Desktop\\proj\\x.cs:line 3\n" +
                  "key sk-camra-0123456789abcdef and Authorization: Bearer abcdef0123456789xyz\n" +
                  "mail jean.dupont@example.com url https://x.test/?token=s3cr3t&a=1\n" +
                  "D:\\Users\\someone\\file.txt";
        var s = Crash.Scrub(raw);
        Assert.DoesNotContain(profile, s, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("%USERPROFILE%\\Desktop", s);
        Assert.DoesNotContain("0123456789abcdef", s);
        Assert.Contains("sk-***", s);
        Assert.Contains("Bearer ***", s);
        Assert.DoesNotContain("jean.dupont", s);
        Assert.DoesNotContain("s3cr3t", s);
        Assert.DoesNotContain("someone", s);
        if (Environment.UserName.Length >= 3) Assert.DoesNotContain(Environment.UserName, s, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Reports_wait_on_disk_until_sent_or_discarded()
    {
        Crash.Discard();
        Crash.Capture(new InvalidOperationException("boom sk-abcdefghijkl"), "ui");
        var p = Crash.Pending();
        Assert.Equal(1, p["count"]!.GetValue<int>());
        Assert.Equal("ask", p["mode"]!.ToString());
        Assert.DoesNotContain("abcdefghijkl", p.ToJsonString());
        Crash.Discard();
        Assert.Equal(0, Crash.Pending()["count"]!.GetValue<int>());
    }
}
