#r "nuget: fo-dicom, 5.2.6"
#r "nuget: FsToolkit.ErrorHandling, 4.18.0"
#load "../../src/Server/PatientDoseGeometry.fs"
#load "../../src/Server/CtMasking.fs"
#load "DicomPatient.fs"

#load "../../src/Dicom/PatientCtPreparation.fs"

open System
open FsToolkit.ErrorHandling
open CtMasking
open PatientCtPreparation

/// Parses an explicit research preparation mode.
let parseMode mode =
    match mode with
    | "heterogeneous" -> Ok PreserveInsideBody
    | "zero-hu" -> Ok ReplaceInsideWithZeroHu
    | _ -> Error "Preparation mode must be heterogeneous or zero-hu."

/// Executes the command without modifying the source DICOM files.
let run () =
    try
        let args = fsi.CommandLineArgs |> Array.skip 1 |> Array.filter ((<>) "--") |> Array.toList
        result {
            match args with
            | [ct; rs; body; mode; output] ->
                let! preparation = parseMode mode
                return! prepare ct rs body preparation output
            | _ ->
                return! Error "Usage: prepare-ct.fsx -- <CT folder> <RTSTRUCT> <body ROI> <heterogeneous|zero-hu> <new output folder>"
        }
    with ex -> Error ex.Message

match run () with
| Ok (inside,outside) -> printfn "Prepared derived CT and RTSTRUCT. Retained %d voxels; %d outside voxels. Verify geometry and HU before TOPAS transport." inside outside
| Error message ->
    eprintfn "%s" message
    Environment.ExitCode <- 1
