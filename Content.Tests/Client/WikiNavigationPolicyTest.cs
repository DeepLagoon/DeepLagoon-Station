using System.Collections.Generic;
using System.Net;
using Content.Client._DeepLagoon.WebUI;
using NUnit.Framework;

namespace Content.Tests.Client;

[TestFixture]
public sealed class WikiNavigationPolicyTest
{
    private static readonly HashSet<string> Pages = new() { "/ru/rules" };

    [TestCase("192.0.2.10", "192.0.2.10", "https://192.0.2.10")]
    [TestCase("::ffff:192.0.2.10", "192.0.2.10", "https://192.0.2.10")]
    [TestCase("2001:db8::1", "2001:db8::1", "https://[2001:db8::1]")]
    [TestCase("192.0.2.11", "192.0.2.10", "https://docs.example.org")]
    [TestCase("192.0.2.10", "", "https://docs.example.org")]
    [TestCase(null, "192.0.2.10", "https://docs.example.org")]
    public void ViewerUsesOnlyTheConnectedMirror(string peer, string relay, string expected)
    {
        var origin = WikiNavigationPolicy.ViewerOrigin("https://docs.example.org", relay,
            peer == null ? null : IPAddress.Parse(peer));
        Assert.That(origin, Is.EqualTo(expected));
        Assert.That(WikiNavigationPolicy.IsOrigin(origin), Is.True);
    }

    [Test]
    public void MirrorKeepsDocumentsAssetsAndTreeOnTheSameHost()
    {
        const string relay = "https://192.0.2.10";
        const string book = "/ru/guidebook/in_game/books/ussplaw";
        foreach (var host in new[] { relay, WikiNavigationPolicy.Origin })
        {
            var allowed = host == relay;
            Assert.That(WikiNavigationPolicy.IsPage(host + "/ru/rules", Pages, relay), Is.EqualTo(allowed));
            Assert.That(WikiNavigationPolicy.IsDocumentNavigation(host + book, Pages, relay, "/ru/in_game", book), Is.EqualTo(allowed));
            Assert.That(WikiNavigationPolicy.IsAsset(host + "/_assets/js/app.js?v=1", relay), Is.EqualTo(allowed));
            Assert.That(WikiNavigationPolicy.IsTreeRequest(host + "/graphql", relay), Is.EqualTo(allowed));
        }
    }

    [TestCase("")]
    [TestCase("   ")]
    [TestCase(null)]
    public void EmptyBrowserUrlsAreRejectedWithoutThrowing(string url)
    {
        var uriExceptions = 0;
        void OnException(object sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs args)
        {
            if (args.Exception is System.UriFormatException) uriExceptions++;
        }
        System.AppDomain.CurrentDomain.FirstChanceException += OnException;
        try
        {
            Assert.That(WikiNavigationPolicy.TryUri(url, out _), Is.False);
            Assert.That(uriExceptions, Is.Zero);
        }
        finally
        {
            System.AppDomain.CurrentDomain.FirstChanceException -= OnException;
        }
    }

    [TestCase("https://wiki.deep-lagoon-ss14.ru/ru/rules", true)]
    [TestCase("https://wiki.deep-lagoon-ss14.ru/ru/in_game", true)]
    [TestCase("https://wiki.deep-lagoon-ss14.ru/ru/in_game/jobs/engineer#tools", true)]
    [TestCase("https://wiki.deep-lagoon-ss14.ru/ru/in_game_other", true)]
    [TestCase("https://wiki.deep-lagoon-ss14.ru/ru/home", true)]
    [TestCase("https://wiki.deep-lagoon-ss14.ru/ru/guidebook/in_game/mobs/human", true)]
    [TestCase("https://wiki.deep-lagoon-ss14.ru/ru/guidebook/in_game/guides#medical", true)]
    [TestCase("https://wiki.deep-lagoon-ss14.ru/en/guidebook/in_game", false)]
    [TestCase("https://wiki.deep-lagoon-ss14.ru/a", false)]
    [TestCase("https://wiki.deep-lagoon-ss14.ru/login", false)]
    [TestCase("https://wiki.deep-lagoon-ss14.ru/ru/in_game?edit=1", false)]
    [TestCase("https://wiki.deep-lagoon-ss14.ru/ru/in_game/%2fadmin", false)]
    [TestCase("https://example.com/ru/in_game", false)]
    [TestCase("http://wiki.deep-lagoon-ss14.ru/ru/in_game", false)]
    public void ArticleLinksCanReachThePublicLocaleWithoutOpeningAdministration(string url, bool expected)
        => Assert.That(WikiNavigationPolicy.IsPage(url, Pages), Is.EqualTo(expected));

