using System.Globalization;
using System.Text.RegularExpressions;

namespace PhotoSorterEngine;

/// <summary>Interprets source calendar components without a machine-local timezone.</summary>
public static partial class MediaDateParser
{
    [GeneratedRegex(@"^(?<y>[0-9]{4})(?:-|:)?(?<m>[0-9]{2})(?:-|:)?(?<d>[0-9]{2})(?:[T ](?<h>[0-9]{2}):?(?<min>[0-9]{2})(?::?(?<s>[0-9]{2}))?(?:[.,](?<f>[0-9]+))?\s*(?<z>Z|[+-][0-9]{2}:?[0-9]{2})?)?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex TimestampPattern();

    [GeneratedRegex(@"^[+-][0-9]{2}:?[0-9]{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex OffsetPattern();

    public static MediaDateCandidate Parse(MediaDateSource source, string tag, string raw,
        MediaDateKind kind, string? offset = null, string? fraction = null,
        TimeZoneCertainty convention = TimeZoneCertainty.Unknown)
    {
        var original = raw + (fraction is null ? "" : " | fraction=" + fraction)
                           + (offset is null ? "" : " | offset=" + offset);
        var invalid = new MediaDateCandidate(0, source, tag, original, null, null, null, kind,
            TimeZoneCertainty.Unknown, DateSelectionStatus.Invalid, DateSelectionReason.InvalidValue);
        var match = TimestampPattern().Match(raw.Trim().TrimEnd('\0'));
        if (!match.Success) return invalid;
        string Part(string name) => match.Groups[name].Value;
        int Number(string name) => int.Parse(Part(name), CultureInfo.InvariantCulture);
        try
        {
            var date = new DateOnly(Number("y"), Number("m"), Number("d"));
            TimeOnly? time = null;
            TimeSpan? utcOffset = null;
            var certainty = TimeZoneCertainty.Unknown;
            if (match.Groups["h"].Success)
            {
                var digits = fraction?.Trim() ?? Part("f");
                if (digits.Any(c => c is < '0' or > '9')) return invalid;
                var ticks = long.Parse((digits + "0000000")[..7], CultureInfo.InvariantCulture);
                time = new TimeOnly(Number("h"), Number("min"),
                    match.Groups["s"].Success ? Number("s") : 0).Add(TimeSpan.FromTicks(ticks));
                var zone = offset?.Trim() ?? Part("z");
                if (zone.Equals("Z", StringComparison.OrdinalIgnoreCase))
                    utcOffset = TimeSpan.Zero;
                else if (zone.Length > 0)
                {
                    if (!OffsetPattern().IsMatch(zone)) return invalid;
                    var compact = zone.Replace(":", "");
                    var hours = int.Parse(compact.AsSpan(1, 2), CultureInfo.InvariantCulture);
                    var minutes = int.Parse(compact.AsSpan(3, 2), CultureInfo.InvariantCulture);
                    if (minutes > 59 || hours > 14 || (hours == 14 && minutes != 0)) return invalid;
                    utcOffset = TimeSpan.FromMinutes((hours * 60 + minutes) * (compact[0] == '-' ? -1 : 1));
                }
                if (utcOffset.HasValue) certainty = TimeZoneCertainty.ExplicitOffset;
                if (convention != TimeZoneCertainty.Unknown)
                {
                    utcOffset = TimeSpan.Zero;
                    certainty = convention;
                }
            }
            else if (offset is not null || fraction is not null) return invalid;
            return invalid with { Date = date, Time = time, UtcOffset = utcOffset,
                TimeZoneCertainty = certainty, SelectionStatus = DateSelectionStatus.Alternative,
                ReasonCode = DateSelectionReason.HigherPriorityCandidateExists };
        }
        catch (ArgumentOutOfRangeException) { return invalid; }
    }

    public static MediaDateCandidate FromUtc(MediaDateSource source, string tag, string raw,
        DateTime value, MediaDateKind kind, TimeZoneCertainty certainty) =>
        new(0, source, tag, raw, DateOnly.FromDateTime(value), TimeOnly.FromDateTime(value),
            TimeSpan.Zero, kind, certainty);
}
