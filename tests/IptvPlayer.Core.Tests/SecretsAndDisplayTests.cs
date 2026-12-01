using IptvPlayer.Core.Xtream;

namespace IptvPlayer.Core.Tests;

public class SecretsTests
{
    [Fact]
    public void Removes_credentials_from_api_and_stream_urls()
    {
        var text = "GET http://srv:8080/player_api.php?username=joao&password=abc123&action=get_live_streams " +
                   "play http://srv:8080/live/joao/abc123/101.ts and /movie/joao/abc123/5.mkv";

        var redacted = Secrets.Redact(text);

        Assert.DoesNotContain("abc123", redacted);
        Assert.DoesNotContain("joao", redacted);
        Assert.Contains("username=***&password=***&action=get_live_streams", redacted);
        Assert.Contains("/live/***/***/101.ts", redacted);
        Assert.Contains("/movie/***/***/5.mkv", redacted);
    }

    [Fact]
    public void Removes_the_password_anywhere_when_the_account_is_known()
    {
        var account = new XtreamAccount("http://srv", "joao", "p@ss word");

        var redacted = Secrets.Redact("erro p@ss word e p%40ss%20word", account);

        Assert.Equal("erro *** e ***", redacted);
    }

    [Fact]
    public void Short_passwords_do_not_wreck_the_text()
    {
        var account = new XtreamAccount("http://srv", "joao", "a");

        Assert.Equal("canal aberto", Secrets.Redact("canal aberto", account));
    }
}

public class DisplayTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Active_account_with_expiry_and_screens()
    {
        var info = new AccountInfo("Active", new DateTimeOffset(2027, 3, 12, 15, 0, 0, TimeSpan.Zero), false, 2, 0, []);

        Assert.Equal("Assinatura ativa · vence em 12/03/2027 · 2 telas ao mesmo tempo", Display.AccountSummary(info, Now));
    }

    [Fact]
    public void Expired_trial_and_single_screen()
    {
        var expired = new AccountInfo("Expired", new DateTimeOffset(2026, 10, 1, 15, 0, 0, TimeSpan.Zero), true, 1, 0, []);

        Assert.Equal("Assinatura vencida · venceu em 01/10/2026 · 1 tela por vez", Display.AccountSummary(expired, Now));
    }

    [Fact]
    public void Trial_without_expiry()
    {
        var trial = new AccountInfo("Active", null, true, null, null, []);

        Assert.Equal("Assinatura de teste · sem data de vencimento", Display.AccountSummary(trial, Now));
    }

    private static uint Fourcc(string s) =>
        (uint)(s[0] | (s[1] << 8) | (s[2] << 16) | (s[3] << 24));

    [Theory]
    [InlineData("h264", "H.264")]
    [InlineData("hevc", "H.265 (HEVC)")]
    [InlineData("a52 ", "AC3 (Dolby)")]
    [InlineData("mp4a", "AAC")]
    [InlineData("mpgv", "MPEG-2")]
    [InlineData("xyzw", "XYZW")]
    public void Codec_names(string fourcc, string expected)
    {
        Assert.Equal(expected, Display.CodecName(Fourcc(fourcc)));
    }
}

public class AccountStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "iptv-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Saves_encrypted_and_loads_back()
    {
        var store = new AccountStore(Path.Combine(_dir, "conta.dat"));
        var account = new XtreamAccount("http://srv:8080", "joao", "senha-secreta-123");

        store.Save(account);

        var raw = File.ReadAllText(store.FilePath);
        Assert.DoesNotContain("senha-secreta-123", raw);
        Assert.DoesNotContain("joao", raw);
        Assert.Equal(account, store.Load());
    }

    [Fact]
    public void Missing_or_corrupt_file_loads_as_null()
    {
        var store = new AccountStore(Path.Combine(_dir, "conta.dat"));
        Assert.Null(store.Load());

        Directory.CreateDirectory(_dir);
        File.WriteAllText(store.FilePath, "lixo");
        Assert.Null(store.Load());
    }

    [Fact]
    public void Delete_forgets_the_login()
    {
        var store = new AccountStore(Path.Combine(_dir, "conta.dat"));
        store.Save(new XtreamAccount("http://srv", "u", "p"));

        store.Delete();

        Assert.Null(store.Load());
        store.Delete(); // deleting twice is fine
    }
}
