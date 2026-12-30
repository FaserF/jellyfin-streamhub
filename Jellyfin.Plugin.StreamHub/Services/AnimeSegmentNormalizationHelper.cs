using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaSegments;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Pure helper for normalizing anime media segments, extending trailing outros over EN/dub credits,
/// detecting Jellyfin auto-generated 5-minute dummy chapters, and building clamped timeline chapters.
/// </summary>
public static partial class AnimeSegmentNormalizationHelper
{
    private static readonly long MinSegmentDurationTicks = TimeSpan.FromSeconds(3).Ticks;
    private static readonly long MinChapterSpacingTicks = TimeSpan.FromSeconds(5).Ticks;
    private static readonly long PrologueThresholdTicks = TimeSpan.FromSeconds(5).Ticks;
    private static readonly long AfterCreditsMinTicks = TimeSpan.FromSeconds(10).Ticks;
    private static readonly long TailAlreadyAtEofTicks = TimeSpan.FromSeconds(1).Ticks;
    private static readonly long PostOutroToleranceTicks = TimeSpan.FromSeconds(2).Ticks;
    private static readonly long MinDummyIntervalTicks = TimeSpan.FromSeconds(295).Ticks;
    private static readonly long MaxDummyIntervalTicks = TimeSpan.FromSeconds(305).Ticks;

