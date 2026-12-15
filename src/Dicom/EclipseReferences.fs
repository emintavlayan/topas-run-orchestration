module EclipseReferences

open System
open FellowOakDicom
open FsToolkit.ErrorHandling

/// Represents the validated original Eclipse identity chain, not a derived simulation CT.
type ReferenceChain = {
    PatientId: string
    StudyUid: string
    FrameUid: string
    CtSeriesUid: string
    StructureUid: string
    PlanUid: string
}

/// Reads one required DICOM string.
let private text (dataset: DicomDataset) tag = dataset.GetSingleValue<string>(tag)

/// Reads the children of one required DICOM sequence.
let private items (dataset: DicomDataset) tag = dataset.GetSequence(tag).Items |> Seq.toList

/// Requires a unique reference rather than guessing between multiple candidates.
let private one message values =
    match values with
    | [value] -> Ok value
    | _ -> Error message

/// Validates the original CT series, structure set and unapproved patient-geometry research plan.
let validate (ct: DicomDataset list) (rs: DicomDataset) (rp: DicomDataset) : Result<ReferenceChain,string> =
    try
        result {
            do! Result.requireTrue "At least two original CT slices are required." (ct.Length >= 2)
            let first = ct.Head
            let patient = text first DicomTag.PatientID
            let study = text first DicomTag.StudyInstanceUID
            let frame = text first DicomTag.FrameOfReferenceUID
            let series = text first DicomTag.SeriesInstanceUID
            let structureUid = text rs DicomTag.SOPInstanceUID
            let planUid = text rp DicomTag.SOPInstanceUID
            do! Result.requireTrue "Missing original DICOM identity." (
                [patient;study;frame;series;structureUid;planUid] |> List.forall (String.IsNullOrWhiteSpace >> not))
            do! Result.requireTrue "CT series has mixed identities or unsupported SOP classes." (
                ct |> List.forall (fun d ->
                    text d DicomTag.Modality = "CT" && text d DicomTag.SOPClassUID = "1.2.840.10008.5.1.4.1.1.2"
                    && text d DicomTag.PatientID = patient && text d DicomTag.StudyInstanceUID = study
                    && text d DicomTag.FrameOfReferenceUID = frame && text d DicomTag.SeriesInstanceUID = series))
            let ids = ct |> List.map (fun d -> text d DicomTag.SOPInstanceUID)
            do! Result.requireTrue "Duplicate or missing CT instance UID." (
                ids.Length = (List.distinct ids).Length && (ids |> List.forall (String.IsNullOrWhiteSpace >> not)))
            do! Result.requireTrue "Expected a matching RTSTRUCT and RTPLAN." (
                text rs DicomTag.Modality = "RTSTRUCT" && text rs DicomTag.SOPClassUID = "1.2.840.10008.5.1.4.1.1.481.3"
                && text rp DicomTag.Modality = "RTPLAN" && text rp DicomTag.SOPClassUID = "1.2.840.10008.5.1.4.1.1.481.5"
                && text rs DicomTag.PatientID = patient && text rp DicomTag.PatientID = patient
                && text rs DicomTag.StudyInstanceUID = study && text rp DicomTag.StudyInstanceUID = study)
            do! Result.requireTrue "Only an explicitly unapproved patient-geometry research plan is supported." (
                text rp DicomTag.ApprovalStatus = "UNAPPROVED" && text rp DicomTag.RTPlanGeometry = "PATIENT"
                && text rp DicomTag.FrameOfReferenceUID = frame)
            let! referencedStructure = items rp DicomTag.ReferencedStructureSetSequence |> one "Plan must reference exactly one structure set."
            do! Result.requireTrue "RTPLAN references a different structure set." (
                text referencedStructure DicomTag.ReferencedSOPInstanceUID = structureUid
                && text referencedStructure DicomTag.ReferencedSOPClassUID = "1.2.840.10008.5.1.4.1.1.481.3")
            let! referencedFrame = items rs DicomTag.ReferencedFrameOfReferenceSequence |> one "Expected exactly one referenced frame."
            do! Result.requireTrue "RTSTRUCT references a different frame." (text referencedFrame DicomTag.FrameOfReferenceUID = frame)
            let! referencedStudy = items referencedFrame DicomTag.RTReferencedStudySequence |> one "Expected exactly one referenced study."
            let! referencedSeries = items referencedStudy DicomTag.RTReferencedSeriesSequence |> one "Expected exactly one referenced CT series."
            do! Result.requireTrue "RTSTRUCT references a different CT series." (text referencedSeries DicomTag.SeriesInstanceUID = series)
            let available = Set.ofList ids
            let references =
                items referencedSeries DicomTag.ContourImageSequence
                |> List.map (fun d -> text d DicomTag.ReferencedSOPInstanceUID)
                |> Set.ofList
            do! Result.requireTrue "RTSTRUCT references missing CT images." (
                not references.IsEmpty && Set.isSubset references available)
            let contourReferences =
                items rs DicomTag.ROIContourSequence
                |> List.collect (fun roi -> if roi.Contains DicomTag.ContourSequence then items roi DicomTag.ContourSequence else [])
                |> List.collect (fun contour -> if contour.Contains DicomTag.ContourImageSequence then items contour DicomTag.ContourImageSequence else [])
                |> List.map (fun d -> text d DicomTag.ReferencedSOPInstanceUID)
            do! Result.requireTrue "A contour refers to an image outside the selected CT series." (
                contourReferences |> List.forall available.Contains)
            return { PatientId=patient; StudyUid=study; FrameUid=frame; CtSeriesUid=series; StructureUid=structureUid; PlanUid=planUid }
        }
    with ex -> Error ("Invalid DICOM reference chain: " + ex.Message)

/// Checks the dose belongs to the validated original patient frame without claiming geometric alignment.
let matchesDose (chain: ReferenceChain) (dose: RawDose.Volume) =
    chain.PatientId = dose.PatientId && chain.StudyUid = dose.StudyUid && chain.FrameUid = dose.Grid.FrameUid
