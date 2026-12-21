using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;

namespace Jellyfin.Plugin.StreamHub.Controllers;

/// <summary>
/// Moves the <c>apikey</c> query parameter into <see cref="HttpContext.Items"/> for StreamHub ArrBridge
/// endpoints before Jellyfin's global <c>CustomAuthenticationHandler</c> runs, preventing spurious
/// <c>Invalid token.</c> log entries from Sonarr, Radarr, and Prowlarr polling.
/// </summary>
public sealed class ArrBridgeApiKeyRewriteStartupFilter : IStartupFilter
{
    /// <summary>
    /// <see cref="HttpContext.Items"/> key holding the captured ArrBridge <c>apikey</c>.
    /// </summary>
    public const string ArrApiKeyItemKey = "StreamHub.ArrApiKey";

    private static readonly string[] ArrBridgePrefixes =
    [
        "/AnimeKai/Sabnzbd",
        "/StreamHub/Sabnzbd",
        "/AnimeKai/Newznab",
        "/StreamHub/Newznab",
    ];

    /// <inheritdoc />
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        return app =>
        {
            app.Use(RewriteArrBridgeApiKeyAsync);
            next(app);
        };
    }

    internal static Task RewriteArrBridgeApiKeyAsync(HttpContext context, RequestDelegate next)
    {
        var path = context.Request.Path.Value;
        if (!string.IsNullOrEmpty(path) &&
            IsArrBridgePath(path) &&
            context.Request.Query.Count > 0)
        {
            var matched = false;
            var kept = new List<KeyValuePair<string, string>>(context.Request.Query.Count);
            foreach (var kvp in context.Request.Query)
            {
                if (string.Equals(kvp.Key, "apikey", StringComparison.OrdinalIgnoreCase))
                {
                    if (!matched)
                    {
                        context.Items[ArrApiKeyItemKey] = kvp.Value.ToString();
                        matched = true;
                    }

                    continue;
                }

                foreach (var val in kvp.Value)
                {
                    kept.Add(new KeyValuePair<string, string>(kvp.Key, val ?? string.Empty));
                }
            }

            if (matched)
            {
                context.Request.QueryString = new QueryBuilder(kept).ToQueryString();
            }
        }

        return next(context);
    }

    internal static bool IsArrBridgePath(string path) =>
        ArrBridgePrefixes.Any(prefix => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
}
