using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Claims;
using System.Threading.Tasks;
using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Controllers;
using Jellyfin.Plugin.StreamHub.Features.AiSearch.Api;
using Jellyfin.Plugin.StreamHub.Features.AiSearch.History;
using Jellyfin.Plugin.StreamHub.Features.AiSearch.Suggestarr;
using MediaBrowser.Common.Api;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public sealed class RouteAliasAndSecurityTests
{
    private sealed class EmptyHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    [Fact]
    public void StreamHubUiController_ExposesPrimaryAndLegacyRoutes()
    {
        var routes = typeof(StreamHubUiController)
            .GetCustomAttributes<RouteAttribute>()
            .Select(r => r.Template)
            .ToArray();

        routes.Should().Contain("StreamHub/ui");
        routes.Should().Contain("AnimeKai/ui");
    }

    [Fact]
    public void MovieTvController_ExposesPrimaryAndLegacyRoutes()
    {
        var routes = typeof(MovieTvController)
            .GetCustomAttributes<RouteAttribute>()
            .Select(r => r.Template)
            .ToArray();

        routes.Should().Contain("StreamHub/MovieTv");
        routes.Should().Contain("MovieTv");
    }

    [Fact]
    public void CloudStreamController_Download_RequiresElevationPolicy()
    {
        var method = typeof(CloudStreamController).GetMethod(nameof(CloudStreamController.Download));
        method.Should().NotBeNull();

        var authorize = method!.GetCustomAttributes<AuthorizeAttribute>().ToArray();
        authorize.Should().Contain(a => a.Policy == Policies.RequiresElevation);
    }

    [Fact]
    public void SuggestarrController_TestConnection_RequiresElevationPolicy()
    {
        var method = typeof(SuggestarrController).GetMethod(nameof(SuggestarrController.TestConnection));
        method.Should().NotBeNull();

        var authorize = method!.GetCustomAttributes<AuthorizeAttribute>().ToArray();
        authorize.Should().Contain(a => a.Policy == Policies.RequiresElevation);
    }

    [Fact]
    public void AiSearchController_Models_DoesNotHaveAiPopupEndpointAttribute()
    {
        var method = typeof(AiSearchController).GetMethod(nameof(AiSearchController.Models));
        method.Should().NotBeNull();

        method!.GetCustomAttributes<AiPopupEndpointAttribute>(inherit: true).Should().BeEmpty();
    }

    [Fact]
    public void MovieTvController_VerifySignature_FailsClosedWhenSecretEmpty_AndAcceptsValidHmac()
    {
        var exp = DateTimeOffset.UtcNow.AddMinutes(15).ToUnixTimeSeconds();
        var emptySecret = new PluginConfiguration { StreamSigningSecret = string.Empty };
        var whitespaceSecret = new PluginConfiguration { StreamSigningSecret = "   " };

        MovieTvController.VerifySignature(emptySecret, "hianime", "ep-1", "show-1", exp, string.Empty).Should().BeFalse();
        MovieTvController.VerifySignature(emptySecret, "hianime", "ep-1", "show-1", exp, "deadbeef").Should().BeFalse();
        MovieTvController.VerifySignature(whitespaceSecret, "hianime", "ep-1", "show-1", exp, "deadbeef").Should().BeFalse();

        var configured = new PluginConfiguration { StreamSigningSecret = "unit-test-hmac-secret-value" };
        var sig = MovieTvController.CreateSignature(configured, "direct-anime", "1", "12345", exp);
        sig.Should().NotBeNullOrWhiteSpace();
        MovieTvController.VerifySignature(configured, "direct-anime", "1", "12345", exp, sig).Should().BeTrue();
        MovieTvController.VerifySignature(configured, "direct-anime", "2", "12345", exp, sig).Should().BeFalse();
        MovieTvController.VerifySignature(configured, "direct-anime", "1", "12345", DateTimeOffset.UtcNow.AddSeconds(-10).ToUnixTimeSeconds(), sig).Should().BeFalse();
    }

    [Fact]
    public void DirectStreamController_UsesStreamHubRoute()
    {
        var routes = typeof(DirectStreamController)
            .GetCustomAttributes<RouteAttribute>()
            .Select(r => r.Template)
            .ToArray();

        routes.Should().Contain("StreamHub/DirectStream");
    }

    [Fact]
    public void SuggestarrController_GetSuggestarrFeed_RejectsCrossUserAccessForNonAdmin()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"suggestarr_idor_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var appPaths = new Mock<IApplicationPaths>();
            appPaths.SetupGet(p => p.DataPath).Returns(tempDir);
            var ratingStore = new UserRatingStore(appPaths.Object, NullLogger<UserRatingStore>.Instance);
            var client = new SuggestarrClient(new EmptyHttpClientFactory(), NullLogger<SuggestarrClient>.Instance);
            var controller = new SuggestarrController(new Mock<ILibraryManager>().Object, ratingStore, client);

            var callerId = Guid.NewGuid();
            var victimId = Guid.NewGuid();
            var identity = new ClaimsIdentity([new Claim("Jellyfin-UserId", callerId.ToString("N"))], "TestAuth");
            controller.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) }
            };

            var action = controller.GetSuggestarrFeed(victimId);
            action.Result.Should().BeOfType<ForbidResult>();
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void AiMatchesController_GetUser_IgnoresQueryAndHeaderSpoofingWithoutClaim()
    {
        var spoofedId = Guid.NewGuid();
        var userManager = new Mock<IUserManager>();
        var controller = (AiMatchesController)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(AiMatchesController));
        typeof(AiMatchesController)
            .GetField("_userManager", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(controller, userManager.Object);

        var http = new DefaultHttpContext();
        http.Request.QueryString = new QueryString($"?userId={spoofedId:N}");
        http.Request.Headers["X-Emby-UserId"] = spoofedId.ToString("N");
        controller.ControllerContext = new ControllerContext { HttpContext = http };

        var getUser = typeof(AiMatchesController).GetMethod("GetUser", BindingFlags.Instance | BindingFlags.NonPublic);
        getUser.Should().NotBeNull();
        var result = getUser!.Invoke(controller, null);

        result.Should().BeNull();
        userManager.Verify(m => m.GetUserById(It.IsAny<Guid>()), Times.Never);
    }

    [Theory]
    [InlineData("faserf-tokens.css", "text/css")]
    [InlineData("faserf-themes.css", "text/css")]
    [InlineData("ui-core.js", "application/javascript")]
    [InlineData("jellyfin-ui.js", "application/javascript")]
    [InlineData("config-page-rec-prefs.js", "application/javascript")]
    [InlineData("config-section-recommendations.html", "text/html")]
    public void StreamHubUiController_AllowlistServesV114Assets(string asset, string expectedContentTypePrefix)
    {
        var controller = new StreamHubUiController();
        var result = controller.GetUiAsset(asset);

        var content = result.Should().BeOfType<ContentResult>().Subject;
        content.ContentType.Should().StartWith(expectedContentTypePrefix);
        content.Content.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void StreamHubUiController_RejectsUnknownOrTraversalAsset()
    {
        var controller = new StreamHubUiController();

        controller.GetUiAsset("../Plugin.cs").Should().BeOfType<NotFoundResult>();
        controller.GetUiAsset("does-not-exist.js").Should().BeOfType<NotFoundResult>();
    }

    [Fact]
    public void SourceFiles_DoNotContainPrivateHostnamesOrHardcodedHostDataPaths()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Jellyfin.Plugin.StreamHub", "Jellyfin.Plugin.StreamHub.csproj")))
        {
            dir = dir.Parent;
        }

        dir.Should().NotBeNull("repository root should be discoverable from test output directory");
        var sourceRoot = Path.Combine(dir!.FullName, "Jellyfin.Plugin.StreamHub");
        var forbidden = new[] { "/opt/docker/data/", "fabiseitz.de" };

        var violations = Directory.EnumerateFiles(sourceRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                        && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .SelectMany(path =>
            {
                var text = File.ReadAllText(path);
                return forbidden
                    .Where(token => text.Contains(token, StringComparison.OrdinalIgnoreCase))
                    .Select(token => $"{Path.GetRelativePath(dir.FullName, path)} contains '{token}'");
            })
            .ToArray();

        violations.Should().BeEmpty();
    }
}
