module RtStructure

open FellowOakDicom
open FsToolkit.ErrorHandling
open Shared

/// Represents RTSTRUCT metadata and references needed to check the matching CT.
type StructureSet = {
    SopInstanceUid: string
    ReferencedSeriesUids: Set<string>
    ReferencedFrameUids: Set<string>
    ReferencedImageUids: Set<string>
    Structures: PatientRoiSummary list
}

/// Reads structure names and contour metadata while retaining all referenced image identities.
let read (dataset: DicomDataset) : StructureSet =
    let frames = DicomValues.sequence DicomTag.ReferencedFrameOfReferenceSequence dataset
    let series =
        frames
        |> List.collect (DicomValues.sequence DicomTag.RTReferencedStudySequence)
        |> List.collect (DicomValues.sequence DicomTag.RTReferencedSeriesSequence)
    let rois = DicomValues.sequence DicomTag.StructureSetROISequence dataset
    let contours = DicomValues.sequence DicomTag.ROIContourSequence dataset
    let roiNumbers = rois |> List.map (fun roi -> roi.GetSingleValue<int>(DicomTag.ROINumber))
    let contourNumbers = contours |> List.map (fun roi -> roi.GetSingleValue<int>(DicomTag.ReferencedROINumber))
    if List.isEmpty rois || (Set.ofList roiNumbers |> Set.count) <> roiNumbers.Length then
        invalidOp "RTSTRUCT has no ROIs or has duplicate ROI numbers."
    if contourNumbers |> List.exists (fun number -> not (List.contains number roiNumbers)) then
        invalidOp "RTSTRUCT contains contours for an unknown ROI."
    let structures =
        rois
        |> List.map (fun roi ->
            let number = roi.GetSingleValue<int>(DicomTag.ROINumber)
            let planes =
                contours
                |> List.filter (fun item -> item.GetSingleValue<int>(DicomTag.ReferencedROINumber) = number)
                |> List.collect (DicomValues.sequence DicomTag.ContourSequence)
            {
                Number = number
                Name = DicomValues.requiredText DicomTag.ROIName roi
                ContourCount = planes.Length
                ContourTypes =
                    planes
                    |> List.map (DicomValues.requiredText DicomTag.ContourGeometricType)
                    |> List.distinct
                    |> List.sort
            })
        |> List.sortBy _.Number
    let imageUids =
        let contourPlanes = contours |> List.collect (DicomValues.sequence DicomTag.ContourSequence)
        (series @ contourPlanes)
        |> List.collect DicomValues.referencedImages
        |> Set.ofList
    {
        SopInstanceUid = DicomValues.requiredText DicomTag.SOPInstanceUID dataset
        ReferencedSeriesUids = series |> List.map (DicomValues.requiredText DicomTag.SeriesInstanceUID) |> Set.ofList
        ReferencedFrameUids =
            (frames |> List.map (DicomValues.requiredText DicomTag.FrameOfReferenceUID))
            @ (rois |> List.map (DicomValues.requiredText DicomTag.ReferencedFrameOfReferenceUID))
            |> Set.ofList
        ReferencedImageUids = imageUids
        Structures = structures
    }

/// Checks that the structure set refers exclusively to the selected CT series and frame.
let validateAgainst (ct: CtImage.CtSeries) (structures: StructureSet) : Result<unit, string> = result {
    do! Result.requireTrue "RTSTRUCT must reference exactly the selected CT series."
            (structures.ReferencedSeriesUids = Set.singleton ct.Summary.SeriesInstanceUid)
    do! Result.requireTrue "RTSTRUCT and CT frame of reference do not match."
            (structures.ReferencedFrameUids = Set.singleton ct.Summary.FrameOfReferenceUid)
    let ctImages = ct.Slices |> List.map _.SopInstanceUid |> Set.ofList
    do! Result.requireTrue "RTSTRUCT references CT instances absent from this import."
            (Set.isSubset structures.ReferencedImageUids ctImages)
    return ()
}
