module CtImage

open System
open FellowOakDicom
open FsToolkit.ErrorHandling
open Shared

/// Represents one classic single-frame CT slice without loading its pixel values.
type CtSlice = {
    SopInstanceUid: string
    SeriesInstanceUid: string
    StudyInstanceUid: string
    FrameOfReferenceUid: string
    Rows: int
    Columns: int
    PositionMm: float array
    Orientation: float array
    PixelSpacingMm: float array
    RescaleSlope: float
    RescaleIntercept: float
    IsLocalizer: bool
}

/// Represents a geometrically validated CT series with slices ordered along its normal.
type CtSeries = {
    Summary: PatientCtSummary
    Slices: CtSlice list
}

/// Reads geometry and HU conversion metadata from a classic CT instance.
let read (dataset: DicomDataset) : CtSlice =
    if dataset.GetSingleValueOrDefault<int>(DicomTag.NumberOfFrames, 1) <> 1 then
        invalidOp "Only classic single-frame CT is supported."
    if not (dataset.Contains DicomTag.PixelData) then
        invalidOp "CT pixel data is missing."
    let rescaleType = dataset.GetSingleValueOrDefault<string>(DicomTag.RescaleType, "HU")
    if not (String.Equals(rescaleType, "HU", StringComparison.OrdinalIgnoreCase)) then
        invalidOp "The CT rescale type is not HU."
    let imageTypes =
        if dataset.Contains DicomTag.ImageType then
            dataset.GetValues<string>(DicomTag.ImageType)
        else
            [||]
    {
        SopInstanceUid = DicomValues.requiredText DicomTag.SOPInstanceUID dataset
        SeriesInstanceUid = DicomValues.requiredText DicomTag.SeriesInstanceUID dataset
        StudyInstanceUid = DicomValues.requiredText DicomTag.StudyInstanceUID dataset
        FrameOfReferenceUid = DicomValues.requiredText DicomTag.FrameOfReferenceUID dataset
        Rows = int (dataset.GetSingleValue<uint16>(DicomTag.Rows))
        Columns = int (dataset.GetSingleValue<uint16>(DicomTag.Columns))
        PositionMm = dataset.GetValues<float>(DicomTag.ImagePositionPatient)
        Orientation = dataset.GetValues<float>(DicomTag.ImageOrientationPatient)
        PixelSpacingMm = dataset.GetValues<float>(DicomTag.PixelSpacing)
        RescaleSlope = dataset.GetSingleValue<float>(DicomTag.RescaleSlope)
        RescaleIntercept = dataset.GetSingleValue<float>(DicomTag.RescaleIntercept)
        IsLocalizer = imageTypes |> Array.exists (fun value -> String.Equals(value, "LOCALIZER", StringComparison.OrdinalIgnoreCase))
    }

/// Checks whether a numerical vector has the required length and finite values.
let private finiteVector size (values: float array) =
    values.Length = size && Array.forall Double.IsFinite values

/// Calculates the scalar product of two validated three-dimensional vectors.
let private dot (a: float array) (b: float array) =
    a[0] * b[0] + a[1] * b[1] + a[2] * b[2]

/// Calculates the right-handed cross product of two validated vectors.
let private cross (a: float array) (b: float array) =
    [| a[1] * b[2] - a[2] * b[1]
       a[2] * b[0] - a[0] * b[2]
       a[0] * b[1] - a[1] * b[0] |]

/// Compares equally sized vectors using an absolute numerical tolerance.
let private near tolerance (a: float array) (b: float array) =
    a.Length = b.Length && Array.forall2 (fun x y -> abs (x - y) <= tolerance) a b

/// Checks one CT slice before any vector indexing or geometry calculation.
let private validSlice (slice: CtSlice) =
    slice.Rows > 0 && slice.Columns > 0
    && not slice.IsLocalizer
    && finiteVector 3 slice.PositionMm
    && finiteVector 6 slice.Orientation
    && finiteVector 2 slice.PixelSpacingMm
    && Array.forall (fun value -> value > 0.) slice.PixelSpacingMm
    && Double.IsFinite slice.RescaleSlope && slice.RescaleSlope <> 0.
    && Double.IsFinite slice.RescaleIntercept

