namespace PhotoSorterEngine;

/// <summary>Pure selection over interpreted metadata; independent of enumeration order and IO.</summary>
public static class MediaDateSelector
{
    public static MediaDateAnalysis Select(IEnumerable<MediaDateCandidate> candidates, bool video,
        bool allowFallback, IptcChecksumState checksum = IptcChecksumState.Absent,
        IEnumerable<MediaDateDiagnostic>? diagnostics = null)
    {
        var all = candidates.OrderBy(c => c.Source).ThenBy(c => c.TagName, StringComparer.Ordinal)
            .ThenBy(c => c.RawValue, StringComparer.Ordinal).ThenBy(c => c.Date).ThenBy(c => c.Time)
            .ThenBy(c => c.UtcOffset).ThenBy(c => c.SemanticKind).ThenBy(c => c.TimeZoneCertainty).ThenBy(c => c.IsSecondaryRepresentation)
            .Select((c, i) => c with { Id = i + 1 }).ToArray();
        var notes = diagnostics?.ToList() ?? [];
        var valid = all.Where(c => c.Date.HasValue).ToArray();
        var allCaptures = valid.Where(c => c.SemanticKind is MediaDateKind.OriginalCapture or MediaDateKind.Recording).ToArray();
        var captures = allCaptures.Where(c => !c.IsSecondaryRepresentation).ToArray();
        var reason = DateSelectionReason.PreferredCaptureSource;
        MediaDateCandidate? selected;
        if (video)
        {
            selected = captures.OrderBy(VideoRank).ThenBy(SourceRank).ThenBy(c => c.Id).FirstOrDefault();
        }
        else
        {
            var exif = Preferred(MediaDateSource.Exif);
            var xmp = Preferred(MediaDateSource.Xmp);
            var iptc = Preferred(MediaDateSource.Iptc);
            MediaDateCandidate? Preferred(MediaDateSource source) => captures.Where(c => c.Source == source)
                .OrderBy(c => c.TimeZoneCertainty != TimeZoneCertainty.ExplicitOffset)
                .ThenBy(c => !c.Time.HasValue).ThenBy(c => c.Id).FirstOrDefault();
            selected = exif ?? xmp ?? iptc;
            // Compare the IIM date/time predicted from XMP at IIM precision.
            // A changed digest alone is insufficient to establish a changed date
            // when the XMP and IIM capture values still agree.
            if (iptc is not null && checksum == IptcChecksumState.Mismatch)
            {
                if (exif is not null && !Equivalent(exif, iptc))
                    selected = iptc;
                else if (exif is null && xmp is not null && !PredictedIimMatches(xmp, iptc))
                    selected = iptc;
            }
            if (selected == iptc && iptc is not null && (exif is not null || xmp is not null))
                reason = DateSelectionReason.IptcChanged;
            else if (selected == exif && exif is not null)
                reason = iptc is not null ? DateSelectionReason.ExifPreferredOverIptc :
                    xmp is not null ? DateSelectionReason.ExifPreferredOverXmp : DateSelectionReason.PreferredCaptureSource;
            else if (selected == xmp && xmp is not null && iptc is not null)
                reason = checksum == IptcChecksumState.Mismatch ?
                    DateSelectionReason.XmpPredictedIimMatches : DateSelectionReason.XmpPreferredOverIptc;
        }
        if (checksum == IptcChecksumState.Mismatch)
            notes.Add(new(MediaDateDiagnosticCode.IptcChecksumMismatch, "The stored IPTC digest does not match the original IIM bytes."));
        else if (checksum == IptcChecksumState.Unavailable)
            notes.Add(new(MediaDateDiagnosticCode.IptcChecksumUnavailable, "A stored IPTC digest exists but the IIM bytes could not be verified."));
        if (selected is not null && allCaptures.Any(c => !Equivalent(c, selected)))
            notes.Add(new(MediaDateDiagnosticCode.ConflictingCaptureDates, "Capture or recording metadata disagree."));
        if (selected is null && allowFallback)
        {
            selected = valid.FirstOrDefault(c => c.SemanticKind == MediaDateKind.FileCreation);
            reason = DateSelectionReason.FileSystemFallback;
        }
        if (selected is null)
            notes.Add(new(MediaDateDiagnosticCode.NoSuitableDate, "No usable capture date; filesystem fallback is disabled or unavailable."));
        var classified = all.Select(c =>
        {
            if (!c.Date.HasValue)
            {
                notes.Add(new(MediaDateDiagnosticCode.InvalidValue, $"{c.Source} {c.TagName}: {c.RawValue}"));
                return c with { SelectionStatus = DateSelectionStatus.Invalid, ReasonCode = DateSelectionReason.InvalidValue };
            }
            if (c.Id == selected?.Id)
                return c with { SelectionStatus = DateSelectionStatus.Selected, ReasonCode = reason };
            if (c.IsSecondaryRepresentation)
                return c with { SelectionStatus = DateSelectionStatus.Excluded, ReasonCode = DateSelectionReason.SecondaryMetadataRepresentation };
            var (status, why) = c.SemanticKind switch
            {
                MediaDateKind.Digitization => (DateSelectionStatus.Excluded, DateSelectionReason.DigitizationNotAllowed),
                MediaDateKind.Modification or MediaDateKind.FileModification => (DateSelectionStatus.Excluded, DateSelectionReason.ModificationNotAllowed),
                MediaDateKind.FileCreation => (DateSelectionStatus.Excluded, allowFallback ? DateSelectionReason.HigherPriorityCandidateExists : DateSelectionReason.FileSystemFallbackDisabled),
                MediaDateKind.OriginalCapture or MediaDateKind.Recording => (DateSelectionStatus.Alternative,
                    selected is not null && Equivalent(c, selected) ? DateSelectionReason.MatchingMetadata : DateSelectionReason.HigherPriorityCandidateExists),
                _ => (DateSelectionStatus.Excluded, DateSelectionReason.UnsupportedSemanticKind)
            };
            return c with { SelectionStatus = status, ReasonCode = why };
        }).ToArray();
        return new(classified.SingleOrDefault(c => c.SelectionStatus == DateSelectionStatus.Selected), classified, notes.ToArray()) { IptcChecksum = checksum };
    }

