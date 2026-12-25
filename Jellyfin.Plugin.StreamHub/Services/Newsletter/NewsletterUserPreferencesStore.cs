using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;

namespace Jellyfin.Plugin.StreamHub.Services.Newsletter;

/// <summary>
/// Per-user newsletter subscription and delivery preferences.
/// </summary>
public sealed class NewsletterUserPreference
{
    public Guid UserId { get; set; }
    public string Username { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public bool? IncludeAnime { get; set; }
    public bool IncludeWatchedOrInProgress { get; set; } = false;
    public string ContentScope { get; set; } = "all";
    public string Frequency { get; set; } = "weekly";
    public string? Language { get; set; }
    public string? EmailOverride { get; set; }
    public DateTime? LastSentUtc { get; set; }
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Thread-safe JSON store for per-user newsletter preferences and signed HMAC-SHA256 unsubscribe tokens.
/// </summary>
public sealed class NewsletterUserPreferencesStore
{
    private const string PreferencesFileName = "newsletter_user_preferences.json";
    private const string SecretFileName = "newsletter_hmac_secret.key";
    private const int TokenExpiryDays = 90;

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    private readonly string? _dataDirectoryOverride;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _secretLock = new();
    private byte[]? _cachedGeneratedSecret;

    public NewsletterUserPreferencesStore(string? dataDirectoryOverride = null) => _dataDirectoryOverride = dataDirectoryOverride;

    private string DataDirectory => !string.IsNullOrWhiteSpace(_dataDirectoryOverride)
        ? _dataDirectoryOverride!
        : (Plugin.Instance?.DataFolderPath ?? Path.Combine(Path.GetTempPath(), "streamhub"));

    private string PreferencesPath => Path.Combine(DataDirectory, PreferencesFileName);
    private string SecretPath => Path.Combine(DataDirectory, SecretFileName);

    public async Task<NewsletterUserPreference?> GetAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty) return null;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return LoadLocked().TryGetValue(userId, out var pref) ? Clone(pref) : null;
        }
        finally { _gate.Release(); }
    }

    public async Task<NewsletterUserPreference> GetOrDefaultAsync(Guid userId, string? username = null, CancellationToken cancellationToken = default)
    {
        var existing = await GetAsync(userId, cancellationToken).ConfigureAwait(false);
        if (existing != null)
        {
            if (string.IsNullOrWhiteSpace(existing.Username) && !string.IsNullOrWhiteSpace(username)) existing.Username = username.Trim();
            return existing;
        }

        return new NewsletterUserPreference { UserId = userId, Username = (username ?? string.Empty).Trim(), UpdatedUtc = DateTime.UtcNow };
    }

    public async Task<IReadOnlyList<NewsletterUserPreference>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return LoadLocked().Values.Select(Clone).ToList(); }
        finally { _gate.Release(); }
    }

    public async Task<NewsletterUserPreference> UpsertAsync(NewsletterUserPreference preference, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preference);
        if (preference.UserId == Guid.Empty) throw new ArgumentException("UserId must not be empty.", nameof(preference));

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var dict = LoadLocked();
            var normalized = Normalize(preference);
            if (dict.TryGetValue(normalized.UserId, out var existing))
            {
                normalized.LastSentUtc ??= existing.LastSentUtc;
                if (string.IsNullOrWhiteSpace(normalized.Username)) normalized.Username = existing.Username;
            }

            normalized.UpdatedUtc = DateTime.UtcNow;
            dict[normalized.UserId] = normalized;
            SaveAtomicLocked(dict);
            return Clone(normalized);
        }
        finally { _gate.Release(); }
    }

    public async Task<NewsletterUserPreference> MarkUnsubscribedAsync(Guid userId, string? username = null, CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty) throw new ArgumentException("UserId must not be empty.", nameof(userId));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var dict = LoadLocked();
            if (!dict.TryGetValue(userId, out var pref)) pref = new NewsletterUserPreference { UserId = userId, Username = (username ?? string.Empty).Trim() };
            else if (!string.IsNullOrWhiteSpace(username)) pref.Username = username.Trim();

            pref.Enabled = false;
            pref.UpdatedUtc = DateTime.UtcNow;
            dict[userId] = pref;
            SaveAtomicLocked(dict);
            return Clone(pref);
        }
        finally { _gate.Release(); }
    }

    public async Task MarkSentAsync(Guid userId, string? username, DateTime sentUtc, CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty) return;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var dict = LoadLocked();
            if (!dict.TryGetValue(userId, out var pref)) pref = new NewsletterUserPreference { UserId = userId, Username = (username ?? string.Empty).Trim(), Enabled = true };
            else if (!string.IsNullOrWhiteSpace(username)) pref.Username = username.Trim();

            pref.LastSentUtc = sentUtc.ToUniversalTime();
            pref.UpdatedUtc = DateTime.UtcNow;
            dict[userId] = pref;
            SaveAtomicLocked(dict);
        }
        finally { _gate.Release(); }
    }

    public string CreateUnsubscribeToken(Guid userId, PluginConfiguration? config = null, DateTime? nowUtc = null)
    {
        if (userId == Guid.Empty) throw new ArgumentException("UserId must not be empty.", nameof(userId));
        var now = (nowUtc ?? DateTime.UtcNow).ToUniversalTime();
        var expUnix = new DateTimeOffset(now.AddDays(TokenExpiryDays)).ToUnixTimeSeconds();
        var payloadBytes = Utf8NoBom.GetBytes($"{userId:N}|{expUnix.ToString(CultureInfo.InvariantCulture)}");

        using var hmac = new HMACSHA256(GetOrCreateSigningSecret(config));
        return $"{Base64UrlEncode(payloadBytes)}.{Base64UrlEncode(hmac.ComputeHash(payloadBytes))}";
    }

    public bool ValidateUnsubscribeToken(string? token, out Guid userId, PluginConfiguration? config = null, DateTime? nowUtc = null)
    {
        userId = Guid.Empty;
        if (string.IsNullOrWhiteSpace(token)) return false;
        var parts = token.Trim().Split('.');
        if (parts.Length != 2 || !TryBase64UrlDecode(parts[0], out var payloadBytes) || !TryBase64UrlDecode(parts[1], out var providedSig)) return false;

        using var hmac = new HMACSHA256(GetOrCreateSigningSecret(config));
        var expectedSig = hmac.ComputeHash(payloadBytes);
        if (providedSig.Length != expectedSig.Length || !CryptographicOperations.FixedTimeEquals(providedSig, expectedSig)) return false;

        var fields = Utf8NoBom.GetString(payloadBytes).Split('|');
        if (fields.Length != 2 || !Guid.TryParseExact(fields[0], "N", out var parsedId) || parsedId == Guid.Empty ||
            !long.TryParse(fields[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var expUnix)) return false;

        var nowUnix = new DateTimeOffset((nowUtc ?? DateTime.UtcNow).ToUniversalTime()).ToUnixTimeSeconds();
        if (expUnix < nowUnix) return false;

        userId = parsedId;
        return true;
    }

    private byte[] GetOrCreateSigningSecret(PluginConfiguration? config)
    {
        var configured = config?.StreamSigningSecret ?? Plugin.Instance?.Configuration?.StreamSigningSecret;
        if (!string.IsNullOrWhiteSpace(configured)) return Utf8NoBom.GetBytes(configured.Trim());

        lock (_secretLock)
        {
            if (_cachedGeneratedSecret is { Length: >= 32 }) return _cachedGeneratedSecret;
            if (File.Exists(SecretPath))
            {
                try
                {
                    var decoded = Convert.FromBase64String(File.ReadAllText(SecretPath, Utf8NoBom).Trim());
                    if (decoded.Length >= 32) { _cachedGeneratedSecret = decoded; return decoded; }
                }
                catch (Exception ex) when (ex is IOException or FormatException) { /* regenerate */ }
            }

            Directory.CreateDirectory(DataDirectory);
            var generated = RandomNumberGenerator.GetBytes(32);
            var tmp = $"{SecretPath}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tmp, Convert.ToBase64String(generated), Utf8NoBom);
            File.Move(tmp, SecretPath, overwrite: true);
            _cachedGeneratedSecret = generated;
            return generated;
        }
    }

    private Dictionary<Guid, NewsletterUserPreference> LoadLocked()
    {
        if (!File.Exists(PreferencesPath)) return new Dictionary<Guid, NewsletterUserPreference>();
        try
        {
            var list = JsonSerializer.Deserialize<List<NewsletterUserPreference>>(File.ReadAllText(PreferencesPath, Utf8NoBom), JsonOptions);
            var result = new Dictionary<Guid, NewsletterUserPreference>();
            if (list != null)
            {
                foreach (var item in list)
                {
                    if (item.UserId != Guid.Empty) result[item.UserId] = Normalize(item);
                }
            }

            return result;
        }
        catch (Exception ex) when (ex is IOException or JsonException) { return new Dictionary<Guid, NewsletterUserPreference>(); }
    }

    private void SaveAtomicLocked(Dictionary<Guid, NewsletterUserPreference> dict)
    {
        Directory.CreateDirectory(DataDirectory);
        var ordered = dict.Values.OrderBy(p => p.Username, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.UserId).ToList();
        var tmpPath = $"{PreferencesPath}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(tmpPath, JsonSerializer.Serialize(ordered, JsonOptions), Utf8NoBom);
        File.Move(tmpPath, PreferencesPath, overwrite: true);
    }

    private static NewsletterUserPreference Normalize(NewsletterUserPreference p)
    {
        var scope = (p.ContentScope ?? "all").Trim().ToLowerInvariant();
        var freq = (p.Frequency ?? "weekly").Trim().ToLowerInvariant();
        var lang = string.IsNullOrWhiteSpace(p.Language) ? null : p.Language.Trim().ToLowerInvariant();
        return new NewsletterUserPreference
        {
            UserId = p.UserId, Username = (p.Username ?? string.Empty).Trim(), Enabled = p.Enabled, IncludeAnime = p.IncludeAnime,
            IncludeWatchedOrInProgress = p.IncludeWatchedOrInProgress,
            ContentScope = scope is "all" or "movies" or "series" ? scope : "all",
            Frequency = freq is "weekly" or "biweekly" or "monthly" ? freq : "weekly",
            Language = lang is "de" or "en" ? lang : null,
            EmailOverride = string.IsNullOrWhiteSpace(p.EmailOverride) ? null : p.EmailOverride.Trim(),
            LastSentUtc = p.LastSentUtc?.ToUniversalTime(),
            UpdatedUtc = p.UpdatedUtc == default ? DateTime.UtcNow : p.UpdatedUtc.ToUniversalTime()
        };
    }

    private static NewsletterUserPreference Clone(NewsletterUserPreference s) => new()
    {
        UserId = s.UserId, Username = s.Username, Enabled = s.Enabled, IncludeAnime = s.IncludeAnime,
        IncludeWatchedOrInProgress = s.IncludeWatchedOrInProgress,
        ContentScope = s.ContentScope, Frequency = s.Frequency, Language = s.Language,
        EmailOverride = s.EmailOverride, LastSentUtc = s.LastSentUtc, UpdatedUtc = s.UpdatedUtc
    };

    private static string Base64UrlEncode(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static bool TryBase64UrlDecode(string input, out byte[] data)
    {
        data = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(input)) return false;
        var padded = input.Replace('-', '+').Replace('_', '/');
        padded = (padded.Length % 4) switch { 2 => padded + "==", 3 => padded + "=", 0 => padded, _ => string.Empty };
        if (padded.Length == 0) return false;
        try { data = Convert.FromBase64String(padded); return true; }
        catch (FormatException) { return false; }
    }
}
