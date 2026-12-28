using System;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Sanitizes untrusted values before writing them to structured logs to prevent log forging.
/// </summary>
internal static class LogSanitizer
{
    public static string Sanitize(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var cleaned = HasControlChars(value) ? StripControlChars(value) : value;
        return cleaned
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", string.Empty, StringComparison.Ordinal);
    }

    public static string Sanitize(object? value) => Sanitize(value?.ToString());

    private static bool HasControlChars(string value)
    {
        foreach (var ch in value)
        {
            if (char.IsControl(ch) || ch is '\u0085' or '\u2028' or '\u2029')
            {
                return true;
            }
        }

        return false;
    }

    private static string StripControlChars(string value)
    {
        var buffer = new char[value.Length];
        var len = 0;
        foreach (var ch in value)
        {
            if (!char.IsControl(ch) && ch is not ('\u0085' or '\u2028' or '\u2029'))
            {
                buffer[len++] = ch;
            }
        }

        return new string(buffer, 0, len);
    }
}
