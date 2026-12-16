module EclipseCaseOperation

open System
open System.IO
open System.Security.Cryptography
open System.Text.Json
open FsToolkit.ErrorHandling
open Shared
open TsebtConfig
open CollectPlanning

/// Checks a bounded server-side identifier rather than accepting a path from the browser.
let private safeSegment (value:string) =
    not (String.IsNullOrWhiteSpace value) && value.Length <= 100 && value <> "." && value <> ".."
    && (value |> Seq.forall (fun c ->
        (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')
        || c = '_' || c = '-' || c = '.'))

/// Checks an existing path is not a link or junction.
let private noLink (path:string) =
    (File.GetAttributes(path) &&& FileAttributes.ReparsePoint) = enum<FileAttributes> 0

/// Resolves the approved server patient staging root.
let private patientsRoot (settings:TsebtSettings) = Path.Combine(settings.AppRoot,"patients")

/// Resolves an original case folder beneath the patient staging root.
let private originalFolder (settings:TsebtSettings) caseId : Result<string,string> = result {
    do! Result.requireTrue "Invalid case identifier." (safeSegment caseId)
    let root = patientsRoot settings
    let caseFolder = Path.Combine(root,caseId)
    let folder = Path.Combine(caseFolder,"original")
    do! Result.requireTrue "Stage original CT, RTSTRUCT and RTPLAN under patients/<case>/original." (
        Directory.Exists folder)
    do! Result.requireTrue "Linked patient folders are not supported." (
        noLink root && noLink caseFolder && noLink folder)
    return folder
}

/// Lists only staged case identifiers, without reading patient demographics.
let listCases (settings:TsebtSettings) : Result<string list,string> =
    try
        let root = patientsRoot settings
        if not (Directory.Exists root) then Ok []
        elif not (noLink root) then Error "Linked patient staging root is unsupported."
        else
            Directory.EnumerateDirectories root
            |> Seq.map Path.GetFileName
            |> Seq.filter (fun id -> safeSegment id && Directory.Exists(Path.Combine(root,id,"original")))
            |> Seq.sort |> Seq.toList |> Ok
    with ex -> Error ("Cannot list staged cases: " + ex.Message)

/// Validates an original server-staged DICOM reference chain and CT geometry.
let inspect settings caseId : Result<EclipseCaseInfo,string> =
    try
        result {
            let! folder = originalFolder settings caseId
            let! original = EclipseDataset.load folder
            return {
                CaseId=caseId; CtSliceCount=original.CtPaths.Length
                CtSpacingMm=original.CtSpacingMm; PlanLabel=original.PlanLabel
                RoiNames=original.RoiNames; ReferenceDoseCount=original.ReferenceDoseCount
            }
        }
    with ex -> Error ("Cannot inspect staged case: " + ex.Message)

/// Calculates the content checksum of one registered collection or export file.
let private sha256 (path:string) =
    use stream = File.OpenRead path
    Convert.ToHexString(SHA256.HashData stream)

/// Resolves only a raw snapshot produced by the DICOM collector and verifies its recorded checksum.
let private collectionSource (settings:TsebtSettings) seedBase collectionId : Result<string * string,string> = result {
    do! Result.requireTrue "Invalid collection identifier." (
        safeSegment seedBase && (seedBase |> Seq.forall (fun c -> c >= '0' && c <= '9'))
        && safeSegment collectionId && not (collectionId.StartsWith(".",StringComparison.Ordinal)))
    let root = Path.Combine(outputFolderPath settings seedBase,"dicom")
    let folder = Path.Combine(root,collectionId)
    let dose = Path.Combine(folder,"dose_sum_raw.dcm")
    let manifest = Path.Combine(folder,"manifest.json")
    do! Result.requireTrue "Registered raw collection snapshot not found." (
        File.Exists dose && File.Exists manifest)
    do! Result.requireTrue "Linked collection files are unsupported." (
        noLink root && noLink folder && noLink dose && noLink manifest)
    use doc = JsonDocument.Parse(File.ReadAllText manifest)
    let data = doc.RootElement
    let hash = data.GetProperty("DoseSha256").GetString()
    do! Result.requireTrue "Collection manifest identity or checksum is invalid." (
        data.GetProperty("SeedBase").GetString() = seedBase
        && data.GetProperty("Representation").GetString() = "RawMonteCarloSum"
        && hash = sha256 dose)
    return dose,hash
}

/// Creates a separately identified research compatibility candidate and audit record.
let export (settings:TsebtSettings) (request:EclipseResearchExportRequest) : Result<EclipseResearchExportResult,string> =
    try
        result {
            do! Result.requireTrue "Both independent geometry and dedicated research plan confirmations are required." (
                request.GeometryIndependentlyVerified && request.DedicatedResearchPlan)
            let! raw,sourceHash = collectionSource settings request.SeedBase request.CollectionId
            let! folder = originalFolder settings request.CaseId
            let! original = EclipseDataset.load folder
            let planHash = sha256 original.PlanPath
            let structureHash = sha256 original.StructurePath
            let root = Path.Combine(outputFolderPath settings request.SeedBase,"dicom-exports")
            Directory.CreateDirectory root |> ignore
            let id = DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff") + "-" + Guid.NewGuid().ToString("N")
            let staging = Path.Combine(root,".staging-"+id)
            let destination = Path.Combine(root,id)
            Directory.CreateDirectory staging |> ignore
            try
                let dose = Path.Combine(staging,"RD-TOPAS-RESEARCH.dcm")
                let manifest = Path.Combine(staging,"manifest.json")
                let confirmation : EclipseExport.Confirmation = {
                    GeometryIndependentlyVerified=request.GeometryIndependentlyVerified
                    DedicatedResearchPlan=request.DedicatedResearchPlan
                }
                do! EclipseExport.writeResearchCandidate original raw dose confirmation
                do! Result.requireTrue "Original source, plan or structure changed while exporting." (
                    sha256 raw = sourceHash && sha256 original.PlanPath = planHash
                    && sha256 original.StructurePath = structureHash)
                let audit = {|
                    Schema="topas-eclipse-research-export/1"
                    CreatedUtc=DateTime.UtcNow.ToString("O")
                    CaseId=request.CaseId; SeedBase=request.SeedBase; CollectionId=request.CollectionId
                    SourceDoseSha256=sourceHash; ResearchDoseSha256=sha256 dose
                    OriginalPlanUid=original.Chain.PlanUid; OriginalPlanSha256=planHash
                    OriginalStructureUid=original.Chain.StructureUid; OriginalStructureSha256=structureHash
                    FrameUid=original.Chain.FrameUid
                    Normalisation="None; raw Gy values preserved"
                    GeometryIndependentlyVerified=request.GeometryIndependentlyVerified
                    DedicatedResearchPlan=request.DedicatedResearchPlan
                    Warning="Research compatibility candidate only; uncalibrated raw history sum. Not for clinical use."
                |}
                File.WriteAllText(manifest,JsonSerializer.Serialize(audit,JsonSerializerOptions(WriteIndented=true)))
                Directory.Move(staging,destination)
                return { DosePath=Path.Combine(destination,"RD-TOPAS-RESEARCH.dcm")
                         ManifestPath=Path.Combine(destination,"manifest.json") }
            finally
                if Directory.Exists staging then Directory.Delete(staging,true)
        }
    with ex -> Error ("Cannot export research dose: " + ex.Message)


/// Prepares a separate versioned CT package using the existing pixel-verified masking implementation.
let prepare (settings:TsebtSettings) (request:PreparePatientCtRequest) : Result<PreparePatientCtResult,string> =
    try
        result {
            let! folder = originalFolder settings request.CaseId
            let! original = EclipseDataset.load folder
            do! Result.requireTrue "Choose exactly one named retained-body ROI." (
                original.RoiNames |> List.filter ((=) request.BodyRoi) |> List.length = 1)
            let mode =
                match request.Mode with
                | Heterogeneous -> CtMasking.PreserveInsideBody
                | ZeroHu -> CtMasking.ReplaceInsideWithZeroHu
            let root = Path.Combine(Path.GetDirectoryName(folder),"prepared")
            Directory.CreateDirectory root |> ignore
            do! Result.requireTrue "Linked prepared dataset folders are unsupported." (noLink root)
            let id = DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff") + "-" + Guid.NewGuid().ToString("N")
            let destination = Path.Combine(root,id)
            let! summary =
                PatientCtPreparation.prepareFromPaths original.CtPaths original.StructurePath request.BodyRoi
                    mode request.AllowNestedClosedPlanar (Some(original.Chain.PlanUid,original.PlanPath)) destination
            return {
                DicomFolder=Path.Combine(destination,"dicom")
                ManifestPath=Path.Combine(destination,"manifest.json")
                RetainedVoxels=summary.RetainedVoxels
                OutsideVoxels=summary.OutsideVoxels
                RetainedVolumeCm3=summary.RetainedVolumeCm3
            }
        }
    with ex -> Error ("Cannot prepare patient CT: " + ex.Message)
