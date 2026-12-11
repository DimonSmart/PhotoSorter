namespace PhotoSorterEngine;

public enum MediaDateSource { Exif, Xmp, Iptc, QuickTime, FFmpeg, Avi, FileSystem }
public enum MediaDateKind { OriginalCapture, Recording, Digitization, Modification, FileCreation, FileModification, Unknown }
public enum TimeZoneCertainty { Unknown, ExplicitOffset, FormatConventionUtc, FileSystemUtc }
public enum DateSelectionStatus { Selected, Alternative, Excluded, Invalid }
public enum DateSelectionReason
{
    PreferredCaptureSource, MetadataReconciliation, HigherPriorityCandidateExists, MatchingMetadata,
    DigitizationNotAllowed, ModificationNotAllowed, FileSystemFallback, FileSystemFallbackDisabled,
    InvalidValue, UnsupportedSemanticKind,
    ExifPreferredOverXmp, ExifPreferredOverIptc, IptcChanged, XmpPreferredOverIptc, XmpPredictedIimMatches, SecondaryMetadataRepresentation
}
public enum MediaDateDiagnosticCode
{
    NoMetadata, InvalidValue, MetadataReadFailed, FileReadFailed, FFmpegUnavailable,
    ConflictingCaptureDates, IptcChecksumUnavailable, IptcChecksumMismatch, NoSuitableDate
}
public enum IptcChecksumState { Absent, Matches, Mismatch, Unavailable }

public sealed record MediaDateCandidate(
    int Id, MediaDateSource Source, string TagName, string RawValue, DateOnly? Date,
    TimeOnly? Time, TimeSpan? UtcOffset, MediaDateKind SemanticKind, TimeZoneCertainty TimeZoneCertainty,
    DateSelectionStatus SelectionStatus = DateSelectionStatus.Alternative,
    DateSelectionReason ReasonCode = DateSelectionReason.HigherPriorityCandidateExists)
{
    public bool IsSecondaryRepresentation { get; init; }
}

public sealed record MediaDateDiagnostic(MediaDateDiagnosticCode Code, string Message);

public sealed record MediaProperty(string Name, string Value);

public sealed record MediaDateAnalysis(
    MediaDateCandidate? Selected, IReadOnlyList<MediaDateCandidate> Candidates,
    IReadOnlyList<MediaDateDiagnostic> Diagnostics)
{
    public IReadOnlyList<MediaProperty> Properties { get; init; } = [];
    public DateOnly? OrganizationDate => Selected?.Date;
    public IptcChecksumState IptcChecksum { get; init; }
}
