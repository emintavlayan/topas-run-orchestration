#r "nuget: fo-dicom, 5.2.6"
#r "nuget: FsToolkit.ErrorHandling, 4.18.0"
#load "../../src/Server/PatientDoseGeometry.fs"

open System
open System.IO
open System.Globalization
open FellowOakDicom
open FellowOakDicom.Imaging
open FsToolkit.ErrorHandling
open PatientDoseGeometry

/// Represents one conventional CT image's physical grid and DICOM identifiers.
type CtSlice = {
    Plane: PlaneGrid
    Zmm: float
    InstanceUid: string
    SeriesUid: string
    StudyUid: string
    FrameUid: string
}

/// Represents a regular canonical axial CT series.
type CtSeries = { Slices: CtSlice array; SpacingMm: float }

/// Represents one ROI's contour composition and polygons indexed by CT plane.
type Contours = { Composition: ContourComposition; Planes: Map<int, (float * float) array array> }

/// Reads a required DICOM string without supplying a guessed default.
let text (dataset: DicomDataset) tag = dataset.GetSingleValue<string>(tag)

/// Reads an array of physical DICOM coordinates.
let numbers (dataset: DicomDataset) tag = dataset.GetValues<float>(tag)

/// Reads the datasets of a required DICOM sequence.
let items (dataset: DicomDataset) tag = dataset.GetSequence(tag).Items |> Seq.toList

/// Checks coordinate agreement with an explicit tolerance.
let near (tolerance: float) (a: float) (b: float) = abs (a-b) <= tolerance

/// Reads only canonical axial orientation; other valid DICOM orientations need a general affine adapter.
let readPlane (dataset: DicomDataset) = result {
    let orientation = numbers dataset DicomTag.ImageOrientationPatient
    let origin = numbers dataset DicomTag.ImagePositionPatient
    let spacing = numbers dataset DicomTag.PixelSpacing
    do! Result.requireTrue "Only canonical axial LPS orientation [1,0,0,0,1,0] is supported." (
        orientation.Length = 6 && Array.forall2 (near 0.000001) orientation [|1.;0.;0.;0.;1.;0.|])
    do! Result.requireTrue "Invalid image position or pixel spacing." (
        origin.Length = 3 && spacing.Length = 2 && Array.forall Double.IsFinite origin)
    let grid = {
        X0mm = origin[0]; Y0mm = origin[1]; Dxmm = spacing[1]; Dymm = spacing[0]
        Columns = int (dataset.GetSingleValue<uint16>(DicomTag.Columns))
        Rows = int (dataset.GetSingleValue<uint16>(DicomTag.Rows))
    }
    do! Result.requireTrue "Invalid plane dimensions or spacing." (validPlane grid)
    return grid, origin[2]
}

/// Reads geometry and UIDs from a conventional CT image without altering the CT pixels.
let readCtSlice (path: string) = result {
    let dataset = (DicomFile.Open path).Dataset
    do! Result.requireTrue "CT folder must contain only conventional CT images." (
        text dataset DicomTag.Modality = "CT" && text dataset DicomTag.SOPClassUID = "1.2.840.10008.5.1.4.1.1.2")
    let! grid,z = readPlane dataset
    return {
        Plane = grid; Zmm = z
        InstanceUid = text dataset DicomTag.SOPInstanceUID
        SeriesUid = text dataset DicomTag.SeriesInstanceUID
        StudyUid = text dataset DicomTag.StudyInstanceUID
        FrameUid = text dataset DicomTag.FrameOfReferenceUID
    }
}

