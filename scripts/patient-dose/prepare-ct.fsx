#r "nuget: fo-dicom, 5.2.6"
#r "nuget: FsToolkit.ErrorHandling, 4.18.0"
#load "../../src/Server/PatientDoseGeometry.fs"
#load "../../src/Server/CtMasking.fs"
#load "DicomPatient.fs"

open System
open System.IO
open System.Text.Json
open FellowOakDicom
open FellowOakDicom.Imaging
open FellowOakDicom.IO.Buffer
open FsToolkit.ErrorHandling
open PatientDoseGeometry
open DicomPatient
open CtMasking

/// Generates a new DICOM UID for a derived series or instance.
let newUid () = DicomUID.Generate().UID

/// Writes a single string-valued DICOM element.
let put (dataset: DicomDataset) tag (value: string) =
    dataset.AddOrUpdate<string>(tag, value) |> ignore

/// Writes a derived DICOM file with newly constructed file meta information.
let save (dataset: DicomDataset) (path: string) =
    DicomFile(dataset).Save(path)

/// Reads all nested dataset items, including those in referenced-series and contour-image sequences.
let rec descendants (dataset: DicomDataset) : seq<DicomDataset> = seq {
    yield dataset
    for item in dataset do
        match item with
        | :? DicomSequence as sequence ->
            for child in sequence.Items do
                yield! descendants child
        | _ -> ()
}

/// Validates that a structure set references only the selected CT frame and series.
let validateStructureSet (ct: CtSeries) (dataset: DicomDataset) = result {
    let first = ct.Slices[0]
    let instances = ct.Slices |> Array.map _.InstanceUid |> Set.ofArray
    do! Result.requireTrue "Expected RTSTRUCT from the selected CT study." (
        text dataset DicomTag.Modality = "RTSTRUCT"
        && text dataset DicomTag.SOPClassUID = "1.2.840.10008.5.1.4.1.1.481.3"
        && text dataset DicomTag.StudyInstanceUID = first.StudyUid)
    let rois = items dataset DicomTag.StructureSetROISequence
    do! Result.requireTrue "RTSTRUCT has an ROI in a different spatial frame." (
        not rois.IsEmpty && (rois |> List.forall (fun roi ->
            text roi DicomTag.ReferencedFrameOfReferenceUID = first.FrameUid)))
    let frames = items dataset DicomTag.ReferencedFrameOfReferenceSequence
    do! Result.requireTrue "RTSTRUCT must reference exactly the selected spatial frame." (
        frames.Length = 1 && text frames.Head DicomTag.FrameOfReferenceUID = first.FrameUid)
    let series =
        frames
        |> List.collect (fun frame -> items frame DicomTag.RTReferencedStudySequence)
        |> List.collect (fun study -> items study DicomTag.RTReferencedSeriesSequence)
    do! Result.requireTrue "RTSTRUCT must reference exactly one selected CT series." (
        series.Length = 1 && text series.Head DicomTag.SeriesInstanceUID = first.SeriesUid)
    let imageReferences =
        descendants dataset
        |> Seq.filter (fun child ->
            child.Contains DicomTag.ReferencedSOPClassUID
            && text child DicomTag.ReferencedSOPClassUID = "1.2.840.10008.5.1.4.1.1.2")
    do! Result.requireTrue "RTSTRUCT references a CT image absent from the selected export." (
        imageReferences |> Seq.forall (fun child ->
            child.Contains DicomTag.ReferencedSOPInstanceUID
            && instances.Contains(text child DicomTag.ReferencedSOPInstanceUID)))
    return ()
}

/// Updates references to the original CT while retaining the same patient coordinate system.
let updateStructureSet (ct: CtSeries) seriesUid (instanceUids: Map<string,string>) (dataset: DicomDataset) =
    let first = ct.Slices[0]
    for child in descendants dataset |> Seq.toArray do
        if child.Contains DicomTag.SeriesInstanceUID && text child DicomTag.SeriesInstanceUID = first.SeriesUid then
            put child DicomTag.SeriesInstanceUID seriesUid
        if child.Contains DicomTag.ReferencedSOPInstanceUID then
            match instanceUids |> Map.tryFind (text child DicomTag.ReferencedSOPInstanceUID) with
            | Some uid -> put child DicomTag.ReferencedSOPInstanceUID uid
            | None -> ()
    put dataset DicomTag.SeriesInstanceUID (newUid ())
    put dataset DicomTag.SOPInstanceUID (newUid ())

