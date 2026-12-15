#r "nuget: fo-dicom, 5.2.6"
#r "nuget: FsToolkit.ErrorHandling, 4.18.0"
#load "../../src/Server/PatientDoseGeometry.fs"
#load "DicomPatient.fs"

open System
open FellowOakDicom
open FsToolkit.ErrorHandling
open PatientDoseGeometry
open DicomPatient

/// Represents a named evaluation ROI and its intended depth interval.
let expected =
    [ for region in ["Head";"Torso"] do
          for depth in ["00_05";"05_10";"10_15";"15_20"] do
              yield region + "_" + depth + "mm" ]

/// Computes a voxel-centre volume and reports contour planes for one ROI.
let inspectRoi (ct: CtSeries) (structures: DicomDataset) name = result {
    let! roi = readRoi ct structures name
    let! counts =
        roi.Planes |> Map.toList |> List.traverseResultM (fun (index,polygons) -> result {
            let! mask = rasterize ct.Slices[index].Plane roi.Composition polygons
            return mask |> Array.sumBy (fun inside -> if inside then 1L else 0L)
        })
    let plane = ct.Slices[0].Plane
    let count = List.sum counts
    do! Result.requireTrue "ROI contains no included voxel centres." (count > 0L)
    return name, roi.Planes.Count, float count * plane.Dxmm * plane.Dymm * ct.SpacingMm / 1000.
}

/// Reports the exported geometry and required ROI readiness without modifying any DICOM.
let inspect ctFolder rsPath = result {
    let! ct = readCtSeries ctFolder
    let structures = (DicomFile.Open(rsPath: string)).Dataset
    do! Result.requireTrue "Expected RTSTRUCT from the selected CT study." (
        text structures DicomTag.Modality = "RTSTRUCT"
        && text structures DicomTag.StudyInstanceUID = ct.Slices[0].StudyUid)
    let grid = ct.Slices[0].Plane
    printfn "CT: %d x %d x %d; spacing %.4f x %.4f x %.4f mm" grid.Columns grid.Rows ct.Slices.Length grid.Dxmm grid.Dymm ct.SpacingMm
    let names = items structures DicomTag.StructureSetROISequence |> List.map (fun roi -> text roi DicomTag.ROIName)
    printfn "Available ROIs: %s" (String.concat ", " names)
    let mutable failures = []
    for name in "BodyTrunc" :: expected do
        match inspectRoi ct structures name with
        | Ok (roi,planes,volume) -> printfn "OK %s: %d planes, %.3f cm3" roi planes volume
        | Error message ->
            printfn "CHECK %s: %s" name message
            failures <- name :: failures
    do! Result.requireTrue "One or more required ROIs need review." failures.IsEmpty
    return ()
}

/// Runs the export inspection command.
let run () =
    try
        match fsi.CommandLineArgs |> Array.skip 1 |> Array.filter ((<>) "--") |> Array.toList with
        | [ct;rs] -> inspect ct rs
        | _ -> Error "Usage: inspect.fsx -- <CT folder> <RTSTRUCT>"
    with ex -> Error ex.Message

match run () with
| Ok () -> printfn "Required ROI inspection completed."
| Error message ->
    eprintfn "%s" message
    Environment.ExitCode <- 1