/// Checks common in-plane sampling, identifiers, regular z spacing and unique instances.
let readCtSeries (folder: string) = result {
    let! loaded = Directory.GetFiles folder |> Array.toList |> List.traverseResultM readCtSlice
    let slices = loaded |> List.sortBy _.Zmm |> List.toArray
    do! Result.requireTrue "At least two CT slices are required." (slices.Length >= 2)
    let first = slices[0]
    let spacing = slices[1].Zmm-first.Zmm
    do! Result.requireTrue "Invalid CT slice spacing." (spacing > 0. && Double.IsFinite spacing)
    do! Result.requireTrue "CT must be a single study, series and spatial frame." (
        slices |> Array.forall (fun s ->
            s.FrameUid = first.FrameUid && s.SeriesUid = first.SeriesUid && s.StudyUid = first.StudyUid))
    do! Result.requireTrue "CT plane geometry varies across slices (tilt or changing grid)." (
        slices |> Array.forall (fun s ->
            s.Plane.Rows = first.Plane.Rows && s.Plane.Columns = first.Plane.Columns
            && near 0.0001 s.Plane.X0mm first.Plane.X0mm && near 0.0001 s.Plane.Y0mm first.Plane.Y0mm
            && near 0.000001 s.Plane.Dxmm first.Plane.Dxmm && near 0.000001 s.Plane.Dymm first.Plane.Dymm))
    do! Result.requireTrue "CT z spacing must be regular; gaps and duplicated slices are unsupported." (
        slices |> Array.pairwise |> Array.forall (fun (a,b) -> near 0.001 (b.Zmm-a.Zmm) spacing))
    do! Result.requireTrue "Duplicate CT SOP instance UID." (
        (slices |> Array.distinctBy _.InstanceUid |> Array.length) = slices.Length)
    return { Slices = slices; SpacingMm = spacing }
}

/// Resolves exactly one item matching the requested ROI identity.
let exactlyOne message values =
    match values with
    | [value] -> Ok value
    | _ -> Error message

/// Reads a closed contour, verifies its CT plane and checks any explicit image reference.
let readContour (ct: CtSeries) (contour: DicomDataset) = result {
    let kind = text contour DicomTag.ContourGeometricType
    do! Result.requireTrue "Unsupported contour geometric type." (kind = "CLOSED_PLANAR" || kind = "CLOSEDPLANAR_XOR")
    let data = numbers contour DicomTag.ContourData
    let count = contour.GetSingleValue<int>(DicomTag.NumberOfContourPoints)
    do! Result.requireTrue "Invalid contour point count or coordinates." (
        count >= 3 && data.Length = 3*count && Array.forall Double.IsFinite data)
    let z = data[2]
    do! Result.requireTrue "Nonplanar contour." ([0..count-1] |> List.forall (fun i -> near 0.01 data[3*i+2] z))
    let index =
        ct.Slices
        |> Array.mapi (fun index slice -> index, abs (slice.Zmm-z))
        |> Array.minBy snd |> fst
    do! Result.requireTrue "Contour does not lie on an exported CT plane." (near 0.01 ct.Slices[index].Zmm z)
    if contour.Contains(DicomTag.ContourImageSequence) then
        let references = items contour DicomTag.ContourImageSequence
        do! Result.requireTrue "Contour references a different CT SOP instance." (
            not references.IsEmpty && (references |> List.forall (fun reference ->
                text reference DicomTag.ReferencedSOPInstanceUID = ct.Slices[index].InstanceUid)))
    let polygon = Array.init count (fun i -> data[3*i],data[3*i+1])
    return index,kind,polygon
}

/// Reads the named ROI and rejects unknown frames, empty ROIs and mixed composition semantics.
let readRoi (ct: CtSeries) (structures: DicomDataset) name = result {
    let! roi =
        items structures DicomTag.StructureSetROISequence
        |> List.filter (fun item -> text item DicomTag.ROIName = name)
        |> exactlyOne ("ROI must exist exactly once: " + name)
    do! Result.requireTrue "ROI frame of reference differs from CT." (
        text roi DicomTag.ReferencedFrameOfReferenceUID = ct.Slices[0].FrameUid)
    let number = roi.GetSingleValue<int>(DicomTag.ROINumber)
    let! definition =
        items structures DicomTag.ROIContourSequence
        |> List.filter (fun item -> item.GetSingleValue<int>(DicomTag.ReferencedROINumber) = number)
        |> exactlyOne ("ROI contour definition must exist exactly once: " + name)
    let! contours = items definition DicomTag.ContourSequence |> List.traverseResultM (readContour ct)
    do! Result.requireTrue "ROI has no contours." (not contours.IsEmpty)
    let! composition =
        match contours |> List.map (fun (_,kind,_) -> kind) |> List.distinct with
        | ["CLOSED_PLANAR"] -> Ok DisjointClosedPlanar
        | ["CLOSEDPLANAR_XOR"] -> Ok ExclusiveOr
        | _ -> Error "Mixed contour composition is unsupported."
    let planes =
        contours
        |> List.groupBy (fun (index,_,_) -> index)
        |> List.map (fun (index,group) -> index, (group |> List.map (fun (_,_,polygon) -> polygon) |> List.toArray))
        |> Map.ofList
    return { Composition = composition; Planes = planes }
}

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