/// Reads native uncompressed 16-bit CT encoding without changing the original rescale.
let readEncoding (dataset: DicomDataset) = result {
    let syntax = dataset.InternalTransferSyntax
    do! Result.requireTrue "Only native little-endian CT pixel data is supported." (
        BitConverter.IsLittleEndian &&
        (syntax = DicomTransferSyntax.ExplicitVRLittleEndian || syntax = DicomTransferSyntax.ImplicitVRLittleEndian))
    let pixels = DicomPixelData.Create(dataset)
    let representation = dataset.GetSingleValue<uint16>(DicomTag.PixelRepresentation)
    let bits = int pixels.BitsStored
    do! Result.requireTrue "Unsupported CT pixel representation." (
        pixels.BitsAllocated = 16us && bits >= 2 && bits <= 16 && int pixels.HighBit = bits-1
        && pixels.SamplesPerPixel = 1us && pixels.NumberOfFrames = 1
        && (representation = 0us || representation = 1us)
        && text dataset DicomTag.PhotometricInterpretation = "MONOCHROME2")
    if dataset.Contains DicomTag.RescaleType then
        do! Result.requireTrue "CT rescale type is not HU." (text dataset DicomTag.RescaleType = "HU")
    let encoding = {
        BitsStored = bits; Signed = representation = 1us
        Slope = dataset.GetSingleValue<float>(DicomTag.RescaleSlope)
        Intercept = dataset.GetSingleValue<float>(DicomTag.RescaleIntercept)
    }
    let! _ = storedValue encoding (-1000.)
    return encoding, pixels.GetFrame(0).Data
}

/// Reads an optional stored-value pixel padding range before replacing the outside body.
let readPadding (dataset: DicomDataset) =
    if not (dataset.Contains DicomTag.PixelPaddingValue) then None
    else
        let a = dataset.GetSingleValue<int>(DicomTag.PixelPaddingValue)
        let b =
            if dataset.Contains DicomTag.PixelPaddingRangeLimit then
                dataset.GetSingleValue<int>(DicomTag.PixelPaddingRangeLimit)
            else a
        Some (a,b)

/// Builds a mask on the original CT grid; planes beyond the retained body are entirely air.
let bodyMask (ct: CtSeries) (body: Contours) index = result {
    let plane = ct.Slices[index].Plane
    match body.Planes |> Map.tryFind index with
    | None -> return Array.zeroCreate<bool> (plane.Rows * plane.Columns)
    | Some polygons ->
        let! mask = rasterize plane body.Composition polygons
        do! Result.requireTrue "A contoured BodyTrunc plane has no included CT voxel centres." (Array.exists id mask)
        return mask
}

/// Creates one derived CT image, keeping its spatial grid and writing provenance to the original instance.
let writeSlice (ct: CtSeries) (body: Contours) preparation seriesUid (instanceUids: Map<string,string>) (folder: string) index = result {
    let slice = ct.Slices[index]
    let dataset = (DicomFile.Open slice.FilePath).Dataset
    let! encoding,original = readEncoding dataset
    let! mask = bodyMask ct body index
    do! checkPadding encoding (readPadding dataset) mask original
    let! frame = maskFrame encoding preparation mask original
    let uid = instanceUids[slice.InstanceUid]
    let source = DicomDataset()
    put source DicomTag.ReferencedSOPClassUID "1.2.840.10008.5.1.4.1.1.2"
    put source DicomTag.ReferencedSOPInstanceUID slice.InstanceUid
    dataset.AddOrUpdate(DicomSequence(DicomTag.SourceImageSequence, source)) |> ignore
    put dataset DicomTag.SeriesInstanceUID seriesUid
    put dataset DicomTag.SOPInstanceUID uid
    let imageType =
        if dataset.Contains DicomTag.ImageType then dataset.GetValues<string>(DicomTag.ImageType)
        else [||]
    let remaining = if imageType.Length >= 3 then imageType[2..] else [|"AXIAL"|]
    dataset.AddOrUpdate<string>(DicomTag.ImageType, Array.append [|"DERIVED";"SECONDARY"|] remaining) |> ignore
    let description =
        match preparation with
        | PreserveInsideBody -> "Research CT: original HU inside body; -1000 HU outside"
        | ReplaceInsideWithZeroHu -> "Research CT: 0 HU inside body; -1000 HU outside"
    put dataset DicomTag.SeriesDescription description
    put dataset DicomTag.DerivationDescription description
    dataset.Remove(DicomTag.PixelPaddingValue, DicomTag.PixelPaddingRangeLimit,
                   DicomTag.SmallestImagePixelValue, DicomTag.LargestImagePixelValue) |> ignore
    let pixels = DicomPixelData.Create(dataset, true)
    pixels.AddFrame(MemoryByteBuffer(frame.Bytes))
    // Conventional single-frame CT does not need NumberOfFrames.
    dataset.Remove(DicomTag.NumberOfFrames) |> ignore
    let path = Path.Combine(folder, sprintf "CT-%06d.dcm" (index+1))
    save dataset path
    let verified = (DicomFile.Open path).Dataset
    let! writtenEncoding,written = readEncoding verified
    let! verifiedPlane,verifiedZ = readPlane verified
    do! Result.requireTrue "Derived CT failed post-write pixel or geometry verification." (
        writtenEncoding = encoding && written = frame.Bytes
        && verifiedPlane = slice.Plane && verifiedZ = slice.Zmm
        && text verified DicomTag.FrameOfReferenceUID = slice.FrameUid
        && text verified DicomTag.SeriesInstanceUID = seriesUid
        && text verified DicomTag.SOPInstanceUID = uid)
    return {| Slice = index+1; Zmm = slice.Zmm; InsideVoxels = frame.InsideCount; OutsideVoxels = frame.OutsideCount |}
}

