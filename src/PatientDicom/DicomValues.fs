module DicomValues

open System
open FellowOakDicom

/// Reads an optional DICOM sequence without hiding a malformed sequence.
let sequence (tag: DicomTag) (dataset: DicomDataset) =
    if dataset.Contains tag then
        dataset.GetSequence(tag).Items |> Seq.toList
    else
        []

/// Reads a required nonempty DICOM string.
let requiredText (tag: DicomTag) (dataset: DicomDataset) =
    let value = dataset.GetSingleValue<string>(tag)
    if String.IsNullOrWhiteSpace value then
        invalidOp $"Missing value for DICOM tag {tag}."
    value

/// Reads all referenced SOP instances from a contour image sequence.
let referencedImages (dataset: DicomDataset) =
    sequence DicomTag.ContourImageSequence dataset
    |> List.map (requiredText DicomTag.ReferencedSOPInstanceUID)