    [TestCase("https://wiki.deep-lagoon-ss14.ru/graphql", true)]
    [TestCase("https://example.com/graphql", false)]
    [TestCase("https://wiki.deep-lagoon-ss14.ru/graphql?query=test", false)]
    public void TreeRequestsStayOnOwnEndpoint(string url, bool expected)
        => Assert.That(WikiNavigationPolicy.IsTreeRequest(url), Is.EqualTo(expected));

    [TestCase("https://wiki.deep-lagoon-ss14.ru/wiki-design-assets/logo.png", true)]
    [TestCase("https://wiki.deep-lagoon-ss14.ru/guidebook/in_game/assets/dl-beaker.png", true)]
    [TestCase("https://wiki.deep-lagoon-ss14.ru/ru/guidebook/in_game/assets/dl-beaker.png", true)]
    [TestCase("https://example.com/guidebook/in_game/assets/dl-beaker.png", false)]
    [TestCase("https://wiki.deep-lagoon-ss14.ru/guidebook/in_game/assets_other/image.png", false)]
    [TestCase("https://wiki.deep-lagoon-ss14.ru/graphql", false)]
    public void PublishedArticleAssetsStayOnWikiOrigin(string url, bool expected)
        => Assert.That(WikiNavigationPolicy.IsAsset(url), Is.EqualTo(expected));

    [TestCase("https://docs.example.org/en/manual/jobs", true)]
    [TestCase("https://docs.example.org/en/rules", true)]
    [TestCase("https://docs.example.org/en/manual_other", true)]
    [TestCase("https://wiki.deep-lagoon-ss14.ru/en/manual", false)]
    [TestCase("https://docs.example.org/en/manual?edit=1", false)]
    [TestCase("https://docs.example.org/en/manual/%2fadmin", false)]
    [TestCase("https://user@docs.example.org/en/manual", false)]
    public void ConfiguredOriginRootAndExplicitPagesRemainRestricted(string url, bool expected)
        => Assert.That(WikiNavigationPolicy.IsPage(url, new HashSet<string> { "/en/rules" },
            "https://docs.example.org", "/en/manual"), Is.EqualTo(expected));

    [TestCase("http://docs.example.org")]
    [TestCase("https://docs.example.org/path")]
    [TestCase("https://user@docs.example.org")]
    [TestCase("https://docs.example.org?edit=1")]
    [TestCase("https://docs.example.org:444")]
    public void InvalidConfiguredOriginsAreRejected(string origin)
        => Assert.That(WikiNavigationPolicy.IsOrigin(origin), Is.False);

    [TestCase("/ru/guidebook/in_game/books/ussplaw", true)]
    [TestCase("/ru/guidebook/in_game/books/ussplaw#chapter", false)]
    [TestCase("/ru/guidebook/in_game/books/ussplaw?edit=1", false)]
    [TestCase("/ru/guidebook/in_game/mobs/human", false)]
    [TestCase("/ru/in_game", false)]
    public void BooksOnlyLoadOrReloadTheirOwnDocument(string path, bool expected)
        => Assert.That(WikiNavigationPolicy.IsDocumentNavigation(WikiNavigationPolicy.Origin + path, Pages,
            WikiNavigationPolicy.Origin, "/ru/in_game", "/ru/guidebook/in_game/books/ussplaw"), Is.EqualTo(expected));

    [TestCase("/ru/home")]
    [TestCase("/ru/guidebook/in_game/mobs/human")]
    [TestCase("/ru/rules#main")]
    public void OrdinaryHelpKeepsNavigationAfterABookWasClosed(string path)
        => Assert.That(WikiNavigationPolicy.IsDocumentNavigation(WikiNavigationPolicy.Origin + path, Pages,
            WikiNavigationPolicy.Origin, "/ru/in_game"), Is.True);

    [TestCase("https://example.org/manual?chapter=1", true)]
    [TestCase("http://example.org/manual", true)]
    [TestCase("https://wiki.deep-lagoon-ss14.ru/a", false)]
    [TestCase("https://user@example.org/", false)]
    [TestCase("file:///C:/file", false)]
    [TestCase("javascript:alert(1)", false)]
    public void ExternalArticleLinksUseOnlyWebSchemesAndCannotBypassWikiRoutes(string url, bool expected)
        => Assert.That(WikiNavigationPolicy.IsExternalLink(url), Is.EqualTo(expected));
}
