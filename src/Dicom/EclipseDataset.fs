module EclipseDataset

open System
open System.IO
open FellowOakDicom
open FsToolkit.ErrorHandling

/// Represents a validated original export staged on the approved server.
type Original = {
    Chain: EclipseReferences.ReferenceChain
    CtPaths: string list
    StructurePath: string
    PlanPath: string
    PlanLabel: string
    RoiNames: string list
    ReferenceDoseCount: int
    CtSpacingMm: float
}

/// Reads a required DICOM string.
let private text (dataset: DicomDataset) tag = dataset.GetSingleValue<string>(tag)

/// Checks a local filesystem path is not a link or junction.
let private noLink (path:string) =
    (File.GetAttributes(path) &&& FileAttributes.ReparsePoint) = enum<FileAttributes> 0

/// Enumerates staged DICOM files without following symbolic links or descending indefinitely.
let private dicomFiles (folder:string) =
    let found = ResizeArray<string>()
    /// Traverses one bounded level of an original export.
    let rec walk depth (current:string) =
        if depth > 8 then failwith "Original export has too many directory levels."
        if not (noLink current) then failwith "Links are not supported in an original DICOM export."
        for path in Directory.EnumerateFiles current do
            if String.Equals(Path.GetExtension path,".dcm",StringComparison.OrdinalIgnoreCase) then
                if not (noLink path) then failwith "Linked DICOM files are not supported."
                if found.Count >= 20000 then failwith "Original export exceeds 20,000 DICOM files."
                found.Add path
        for child in Directory.EnumerateDirectories current do
            walk (depth+1) child
    walk 0 folder
    found |> Seq.sort |> Seq.toList

/// Loads and validates one original Eclipse export; does not modify or copy any patient files.
let load (folder:string) : Result<Original,string> =
    try
        result {
            do! Result.requireTrue "Original DICOM directory does not exist." (Directory.Exists folder)
            let paths = dicomFiles folder
            do! Result.requireTrue "No .dcm files were found in the original export." (not paths.IsEmpty)
            /// Reads instance metadata and retains large values on demand.
            let read (path:string) =
                let file = DicomFile.Open(path,FileReadOption.ReadLargeOnDemand)
                if file.IsPartial then Error "Incomplete DICOM instance in original export."
                else Ok (path,file.Dataset)
            let! loaded = paths |> List.traverseResultM read
            let groups = loaded |> List.groupBy (fun (_,d) -> text d DicomTag.Modality) |> Map.ofList
            do! Result.requireTrue "Only CT, RTSTRUCT, RTPLAN and optional RTDOSE are supported in an original export." (
                groups |> Map.forall (fun key _ -> List.contains key ["CT";"RTSTRUCT";"RTPLAN";"RTDOSE"]))
            /// Resolves all staged instances with a requested modality.
            let get key = groups |> Map.tryFind key |> Option.defaultValue []
            let ct = get "CT"
            let! rsPath,rs =
                match get "RTSTRUCT" with
                | [value] -> Ok value
                | _ -> Error "Provide exactly one original RTSTRUCT."
            let! rpPath,rp =
                match get "RTPLAN" with
                | [value] -> Ok value
                | _ -> Error "Provide exactly one original unapproved research RTPLAN."
            let datasets = ct |> List.map snd
            let! chain = EclipseReferences.validate datasets rs rp
            let! slices = ct |> List.traverseResultM (fun (path,dataset) -> DicomPatient.readCtSliceDataset path dataset)
            let! ctSeries = DicomPatient.validateCtSlices slices
            let referenceDoses = get "RTDOSE"
            do! Result.requireTrue "An optional reference RTDOSE belongs to a different patient, study or frame." (
                referenceDoses |> List.forall (fun (_,d) ->
                    text d DicomTag.SOPClassUID = "1.2.840.10008.5.1.4.1.1.481.2"
                    && text d DicomTag.PatientID = chain.PatientId
                    && text d DicomTag.StudyInstanceUID = chain.StudyUid
                    && text d DicomTag.FrameOfReferenceUID = chain.FrameUid))
            let rois = rs.GetSequence(DicomTag.StructureSetROISequence).Items |> Seq.toList
            do! Result.requireTrue "The structure set is empty or contains an ROI in a different frame." (
                not rois.IsEmpty &&
                (rois |> List.forall (fun roi -> text roi DicomTag.ReferencedFrameOfReferenceUID = chain.FrameUid)))
            return {
                Chain=chain; CtPaths=ct |> List.map fst; StructurePath=rsPath; PlanPath=rpPath
                PlanLabel=text rp DicomTag.RTPlanLabel
                RoiNames=rois |> List.map (fun d -> text d DicomTag.ROIName) |> List.sort
                ReferenceDoseCount=referenceDoses.Length; CtSpacingMm=ctSeries.SpacingMm
            }
        }
    with ex -> Error ("Cannot validate original DICOM export: " + ex.Message)
