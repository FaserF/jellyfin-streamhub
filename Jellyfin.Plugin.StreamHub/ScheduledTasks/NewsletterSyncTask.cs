using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Services.Newsletter;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.ScheduledTasks;

/// <summary>
/// Scheduled task that sends the built-in StreamHub Jellyfin Newsletter.
/// </summary>
public sealed class NewsletterSyncTask : IScheduledTask
{
    private readonly JellyfinNewsletterService _newsletterService;
    private readonly ILogger<NewsletterSyncTask> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="NewsletterSyncTask"/> class.
    /// </summary>
    public NewsletterSyncTask(JellyfinNewsletterService newsletterService, ILogger<NewsletterSyncTask> logger)
    {
        _newsletterService = newsletterService;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "Send Jellyfin Newsletter";

    /// <inheritdoc />
    public string Key => "StreamHubNewsletter";

    /// <inheritdoc />
    public string Description => "Sends the StreamHub highlights email for newly added Jellyfin and Emby media with per-user preferences and signed unsubscribe links.";

    /// <inheritdoc />
    public string Category => "StreamHub";

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration;
        if (config == null || !config.EnableNewsletter)
        {
            _logger.LogInformation("NewsletterSyncTask skipped: newsletter is disabled.");
            progress.Report(100);
            return;
        }

        progress.Report(10);
        var (sent, movies, series, message) = await _newsletterService
            .SendNewsletterAsync(config, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        _logger.LogInformation("NewsletterSyncTask completed (sent={Sent}, movies={Movies}, series={Series}): {Message}",
            sent, movies, series, message);
        progress.Report(100);
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => new[]
    {
        new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.WeeklyTrigger,
            DayOfWeek = DayOfWeek.Friday,
            TimeOfDayTicks = TimeSpan.FromHours(13).Ticks
        }
    };
}
