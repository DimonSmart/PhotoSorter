using PhotoSorterEngine;

namespace PhotoSorter.Workbench;

public static class DateReasonText
{
    public static string Describe(DateSelectionReason reason) => reason switch
    {
        DateSelectionReason.PreferredCaptureSource => "Preferred capture or recording source.",
        DateSelectionReason.MetadataReconciliation => "Selected by metadata reconciliation.",
        DateSelectionReason.HigherPriorityCandidateExists => "A higher-priority candidate is available.",
        DateSelectionReason.MatchingMetadata => "Agrees with the selected metadata date.",
        DateSelectionReason.DigitizationNotAllowed => "Digitization is not an allowed capture date.",
        DateSelectionReason.ModificationNotAllowed => "Modification time is excluded by policy.",
        DateSelectionReason.FileSystemFallback => "Filesystem creation time used as fallback.",
        DateSelectionReason.FileSystemFallbackDisabled => "Filesystem fallback is disabled.",
        DateSelectionReason.InvalidValue => "The metadata value could not be parsed.",
        DateSelectionReason.UnsupportedSemanticKind => "This date meaning is not supported for organization.",
        DateSelectionReason.ExifPreferredOverXmp => "EXIF is preferred over XMP by the selection policy.",
        DateSelectionReason.ExifPreferredOverIptc => "EXIF is preferred over IPTC by the selection policy.",
        DateSelectionReason.IptcChanged => "IPTC capture metadata differs and was identified as changed.",
        DateSelectionReason.XmpPreferredOverIptc => "XMP is preferred over IPTC by the selection policy.",
        DateSelectionReason.XmpPredictedIimMatches => "XMP predicts the same IPTC IIM capture value.",
        DateSelectionReason.SecondaryMetadataRepresentation => "Secondary representation of metadata.",
        _ => reason.ToString()
    };
}
