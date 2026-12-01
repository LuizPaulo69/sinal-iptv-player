using IptvPlayer.Core.Xtream;

namespace IptvPlayer.Core.Tests;

public class ServerAddressTests
{
    [Theory]
    [InlineData("servidor.com:8080", "http://servidor.com:8080")]
    [InlineData("  http://servidor.com:8080/  ", "http://servidor.com:8080")]
    [InlineData("https://servidor.com", "https://servidor.com")]
    [InlineData("http://SERVIDOR.com:80/", "http://servidor.com")]
    [InlineData("http://servidor.com:8080/player_api.php", "http://servidor.com:8080")]
    [InlineData("http://servidor.com:8080/painel/", "http://servidor.com:8080/painel")]
    [InlineData("http://10.0.0.5:25461", "http://10.0.0.5:25461")]
    public void Normalizes_the_base_url(string input, string expected)
    {
        Assert.True(ServerAddress.TryParse(input, out var result, out var error));
        Assert.Null(error);
        Assert.Equal(expected, result.BaseUrl);
        Assert.Null(result.Username);
        Assert.Null(result.Password);
    }

    [Fact]
    public void Reads_login_from_a_pasted_m3u_link()
    {
        const string link = "http://servidor.com:8080/get.php?username=joao&password=s3nh%40&type=m3u_plus&output=ts";

        Assert.True(ServerAddress.TryParse(link, out var result, out _));
        Assert.Equal("http://servidor.com:8080", result.BaseUrl);
        Assert.Equal("joao", result.Username);
        Assert.Equal("s3nh@", result.Password);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("ftp://servidor.com")]
    [InlineData("http://")]
    public void Rejects_bad_input(string? input)
    {
        Assert.False(ServerAddress.TryParse(input, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }
}
