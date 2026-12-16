module DicomPatient

open System
open System.IO
open System.Globalization
open FellowOakDicom
open FellowOakDicom.Imaging
open FsToolkit.ErrorHandling
open PatientDoseGeometry

/// Represents one conventional CT image's physical grid and DICOM identifiers.
type CtSlice = {
    FilePath: string
    Plane: PlaneGrid
    Zmm: float
    InstanceUid: string
    PatientId: string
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

/// Reads geometry and UIDs from an already opened conventional CT image.
let readCtSliceDataset (path: string) (dataset: DicomDataset) = result {
    do! Result.requireTrue "CT folder must contain only conventional CT images." (
        text dataset DicomTag.Modality = "CT" && text dataset DicomTag.SOPClassUID = "1.2.840.10008.5.1.4.1.1.2")
    let! grid,z = readPlane dataset
    return {
        FilePath = path; Plane = grid; Zmm = z
        InstanceUid = text dataset DicomTag.SOPInstanceUID
        PatientId = text dataset DicomTag.PatientID
        SeriesUid = text dataset DicomTag.SeriesInstanceUID
        StudyUid = text dataset DicomTag.StudyInstanceUID
        FrameUid = text dataset DicomTag.FrameOfReferenceUID
    }
}

/// Reads geometry and UIDs without altering the CT pixels.
let readCtSlice (path: string) = readCtSliceDataset path (DicomFile.Open path).Dataset

/// Checks common in-plane sampling, identifiers, regular z spacing and unique instances.
let validateCtSlices (loaded: CtSlice list) = result {
    let slices = loaded |> List.sortBy _.Zmm |> List.toArray
    do! Result.requireTrue "At least two CT slices are required." (slices.Length >= 2)
    let first = slices[0]
    let spacing = slices[1].Zmm-first.Zmm
    do! Result.requireTrue "Invalid CT slice spacing." (spacing > 0. && Double.IsFinite spacing)
    do! Result.requireTrue "CT must be a single patient, study, series and spatial frame." (
        slices |> Array.forall (fun s ->
            s.PatientId = first.PatientId && s.FrameUid = first.FrameUid && s.SeriesUid = first.SeriesUid && s.StudyUid = first.StudyUid))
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

/// Reads and validates exactly the supplied original CT instances.
let readCtSeriesFromPaths (paths: string list) = result {
    let! loaded = paths |> List.traverseResultM readCtSlice
    return! validateCtSlices loaded
}

/// Reads and validates a directory containing only the selected CT images.
let readCtSeries (folder: string) = readCtSeriesFromPaths (Directory.GetFiles folder |> Array.toList)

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

/// Reads the named ROI using an explicit per-operation contour composition policy.
let readRoiWithNestedPolicy allowNested (ct: CtSeries) (structures: DicomDataset) name = result {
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
        | ["CLOSED_PLANAR"] when allowNested -> Ok ExclusiveOr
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

/// Preserves the existing command-line opt-in without changing process-wide state in web requests.
let readRoi ct structures name =
    readRoiWithNestedPolicy (Environment.GetEnvironmentVariable("TSEBT_ECLIPSE_NESTED_CONTOURS") = "1") ct structures name
