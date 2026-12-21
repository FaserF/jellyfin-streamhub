using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MediaBrowser.Common.Api;

using Jellyfin.Plugin.StreamHub.Features.Streaming.Configuration;

namespace Jellyfin.Plugin.StreamHub.Features.Streaming;

public sealed record MusicSaveStatus(string User, string Album, string Artist, string State, int Saved, int Total, string? Note);
public sealed record MusicSavesResponse(string? Folder, bool Writable, IReadOnlyList<string> Libraries, IReadOnlyList<MusicSaveStatus> Saves);

[ApiController]
[Authorize(Policy = Policies.RequiresElevation)]
[Route("StreamHub/MusicSaves")]
public sealed class MusicSavesController(MusicSaver saver, MusicLibraryStore store, MediaBrowser.Controller.Library.IUserManager users) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<MusicSavesResponse>> Get(CancellationToken ct)
    {
        var saves = new List<MusicSaveStatus>();
        foreach (var id in (StreamingRuntime.Config.AllowedUserIds).Select(v => Guid.TryParse(v, out var g) ? g : Guid.Empty).Where(StreamingRuntime.Allows).Distinct())
        {
            var name = users.GetUserById(id)?.Username ?? id.ToString("N");
            saves.AddRange((await store.ReadAsync(id, ct)).Saves.OrderByDescending(s => s.Queued).Take(50)
                .Select(s => new MusicSaveStatus(name, s.Title, s.Artist, s.State, s.Saved, s.Total, s.Note)));
        }
        return Ok(new MusicSavesResponse(MusicSaver.Folder, MusicSaver.Folder is { } folder && MusicSaver.Writable(folder), saver.Libraries(), saves));
    }

    [HttpPost("QueueStarred")]
    public async Task<ActionResult<int>> QueueStarred(CancellationToken ct) => MusicSaver.Enabled ? Ok(await saver.QueueStarredAsync(ct)) : Ok(0);
}
