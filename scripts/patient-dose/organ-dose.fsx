#r "nuget: fo-dicom, 5.2.6"
#r "nuget: FsToolkit.ErrorHandling, 4.18.0"
#load "../../src/Server/PatientDoseGeometry.fs"
#load "../../src/Server/VolumeDose.fs"
#load "DicomPatient.fs"
#load "DicomDose.fs"

open System
open System.IO
open System.Globalization
open FellowOakDicom
open FsToolkit.ErrorHandling
open DicomPatient
open DicomDose
open PatientDoseGeometry
open VolumeDose

/// Samples a structure only where retained transport anatomy and dose coverage are present.
let sampleRoi (ct: CtSeries) (body: Contours) (roi: Contours) dose = result {
    let samples = ResizeArray<Sample>()
    let! _ =
        roi.Planes |> Map.toList |> List.traverseResultM (fun (index,polygons) -> result {
            let slice = ct.Slices[index]
            let! retained = body.Planes |> Map.tryFind index |> Result.requireSome "ROI lies beyond retained body planes."
            let! bodyMask = rasterize slice.Plane body.Composition retained
            let! mask = rasterize slice.Plane roi.Composition polygons
            let volume = slice.Plane.Dxmm * slice.Plane.Dymm * ct.SpacingMm
            let mutable error = None
            for i in 0..mask.Length-1 do
                if mask[i] && Option.isNone error then
                    if not bodyMask[i] then error <- Some "ROI includes voxels outside BodyTrunc; delineate the intended retained region explicitly."
                    else
                        let x,y = position slice.Plane i
                        match tryDoseAt dose (x,y,slice.Zmm) with
                        | None -> error <- Some "ROI extends outside dose grid."
                        | Some gy -> samples.Add { DoseGy = gy; VolumeMm3 = volume }
            match error with
            | Some message -> return! Error message
            | None -> return ()
        })
    return samples.ToArray()
}

/// Formats invariant numeric values for CSV.
let number (value: float) = value.ToString("R",CultureInfo.InvariantCulture)

/// Exports one statistics row for every explicitly selected organ or skin ROI.
let runAnalysis ctFolder rsPath rdPath bodyName output names = result {
    do! Result.requireTrue "Select at least one unique ROI." (not (List.isEmpty names) && List.distinct names = names)
    do! Result.requireTrue "Output must be a new CSV file." (Path.GetExtension(output: string) = ".csv" && not (File.Exists output))
    let! ct = readCtSeries ctFolder
    let structures = (DicomFile.Open(rsPath: string)).Dataset
    do! Result.requireTrue "Expected RTSTRUCT from the selected CT study." (
        text structures DicomTag.Modality = "RTSTRUCT" && text structures DicomTag.StudyInstanceUID = ct.Slices[0].StudyUid)
    let! body = readRoi ct structures bodyName
    let! dose = readDose ct rdPath
    let! rows = names |> List.traverseResultM (fun name -> result {
        let! roi = readRoi ct structures name
        let! samples = sampleRoi ct body roi dose
        let! summary = summarize samples
        let escaped = "\"" + name.Replace("\"","\"\"") + "\""
        return String.concat "," (escaped :: ([summary.VolumeCm3;summary.MeanGy;summary.MinimumGy;summary.MaximumGy;summary.D98Gy;summary.D95Gy;summary.D50Gy;summary.D2Gy] |> List.map number))
    })
    use stream = new FileStream(output,FileMode.CreateNew,FileAccess.Write)
    use writer = new StreamWriter(stream)
    writer.WriteLine("roi,volume_cm3,mean_gy,min_gy,max_gy,d98_gy,d95_gy,d50_gy,d2_gy")
    for row in rows do writer.WriteLine row
    return rows.Length
}

/// Requires explicit confirmation that the dose represents the intended accumulated physical Gy.
let run () =
    try
        match fsi.CommandLineArgs |> Array.skip 1 |> Array.filter ((<>) "--") |> Array.toList with
        | ct::rs::rd::body::output::"--confirmed-accumulated-gy"::names -> runAnalysis ct rs rd body output names
        | _ -> Error "Usage: organ-dose.fsx -- <CT> <RS> <RD> <body ROI> <output.csv> --confirmed-accumulated-gy <ROI names...>"
    with ex -> Error ex.Message

match run () with
| Ok count -> printfn "Exported %d structure dose summaries." count
| Error message ->
    eprintfn "%s" message
    Environment.ExitCode <- 1