    private static int VideoRank(MediaDateCandidate c) => c.TimeZoneCertainty switch
    {
        TimeZoneCertainty.ExplicitOffset => 0,
        TimeZoneCertainty.Unknown => 1,
        TimeZoneCertainty.FormatConventionUtc => 2,
        _ => 3
    };

    private static int SourceRank(MediaDateCandidate c) => c.Source switch
    {
        MediaDateSource.QuickTime => c.TagName.StartsWith("mvhd", StringComparison.Ordinal) ? 0 : 1,
        MediaDateSource.Avi => 2,
        MediaDateSource.Exif => 3,
        MediaDateSource.Xmp => 4,
        MediaDateSource.Iptc => 5,
        MediaDateSource.FFmpeg => 6,
        _ => 7
    };

    // IIM cannot represent fractional seconds; compare the actual precision of the IIM date/time fields.
    private static bool PredictedIimMatches(MediaDateCandidate xmp, MediaDateCandidate iptc) =>
        xmp.Date == iptc.Date && xmp.Time.HasValue == iptc.Time.HasValue &&
        (!iptc.Time.HasValue || (xmp.Time!.Value.Ticks / TimeSpan.TicksPerSecond == iptc.Time.Value.Ticks / TimeSpan.TicksPerSecond &&
            xmp.UtcOffset == iptc.UtcOffset));

    private static bool Equivalent(MediaDateCandidate a, MediaDateCandidate b)
    {
        if (a.Date != b.Date) return false;
        if (!a.Time.HasValue || !b.Time.HasValue) return true;
        if (a.UtcOffset.HasValue && b.UtcOffset.HasValue && a.UtcOffset != b.UtcOffset) return false;
        return a.Time.Value.Ticks / TimeSpan.TicksPerSecond == b.Time.Value.Ticks / TimeSpan.TicksPerSecond;
    }
}