    [GeneratedRegex(@"^(?:Kapitel|Chapter)\s+\d+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DummyChapterNameRegex();

    /// <summary>
    /// Normalizes, clamps, deduplicates, resolves overlaps, and optionally extends trailing anime outro segments to EOF.
    /// </summary>
    public static List<MediaSegmentDto> NormalizeSegments(
        Guid itemId,
        IReadOnlyList<MediaSegmentDto> raw,
        long? effectiveDurationTicks,
        bool extendOutroToEof = true,
        int maxTailExtensionSeconds = 90,
        bool treatShortTrailingAsOutro = false,
        int shortTrailingMaxSeconds = 5)
    {
        if (raw == null || raw.Count == 0)
        {
            return new List<MediaSegmentDto>();
        }

        var hasDuration = effectiveDurationTicks is > 0;
        var duration = hasDuration ? effectiveDurationTicks!.Value : 0L;

        // 1. Clone, clamp, and filter degenerate segments (< 3s)
        var cleaned = new List<MediaSegmentDto>(raw.Count);
        foreach (var seg in raw)
        {
            if (seg == null)
            {
                continue;
            }

            var start = Math.Max(0, seg.StartTicks);
            var end = seg.EndTicks;
            if (hasDuration)
            {
                if (start >= duration)
                {
                    continue;
                }

                if (end > duration)
                {
                    end = duration;
                }
            }

            if (end - start < MinSegmentDurationTicks)
            {
                continue;
            }

            cleaned.Add(new MediaSegmentDto
            {
                Id = seg.Id == Guid.Empty ? Guid.NewGuid() : seg.Id,
                ItemId = itemId != Guid.Empty ? itemId : seg.ItemId,
                Type = seg.Type,
                StartTicks = start,
                EndTicks = end
            });
        }

        if (cleaned.Count == 0)
        {
            return cleaned;
        }

        // 2. Merge overlapping / duplicate segments of the same type
        var merged = new List<MediaSegmentDto>();
        foreach (var group in cleaned.GroupBy(s => s.Type))
        {
            var ordered = group.OrderBy(s => s.StartTicks).ThenBy(s => s.EndTicks).ToList();
            var current = ordered[0];
            for (var i = 1; i < ordered.Count; i++)
            {
                var next = ordered[i];
                if (next.StartTicks <= current.EndTicks)
                {
                    current.EndTicks = Math.Max(current.EndTicks, next.EndTicks);
                }
                else
                {
                    merged.Add(current);
                    current = next;
                }
            }

            merged.Add(current);
        }

        // 3. Resolve cross-type overlap: Recap ending inside Intro is trimmed to Intro.StartTicks
        var intros = merged.Where(s => s.Type == MediaSegmentType.Intro).OrderBy(s => s.StartTicks).ToList();
        if (intros.Count > 0)
        {
            for (var i = merged.Count - 1; i >= 0; i--)
            {
                var seg = merged[i];
                if (seg.Type != MediaSegmentType.Recap)
                {
                    continue;
                }

                var overlappingIntro = intros.FirstOrDefault(op => op.StartTicks > seg.StartTicks && op.StartTicks < seg.EndTicks);
                if (overlappingIntro != null)
                {
                    seg.EndTicks = overlappingIntro.StartTicks;
                    if (seg.EndTicks - seg.StartTicks < MinSegmentDurationTicks)
                    {
                        merged.RemoveAt(i);
                    }
                }
            }
        }

        // 4. Extend trailing Outro segment to EOF to absorb EN/dub credits unless a Preview/Intro/Recap follows
        var clampedMaxTail = Math.Clamp(maxTailExtensionSeconds, 0, 300);
        if (extendOutroToEof && hasDuration && clampedMaxTail > 0)
        {
            var lastOutro = merged
                .Where(s => s.Type == MediaSegmentType.Outro)
                .OrderByDescending(s => s.EndTicks)
                .FirstOrDefault();

            if (lastOutro != null && lastOutro.EndTicks < duration)
            {
                var tailGap = duration - lastOutro.EndTicks;
                var maxTailTicks = TimeSpan.FromSeconds(clampedMaxTail).Ticks;
                var hasFollowingContent = merged.Any(s =>
                    s != lastOutro &&
                    s.Type is MediaSegmentType.Preview or MediaSegmentType.Intro or MediaSegmentType.Recap &&
                    s.StartTicks >= lastOutro.EndTicks - PostOutroToleranceTicks);

                if (!hasFollowingContent && tailGap <= maxTailTicks)
                {
                    lastOutro.EndTicks = duration;
                }
            }
        }

        var result = merged.OrderBy(s => s.StartTicks).ThenBy(s => s.Type).ToList();
        return treatShortTrailingAsOutro && hasDuration
            ? ApplyShortTrailingOutroRule(itemId, result, effectiveDurationTicks, shortTrailingMaxSeconds)
            : result;
    }

    /// <summary>
    /// Absorbs or converts short trailing episode regions (&lt;= <paramref name="maxSeconds"/>s at EOF,
    /// such as brief post-outro previews or trailing gaps) into Outro segments so auto-skip advances cleanly.
    /// Episodes with no Outro and no Preview are left untouched.
    /// </summary>
    public static List<MediaSegmentDto> ApplyShortTrailingOutroRule(
        Guid itemId,
        IReadOnlyList<MediaSegmentDto> segments,
        long? effectiveDurationTicks,
        int maxSeconds = 5)
    {
        if (segments == null || segments.Count == 0)
        {
            return new List<MediaSegmentDto>();
        }

        if (effectiveDurationTicks is not > 0)
        {
            return segments.Where(s => s != null).Select(s => new MediaSegmentDto
            { Id = s.Id, ItemId = s.ItemId, Type = s.Type, StartTicks = s.StartTicks, EndTicks = s.EndTicks }).ToList();
        }

        var thresholdTicks = TimeSpan.FromSeconds(Math.Clamp(maxSeconds, 1, 30)).Ticks;
        var duration = effectiveDurationTicks.Value;

        var result = new List<MediaSegmentDto>(segments.Count);
        foreach (var seg in segments)
        {
            if (seg == null) continue;
            var start = Math.Max(0, seg.StartTicks);
            var end = Math.Min(seg.EndTicks, duration);
            if (end <= start) continue;
            result.Add(new MediaSegmentDto
            {
                Id = seg.Id == Guid.Empty ? Guid.NewGuid() : seg.Id,
                ItemId = itemId != Guid.Empty ? itemId : seg.ItemId,
                Type = seg.Type,
                StartTicks = start,
                EndTicks = end
            });
        }

        if (result.Count == 0) return result;

        var lastOutro = result.Where(s => s.Type == MediaSegmentType.Outro).OrderByDescending(s => s.EndTicks).FirstOrDefault();
        if (lastOutro != null)
        {
            var following = result.Where(s => s != lastOutro && s.StartTicks >= lastOutro.EndTicks - PostOutroToleranceTicks).OrderBy(s => s.StartTicks).ToList();
            if (following.Count == 0)
            {
                var tailGap = duration - lastOutro.EndTicks;
                if (tailGap > 0 && tailGap <= thresholdTicks) lastOutro.EndTicks = duration;
            }
            else if (following.All(s => s.Type == MediaSegmentType.Preview))
            {
                if (duration - lastOutro.EndTicks <= thresholdTicks)
                {
                    foreach (var p in following) result.Remove(p);
                    lastOutro.EndTicks = duration;
                }
                else
                {
                    var lastPreview = following[^1];
                    var tailAfterPreview = duration - lastPreview.EndTicks;
                    if (tailAfterPreview > TailAlreadyAtEofTicks && tailAfterPreview <= thresholdTicks)
                    {
                        result.Add(new MediaSegmentDto
                        {
                            Id = Guid.NewGuid(),
                            ItemId = itemId != Guid.Empty ? itemId : lastPreview.ItemId,
                            Type = MediaSegmentType.Outro,
                            StartTicks = lastPreview.EndTicks,
                            EndTicks = duration
                        });
                    }
                }
            }
        }
        else
        {
            var lastSeg = result.OrderByDescending(s => s.EndTicks).First();
            if (lastSeg.Type == MediaSegmentType.Preview)
            {
                if (duration - lastSeg.StartTicks > 0 && duration - lastSeg.StartTicks <= thresholdTicks)
                {
                    lastSeg.Type = MediaSegmentType.Outro;
                    lastSeg.EndTicks = duration;
                }
                else if (duration - lastSeg.EndTicks > TailAlreadyAtEofTicks && duration - lastSeg.EndTicks <= thresholdTicks)
                {
                    result.Add(new MediaSegmentDto
                    {
                        Id = Guid.NewGuid(),
                        ItemId = itemId != Guid.Empty ? itemId : lastSeg.ItemId,
                        Type = MediaSegmentType.Outro,
                        StartTicks = lastSeg.EndTicks,
                        EndTicks = duration
                    });
                }
            }
        }

        return result.OrderBy(s => s.StartTicks).ThenBy(s => s.Type).ToList();
    }

    /// <summary>
    /// Detects whether existing Jellyfin chapters are empty or auto-generated 5-minute dummy chapters
    /// (e.g. "Kapitel 1" 0:00, "Kapitel 2" 5:00, "Kapitel 3" 10:00). Genuine embedded chapters return false.
    /// </summary>
    public static bool AreDummyChapters(IReadOnlyList<ChapterInfo>? existing)
    {
        if (existing == null || existing.Count == 0)
        {
            return true;
        }

        if (existing.Count < 2)
        {
            return false;
        }

        if (existing[0].StartPositionTicks != 0)
        {
            return false;
        }

        for (var i = 0; i < existing.Count; i++)
        {
            var name = existing[i].Name?.Trim() ?? string.Empty;
            if (!DummyChapterNameRegex().IsMatch(name))
            {
                return false;
            }

            if (i > 0)
            {
                var delta = existing[i].StartPositionTicks - existing[i - 1].StartPositionTicks;
                if (delta < MinDummyIntervalTicks || delta > MaxDummyIntervalTicks)
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Builds clean, monotonically ordered Jellyfin timeline chapters from normalized media segments.
    /// Strictly clamps positions below EOF - 1s and enforces at least 5s spacing.
    /// </summary>
    public static List<ChapterInfo> BuildChapters(IReadOnlyList<MediaSegmentDto> segments, long? effectiveDurationTicks)
    {
        var chapters = new List<ChapterInfo>();
        if (segments == null || segments.Count == 0)
        {
            return chapters;
        }

        var hasDuration = effectiveDurationTicks is > 0;
        var maxChapterTick = hasDuration
            ? Math.Max(0, effectiveDurationTicks!.Value - TailAlreadyAtEofTicks)
            : long.MaxValue;

        var ordered = segments.OrderBy(s => s.StartTicks).ToList();
        var candidates = new List<(string Name, long Position)>();

        if (ordered[0].StartTicks > PrologueThresholdTicks)
        {
            candidates.Add(("Prologue", 0));
        }

        var lastOutro = ordered
            .Where(s => s.Type == MediaSegmentType.Outro)
            .OrderByDescending(s => s.EndTicks)
            .FirstOrDefault();

        for (var i = 0; i < ordered.Count; i++)
        {
            var seg = ordered[i];
            var label = seg.Type switch
            {
                MediaSegmentType.Intro => "Opening / Intro",
                MediaSegmentType.Outro => "Ending / Outro",
                MediaSegmentType.Recap => "Recap",
                MediaSegmentType.Preview => "Preview",
                _ => "Segment"
            };

            candidates.Add((label, Math.Max(0, seg.StartTicks)));

            if (seg.Type is MediaSegmentType.Intro or MediaSegmentType.Recap)
            {
                var nextStart = i + 1 < ordered.Count ? ordered[i + 1].StartTicks : long.MaxValue;
                if (nextStart - seg.EndTicks >= AfterCreditsMinTicks)
                {
                    candidates.Add(("Episode", seg.EndTicks));
                }
            }
            else if (seg == lastOutro && hasDuration)
            {
                var hasFollowingPreview = ordered.Any(s =>
                    s.Type == MediaSegmentType.Preview &&
                    s.StartTicks >= seg.EndTicks - PostOutroToleranceTicks);
                if (!hasFollowingPreview && (effectiveDurationTicks!.Value - seg.EndTicks) >= AfterCreditsMinTicks)
                {
                    candidates.Add(("After Credits", seg.EndTicks));
                }
            }
        }

        foreach (var (name, pos) in candidates.OrderBy(c => c.Position))
        {
            if (hasDuration && pos >= maxChapterTick)
            {
                continue;
            }

            if (chapters.Count > 0 && (pos - chapters[^1].StartPositionTicks) < MinChapterSpacingTicks)
            {
                continue;
            }

            chapters.Add(new ChapterInfo
            {
                Name = name,
                StartPositionTicks = pos
            });
        }

        return chapters;
    }

    /// <summary>
    /// Determines whether existing segments for an anime episode are missing, incomplete, or need trailing outro EN-credits extension.
    /// </summary>
    public static bool NeedsRefresh(
        IReadOnlyList<MediaSegmentDto>? existing,
        long? runTimeTicks,
        bool extendOutroToEof = true,
        int maxTailExtensionSeconds = 90,
        bool treatShortTrailingAsOutro = false,
        int shortTrailingMaxSeconds = 5)
    {
        if (existing == null || existing.Count == 0)
        {
            return true;
        }

        var hasIntro = existing.Any(s => s.Type == MediaSegmentType.Intro);
        var hasOutro = existing.Any(s => s.Type == MediaSegmentType.Outro);
        if (!hasIntro || !hasOutro)
        {
            return true;
        }

        var clampedMaxTail = Math.Clamp(maxTailExtensionSeconds, 0, 300);
        if (extendOutroToEof && runTimeTicks is > 0 && clampedMaxTail > 0)
        {
            var lastOutro = existing
                .Where(s => s.Type == MediaSegmentType.Outro)
                .OrderByDescending(s => s.EndTicks)
                .FirstOrDefault();

            if (lastOutro != null && lastOutro.EndTicks < runTimeTicks.Value)
            {
                var tailGap = runTimeTicks.Value - lastOutro.EndTicks;
                var maxTailTicks = TimeSpan.FromSeconds(clampedMaxTail).Ticks;
                var hasFollowingPreview = existing.Any(s =>
                    s.Type is MediaSegmentType.Preview or MediaSegmentType.Intro or MediaSegmentType.Recap &&
                    s.StartTicks >= lastOutro.EndTicks - PostOutroToleranceTicks);

                if (!hasFollowingPreview && tailGap > TailAlreadyAtEofTicks && tailGap <= maxTailTicks)
                {
                    return true;
                }
            }
        }

        if (treatShortTrailingAsOutro && runTimeTicks is > 0)
        {
            var orig = existing.OrderBy(s => s.StartTicks).ThenBy(s => s.Type).ToList();
            var adjusted = ApplyShortTrailingOutroRule(Guid.Empty, existing, runTimeTicks, shortTrailingMaxSeconds);
            if (adjusted.Count != orig.Count)
            {
                return true;
            }

            for (var i = 0; i < adjusted.Count; i++)
            {
                if (adjusted[i].Type != orig[i].Type ||
                    Math.Abs(adjusted[i].EndTicks - orig[i].EndTicks) > TailAlreadyAtEofTicks)
                {
                    return true;
                }
            }
        }

        return false;
    }
}
