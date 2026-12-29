using System.Text;
using Artas.Core.Privacy;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Network;
using Artas.Execution.Tools;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class SearchWebResultsToolTests
{
    [Fact]
    public void BingParserExtractsTitlesDecodedRedirectUrlsAndSnippets()
    {
        var target = "https://example.com/docs?q=1";
        var encoded = "a1" + Convert.ToBase64String(Encoding.UTF8.GetBytes(target)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var html = $$"""
            <html><body><ol id="b_results"><li class="b_algo"><h2><a href="https://www.bing.com/ck/a?u={{encoded}}"><strong>Example</strong> Docs</a></h2><div><p>Useful snippet&nbsp;here.</p></div></li></ol></body></html>
            """;

        var results = BingSearchResultsParser.Parse(html, 5);

        var item = Assert.Single(results);
        Assert.Equal("Example Docs", item.Title);
        Assert.Equal(target, item.Url);
        Assert.Equal("Useful snippet here.", item.Snippet);
    }

    [Fact]
    public void BingParserDropsLocalRedirectTargets()
    {
        var target = "http://127.0.0.1/admin";
        var encoded = "a1" + Convert.ToBase64String(Encoding.UTF8.GetBytes(target)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var html = $"<ol id=\"b_results\"><li><h2><a href=\"https://www.bing.com/ck/a?u={encoded}\">Bad</a></h2></li></ol>";

        Assert.Empty(BingSearchResultsParser.Parse(html, 5));
    }

    [Fact]
    public async Task SecretLookingSearchQueryIsBlockedBeforeNetwork()
    {
        var action = new SearchWebResultsToolAction(new PrivacyGateway("hybrid", 12000, new PrivacyCustomRules(true, true, true, true, true)));
        var request = new ToolExecutionRequest(new FastIntent("search_web_results", new Dictionary<string, object?>
        {
            ["query"] = "sk-1111111111aaaaaaaaaaaaaaaa",
            ["max_results"] = 5,
        }, .95), null, null);

        var validation = await action.ValidateAsync(request, CancellationToken.None);

        Assert.Equal(ToolValidationStatus.Blocked, validation.Status);
        Assert.Contains("secret", validation.Explanation, StringComparison.OrdinalIgnoreCase);
    }
}
