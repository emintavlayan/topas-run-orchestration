#r "nuget: fo-dicom, 5.2.6"
#r "nuget: FsToolkit.ErrorHandling, 4.18.0"
#load "../../src/Server/PatientDoseGeometry.fs"

#load "DicomPatient.fs"

open System
open System.IO
open System.Globalization
open FellowOakDicom
open FellowOakDicom.Imaging
open FsToolkit.ErrorHandling
open PatientDoseGeometry
open DicomPatient

/// Reads scaled physical Gy from an uncompressed, unsigned 16- or 32-bit axial RTDOSE object.
let readDose (ct: CtSeries) (path: string) = result {
    let dataset = (DicomFile.Open path).Dataset
    do! Result.requireTrue "Expected an RTDOSE object with physical dose in Gy." (
        text dataset DicomTag.Modality = "RTDOSE"
        && text dataset DicomTag.SOPClassUID = "1.2.840.10008.5.1.4.1.1.481.2"
        && text dataset DicomTag.DoseUnits = "GY" && text dataset DicomTag.DoseType = "PHYSICAL")
    do! Result.requireTrue "Dose frame of reference differs from CT." (
        text dataset DicomTag.FrameOfReferenceUID = ct.Slices[0].FrameUid)
    let syntax = dataset.InternalTransferSyntax
    do! Result.requireTrue "Only native little-endian RTDOSE pixel data is supported." (
        BitConverter.IsLittleEndian &&
        (syntax = DicomTransferSyntax.ExplicitVRLittleEndian || syntax = DicomTransferSyntax.ImplicitVRLittleEndian))
    let! grid,z0 = readPlane dataset
    let scaling = dataset.GetSingleValue<float>(DicomTag.DoseGridScaling)
    do! Result.requireTrue "DoseGridScaling must be positive and finite." (scaling > 0. && Double.IsFinite scaling)
    let pixels = DicomPixelData.Create(dataset)
    let bits = int pixels.BitsAllocated
    let n = pixels.NumberOfFrames
    let size = int64 grid.Columns * int64 grid.Rows * int64 n
    do! Result.requireTrue "Unsupported RTDOSE pixel representation or grid size (100 million samples maximum)." (
        (bits = 16 || bits = 32) && int pixels.BitsStored = bits && int pixels.HighBit = bits-1
        && pixels.SamplesPerPixel = 1us && dataset.GetSingleValue<uint16>(DicomTag.PixelRepresentation) = 0us
        && n > 0 && size <= 100000000L)
    let offsets =
        if n = 1 && not (dataset.Contains DicomTag.GridFrameOffsetVector) then [|0.|]
        else numbers dataset DicomTag.GridFrameOffsetVector
    do! Result.requireTrue "Invalid GridFrameOffsetVector length or coordinates." (
        offsets.Length = n && Array.forall Double.IsFinite offsets)
    let! z =
        if near 0.000001 offsets[0] 0. then Ok (offsets |> Array.map ((+) z0))
        elif near 0.000001 offsets[0] z0 then Ok offsets
        else Error "Unsupported GridFrameOffsetVector convention."
    let pairs = Array.pairwise z
    do! Result.requireTrue "Dose frame offsets must be strictly monotonic." (
        (pairs |> Array.forall (fun (a,b) -> a < b)) || (pairs |> Array.forall (fun (a,b) -> a > b)))
    let frames =
        Array.init n (fun frame ->
            let bytes = pixels.GetFrame(frame).Data
            let count = grid.Columns * grid.Rows
            if bytes.Length <> count*(bits/8) then failwith "Dose frame byte length differs from grid dimensions."
            Array.init count (fun index ->
                let value =
                    if bits = 16 then float (BitConverter.ToUInt16(bytes, index*2))
                    else float (BitConverter.ToUInt32(bytes, index*4))
                value*scaling))
    let sorted = Array.zip z frames |> Array.sortBy fst
    return! createDoseGrid grid (Array.map fst sorted) (Array.map snd sorted)
}

/// Formats exported physical samples using round-trip invariant numeric values.
let csv (values: float array) =
    values |> Array.map (fun value -> value.ToString("R", CultureInfo.InvariantCulture)) |> String.concat ","