/// Prepares an immutable derived DICOM package and validates its RTSTRUCT against the new CT identities.
let prepare (ctFolder: string) (structurePath: string) bodyName preparation (output: string) = result {
    let outputPath = Path.GetFullPath output
    do! Result.requireTrue "Choose a new output directory." (
        not (Directory.Exists outputPath) && not (File.Exists outputPath))
    let parent = Path.GetDirectoryName outputPath
    do! Result.requireTrue "Output parent directory must already exist." (Directory.Exists parent)
    let! ct = readCtSeries ctFolder
    let structures = (DicomFile.Open structurePath).Dataset
    do! validateStructureSet ct structures
    let! body = readRoi ct structures bodyName
    let indices = body.Planes |> Map.toList |> List.map fst
    let firstIndex, lastIndex = List.min indices, List.max indices
    do! Result.requireTrue "BodyTrunc has missing internal contour planes; interpolate or verify in Eclipse before masking." (
        [firstIndex..lastIndex] = indices)
    let seriesUid = newUid ()
    let instanceUids = ct.Slices |> Array.map (fun slice -> slice.InstanceUid, newUid ()) |> Map.ofArray
    let temporary = Path.Combine(parent, "." + Guid.NewGuid().ToString("N") + ".tmp")
    try
        Directory.CreateDirectory temporary |> ignore
        let dicomFolder = Path.Combine(temporary, "dicom")
        Directory.CreateDirectory dicomFolder |> ignore
        let! slices =
            [0..ct.Slices.Length-1]
            |> List.traverseResultM (writeSlice ct body preparation seriesUid instanceUids dicomFolder)
        let! derived =
            Directory.GetFiles dicomFolder |> Array.toList |> List.traverseResultM readCtSlice
        let newCt = { ct with Slices = derived |> List.sortBy _.Zmm |> List.toArray }
        updateStructureSet ct seriesUid instanceUids structures
        let rsPath = Path.Combine(dicomFolder, "RS-derived.dcm")
        save structures rsPath
        let verifiedStructure = (DicomFile.Open rsPath).Dataset
        do! validateStructureSet newCt verifiedStructure
        let! verifiedBody = readRoi newCt verifiedStructure bodyName
        do! Result.requireTrue "Derived RTSTRUCT changed the selected body contours." (verifiedBody = body)
        let retained = slices |> List.sumBy (fun slice -> int64 slice.InsideVoxels)
        let outside = slices |> List.sumBy (fun slice -> int64 slice.OutsideVoxels)
        let manifest = {|
            Schema = "tsebt-derived-ct/1"
            BodyRoi = bodyName
            Preparation = string preparation
            OutsideHu = -1000
            OriginalSeriesUid = ct.Slices[0].SeriesUid
            DerivedSeriesUid = seriesUid
            FrameOfReferenceUid = ct.Slices[0].FrameUid
            CtSpacingMm = ct.SpacingMm
            InsideVoxels = retained
            OutsideVoxels = outside
            InsideVolumeCm3 = float retained * ct.Slices[0].Plane.Dxmm * ct.Slices[0].Plane.Dymm * ct.SpacingMm / 1000.
            CtInstances = instanceUids |> Map.toArray |> Array.map (fun (original,derived) -> {| Original = original; Derived = derived |})
            Slices = List.toArray slices
        |}
        File.WriteAllText(Path.Combine(temporary,"manifest.json"), JsonSerializer.Serialize(manifest, JsonSerializerOptions(WriteIndented = true)))
        Directory.Move(temporary, outputPath)
        return retained, outside
    finally
        if Directory.Exists temporary then Directory.Delete(temporary,true)
}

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
