using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Providers.Consumet;

/// <summary>
/// Automatically repairs local TV/Anime episodes in Jellyfin whose filename clearly contains SxxEyy
/// (e.g. upgraded scene releases with stale locked sidecar NFOs) but whose Jellyfin DB row is missing
/// ParentIndexNumber or IndexNumber or stuck with IsLocked = true.
/// </summary>
internal static partial class EpisodeNumberRepairHelper
{
    [GeneratedRegex(@"(?:^|[\s._\-\[\(])S(?<season>\d{1,2})[\s._\-]*E(?<ep>\d{1,3})(?:$|[\s._\-\]\)])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SeasonEpisodeRx();

    internal static bool TryParseSeasonEpisode(string? path, out int season, out int episode)
    {
        season = 0;
        episode = 0;
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var fileName = Path.GetFileNameWithoutExtension(path);
        var match = SeasonEpisodeRx().Match(fileName);
        if (!match.Success)
        {
            return false;
        }

        if (!int.TryParse(match.Groups["season"].Value, out season) ||
            !int.TryParse(match.Groups["ep"].Value, out episode))
        {
            return false;
        }

        return season >= 0 && episode > 0;
    }

    internal static async Task<int> RepairMissingEpisodeNumbersInDbAsync(ILibraryManager libraryManager, ILogger logger, CancellationToken cancellationToken = default)
    {
        var repaired = 0;
        try
        {
            var episodes = libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Episode },
                IsVirtualItem = false
            }).OfType<Episode>().ToList();

            foreach (var ep in episodes)
            {
                if (string.IsNullOrWhiteSpace(ep.Path) || AnimeKaiNfoReader.IsExternalPluginLibraryPath(ep.Path))
                {
                    continue;
                }

                var isFanEdit = AnimeKaiNfoReader.IsFanEditPath(ep.Path);
                var missingNumbers = ep.ParentIndexNumber is null || ep.IndexNumber is null;
                var falselyLocked = ep.IsLocked && !isFanEdit;
                if (!missingNumbers && !falselyLocked)
                {
                    continue;
                }

                var hasParsed = TryParseSeasonEpisode(ep.Path, out var season, out var episode);
                if (missingNumbers && !hasParsed)
                {
                    continue;
                }

                try
                {
                    var nfoPath = Path.ChangeExtension(ep.Path, ".nfo");
                    if (File.Exists(nfoPath))
                    {
                        var text = File.ReadAllText(nfoPath);
                        var updated = Regex.Replace(text, @"<lockdata>\s*true\s*</lockdata>", "<lockdata>false</lockdata>", RegexOptions.IgnoreCase);
                        if (missingNumbers && hasParsed && !Regex.IsMatch(updated, @"<season>\s*\d+\s*</season>", RegexOptions.IgnoreCase))
                        {
                            updated = Regex.Replace(updated, @"</episodedetails>", $"  <season>{season}</season>\n  <episode>{episode}</episode>\n</episodedetails>", RegexOptions.IgnoreCase);
                        }
                        if (!string.Equals(text, updated, StringComparison.Ordinal))
                        {
                            File.WriteAllText(nfoPath, updated, new System.Text.UTF8Encoding(false));
                        }
                    }
                }
                catch (IOException ex)
                {
                    logger.LogDebug(ex, "Could not repair sidecar NFO for {Path}", ep.Path);
                }

                ep.IsLocked = false;
                if (missingNumbers && hasParsed)
                {
                    ep.ParentIndexNumber = season;
                    ep.IndexNumber = episode;
                }

                await libraryManager.UpdateItemAsync(ep, ep.GetParent(), ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
                repaired++;
            }

            if (repaired > 0)
            {
                logger.LogInformation("EpisodeNumberRepairHelper repaired {Count} episode(s) missing season/episode numbers.", repaired);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "EpisodeNumberRepairHelper failed while scanning episodes.");
        }

        return repaired;
    }
}