/// Exports one CT plane's selected shell using full-voxel centre inclusion and interpolated dose.
let exportPlane (ct: CtSeries) (body: Contours) (skin: Contours) dose (writer: StreamWriter) index = result {
    let slice = ct.Slices[index]
    let grid = slice.Plane
    let! bodyPolygons = body.Planes |> Map.tryFind index |> Result.requireSome "Selected skin plane has no body contour."
    let! bodyMask = rasterize grid body.Composition bodyPolygons
    let! skinMask = rasterize grid skin.Composition skin.Planes[index]
    let! cx,cy = centre grid bodyMask
    let volume = grid.Dxmm*grid.Dymm*ct.SpacingMm
    let mutable count = 0
    let mutable failure = None
    for voxel in 0..skinMask.Length-1 do
        if skinMask[voxel] && Option.isNone failure then
            let x,y = position grid voxel
            if not bodyMask[voxel] then failure <- Some "Skin extends outside selected retained body."
            elif near 0.0000001 x cx && near 0.0000001 y cy then failure <- Some "Skin contains a sample on the anatomical centre axis."
            else
                match tryDoseAt dose (x,y,slice.Zmm) with
                | None -> failure <- Some "Selected skin extends outside the dose sample-centre grid."
                | Some gy ->
                    writer.WriteLine(csv [|x;y;slice.Zmm;cx;cy;volume;gy|])
                    count <- count+1
    match failure with
    | Some message -> return! Error $"CT plane z={slice.Zmm} mm: {message}"
    | None ->
        do! Result.requireTrue "Contour plane has no included CT voxel centres." (count > 0)
        return count
}

/// Writes the completed sample file atomically and never overwrites an existing export.
let export (ct: CtSeries) (body: Contours) (skin: Contours) dose (output: string) = result {
    let outputPath = Path.GetFullPath output
    do! Result.requireTrue "Output must be a new .csv file." (
        Path.GetExtension(outputPath) = ".csv" && not (File.Exists outputPath))
    let directory = Path.GetDirectoryName outputPath
    do! Result.requireTrue "Output directory must already exist." (Directory.Exists directory)
    let temporary = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".tmp")
    try
        let written = result {
            use writer = new StreamWriter(temporary)
            writer.WriteLine("x_mm,y_mm,z_mm,centre_x_mm,centre_y_mm,volume_mm3,dose_gy")
            let! counts =
                skin.Planes |> Map.toList |> List.map fst
                |> List.traverseResultM (exportPlane ct body skin dose writer)
            let count = List.sum counts
            do! Result.requireTrue "Export exceeds the app's two-million-row limit; use separate anatomical regions." (count > 0 && count <= 2000000)
            return count
        }
        let! count = written
        do! Result.requireTrue "Export exceeds the app's 512 MiB limit." (FileInfo(temporary).Length <= 512L*1024L*1024L)
        File.Move(temporary, outputPath, false)
        return count
    finally
        if File.Exists temporary then File.Delete temporary
}

/// Runs the deliberately restricted research adapter with explicit dose calibration confirmation.
let prepare args = result {
    match args with
    | [ctFolder; rtStructure; rtDose; bodyName; skinName; output; "--confirmed-accumulated-gy"] ->
        let! ct = readCtSeries ctFolder
        let structures = (DicomFile.Open rtStructure).Dataset
        do! Result.requireTrue "Expected an RTSTRUCT from the CT study." (
            text structures DicomTag.Modality = "RTSTRUCT"
            && text structures DicomTag.StudyInstanceUID = ct.Slices[0].StudyUid)
        let! body = readRoi ct structures bodyName
        let! skin = readRoi ct structures skinName
        let! dose = readDose ct rtDose
        return! export ct body skin dose output
    | _ ->
        return! Error "Usage: prepare.fsx -- <CT folder> <RTSTRUCT> <RTDOSE> <body ROI> <skin ROI> <output.csv> --confirmed-accumulated-gy"
}

/// Executes the command and reports validation errors without leaving a partial CSV.
let run () =
    try
        fsi.CommandLineArgs |> Array.skip 1 |> Array.filter ((<>) "--") |> Array.toList |> prepare
    with ex -> Error ex.Message

match run () with
| Ok count -> printfn "Exported %d skin samples. Compare ROI volume and dose against an independent viewer before use." count
| Error message ->
    eprintfn "%s" message
    Environment.ExitCode <- 1
