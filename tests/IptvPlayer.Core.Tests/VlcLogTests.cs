namespace IptvPlayer.Core.Tests;

public class VlcLogTests
{
    // Lines as VLC 3.0.24 wrote them while a real provider refused or lost channels.
    [Theory]
    [InlineData("HTTP 404 error", 404)]
    [InlineData("error: HTTP/1.1 404 Not Found", 404)]
    [InlineData("error: HTTP/1.0 403 Forbidden", 403)]
    [InlineData("HTTP 503 error", 503)]
    public void Reads_http_errors(string line, int expected)
    {
        Assert.Equal(expected, VlcLog.HttpError(line));
    }

    [Theory]
    [InlineData("HTTP connection failure")]
    [InlineData("HTTP/1.1 200 OK")]
    [InlineData("HTTP 302 redirect")]
    [InlineData("VLC is unable to open the MRL 'http://srv/live/***/***/404.ts'. Check the log for details.")]
    [InlineData("")]
    [InlineData(null)]
    public void Ignores_lines_without_an_http_error(string? line)
    {
        Assert.Null(VlcLog.HttpError(line));
    }

    [Theory]
    [InlineData("cannot connect to 10.1.2.3:80", true)]
    [InlineData("HTTP connection failure", true)]
    [InlineData("cannot resolve srv.example: Host not found", true)]
    [InlineData("HTTP 404 error", false)]
    [InlineData(null, false)]
    public void Spots_connection_failures(string? line, bool expected)
    {
        Assert.Equal(expected, VlcLog.IsConnectionFailure(line));
    }
}

public class PlaybackProblemTests
{
    [Theory]
    [InlineData("404", "Este canal não está no ar agora.", "erro 404")]
    [InlineData("403", "O servidor recusou este canal.", "limite de telas")]
    [InlineData("401", "O servidor recusou este canal.", "erro 401")]
    [InlineData("sem-conexao", "Não consegui chegar ao servidor do canal.", "não respondeu")]
    [InlineData("502", "O servidor do provedor deu erro.", "erro 502")]
    [InlineData("400", "Não consegui abrir este canal.", "erro 400")]
    [InlineData(null, "Não consegui abrir este canal.", "fora do ar")]
    public void Explains_each_cause(string? cause, string title, string detailPart)
    {
        var problem = Display.Problem(cause);

        Assert.Equal(title, problem.Title);
        Assert.Contains(detailPart, problem.Detail);
    }
}
