module PatientImport

open System
open System.IO
open FellowOakDicom
open FsToolkit.ErrorHandling
open Shared

/// Represents only the DICOM objects needed for the first patient import.
type private ImportObject =
    | Ct of CtImage.CtSlice
    | RtStructure of RtStructure.StructureSet
    | OtherDicom

/// Checks that a directory exists without following a symbolic link.
let private regularDirectory (path: string) =
    Directory.Exists path
    && (File.GetAttributes(path) &&& FileAttributes.ReparsePoint) = enum<FileAttributes> 0

/// Resolves the fixed server-side directory for anonymised patient exports.
let private patientsRoot (appRoot: string) = Path.Combine(appRoot, "patients")

/// Lists only immediate anonymised case folders with an original subdirectory.
let listFolders (appRoot: string) : Result<string list, string> =
    try
        let root = patientsRoot appRoot
        if not (Directory.Exists root) then
            Ok []
        elif not (regularDirectory root) then
            Error "The patients directory must not be a symbolic link."
        else
            Directory.EnumerateDirectories root
            |> Seq.filter (fun path -> regularDirectory path && regularDirectory (Path.Combine(path, "original")))
            |> Seq.map (fun path -> Path.GetFileName path)
            |> Seq.sort
            |> Seq.toList
            |> Ok
    with _ ->
        Error "Could not list the server-side patient import folders."

/// Checks whether a filename is a supported DICOM export candidate.
let private isCandidate (path: string) =
    match Path.GetExtension(path).ToLowerInvariant() with
    | "" | ".dcm" | ".dicom" -> true
    | _ -> false

/// Reads one DICOM file without eagerly loading the CT pixel buffer.
let private readFile (path: string) : Result<ImportObject, string> =
    try
        let file = DicomFile.Open(path, FileReadOption.ReadLargeOnDemand)
        if isNull file then
            Error "A DICOM candidate could not be parsed."
        else
            let dataset = file.Dataset
            match dataset.GetSingleValueOrDefault<string>(DicomTag.SOPClassUID, "") with
            | "1.2.840.10008.5.1.4.1.1.2" -> Ok (Ct (CtImage.read dataset))
            | "1.2.840.10008.5.1.4.1.1.481.3" -> Ok (RtStructure (RtStructure.read dataset))
            | "1.2.840.10008.5.1.4.1.1.2.1" -> Error "Enhanced multiframe CT is not supported in this import."
            | "" -> Error "A DICOM candidate has no SOP class UID."
            | _ -> Ok OtherDicom
    with ex ->
        Error $"A DICOM candidate could not be read ({ex.GetType().Name})."

/// Chooses the single structure set and validates the CT series it references.
let private matchObjects (caseId: string) (objects: ImportObject list) : Result<PatientImportPreview, string> = result {
    let structureSets = objects |> List.choose (fun item -> match item with RtStructure value -> Some value | Ct _ | OtherDicom -> None)
    let! structures =
        match structureSets with
        | [value] -> Ok value
        | [] -> Error "No RT Structure Set was found."
        | _ -> Error "More than one RT Structure Set was found. Export one structure set per case folder."
    let! seriesUid =
        match Set.toList structures.ReferencedSeriesUids with
        | [uid] -> Ok uid
        | _ -> Error "RTSTRUCT does not identify exactly one CT series."
    let slices =
        objects
        |> List.choose (fun item ->
            match item with
            | Ct slice when slice.SeriesInstanceUid = seriesUid -> Some slice
            | Ct _ | RtStructure _ | OtherDicom -> None)
    let! ct = CtImage.validateSeries slices
    do! RtStructure.validateAgainst ct structures
    return {
        CaseId = caseId
        Ct = ct.Summary
        StructureSetUid = structures.SopInstanceUid
        Structures = structures.Structures
    }
}

/// Inspects an existing server folder without modifying or copying the exported DICOM files.
let inspect (appRoot: string) (caseId: string) : Result<PatientImportPreview, string> = result {
    let! folders = listFolders appRoot
    do! Result.requireTrue "Choose an existing patient import folder." (List.contains caseId folders)
    let folder = Path.Combine(patientsRoot appRoot, caseId, "original")
    let! files =
        try
            if not (regularDirectory folder) then
                Error "The original DICOM directory is unavailable."
            else
                let options = EnumerationOptions(RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false)
                Directory.EnumerateFiles(folder, "*", options)
                |> Seq.filter isCandidate
                |> Seq.sort
                |> Seq.truncate 10001
                |> Seq.toList
                |> Ok
        with _ ->
            Error "Could not enumerate the original DICOM directory."
    do! Result.requireTrue "No DICOM candidate files were found." (not files.IsEmpty)
    do! Result.requireTrue "The import exceeds the 10,000-file inspection limit." (files.Length <= 10000)
    let! objects = files |> List.map readFile |> List.sequenceResultM
    return! matchObjects caseId objects
}