/// Checks slice identity and in-plane geometry against the reference instance.
let private sameSeries (reference: CtSlice) (slice: CtSlice) =
    reference.SeriesInstanceUid = slice.SeriesInstanceUid
    && reference.StudyInstanceUid = slice.StudyInstanceUid
    && reference.FrameOfReferenceUid = slice.FrameOfReferenceUid
    && reference.Rows = slice.Rows && reference.Columns = slice.Columns
    && near 0.0001 reference.Orientation slice.Orientation
    && near 0.0001 reference.PixelSpacingMm slice.PixelSpacingMm

/// Returns the normal of a valid orthonormal DICOM image orientation.
let private directions (orientation: float array) = result {
    let column = orientation[0..2]
    let row = orientation[3..5]
    do! Result.requireTrue "CT image orientation is not orthonormal."
            (abs (dot column column - 1.) <= 0.0001
             && abs (dot row row - 1.) <= 0.0001
             && abs (dot column row) <= 0.0001)
    let normal = cross column row
    let length = sqrt (dot normal normal)
    return column, row, Array.map (fun value -> value / length) normal
}

/// Validates a regular non-sheared CT stack and orders it using physical position, not filenames.
let validateSeries (slices: CtSlice list) : Result<CtSeries, string> = result {
    do! Result.requireTrue "At least two CT slices are required." (slices.Length >= 2)
    do! Result.requireTrue "Invalid CT slice geometry or HU metadata." (List.forall validSlice slices)
    let reference = slices.Head
    do! Result.requireTrue "CT slices do not share one series, frame and in-plane geometry."
            (List.forall (sameSeries reference) slices)
    do! Result.requireTrue "Duplicate CT SOP instance UID."
            ((slices |> List.map _.SopInstanceUid |> Set.ofList |> Set.count) = slices.Length)
    let! column, row, normal = directions reference.Orientation
    let ordered = slices |> List.sortBy (fun slice -> dot normal slice.PositionMm)
    let origin = ordered.Head.PositionMm
    let aligned =
        ordered
        |> List.forall (fun slice ->
            let displacement = Array.map2 (-) slice.PositionMm origin
            abs (dot column displacement) <= 0.05
            && abs (dot row displacement) <= 0.05)
    do! Result.requireTrue "CT has in-plane slice drift or gantry tilt; this import does not resample it." aligned
    let gaps =
        ordered
        |> List.pairwise
        |> List.map (fun (first, second) -> dot normal second.PositionMm - dot normal first.PositionMm)
    let spacing = List.average gaps
    do! Result.requireTrue "CT slice positions are duplicated or irregular."
            (List.forall (fun gap -> gap > 0.0001 && abs (gap - spacing) <= 0.05) gaps)
    let slopes = ordered |> List.map _.RescaleSlope
    let intercepts = ordered |> List.map _.RescaleIntercept
    let summary: PatientCtSummary = {
        SeriesInstanceUid = reference.SeriesInstanceUid
        FrameOfReferenceUid = reference.FrameOfReferenceUid
        Rows = reference.Rows
        Columns = reference.Columns
        SliceCount = ordered.Length
        RowSpacingMm = reference.PixelSpacingMm[0]
        ColumnSpacingMm = reference.PixelSpacingMm[1]
        SliceSpacingMm = spacing
        FirstImagePositionMm = origin
        LastImagePositionMm = (List.last ordered).PositionMm
        ColumnDirection = column
        RowDirection = row
        SliceDirection = normal
        RescaleSlopeRange = [| List.min slopes; List.max slopes |]
        RescaleInterceptRange = [| List.min intercepts; List.max intercepts |]
    }
    return { Summary = summary; Slices = ordered }
}
