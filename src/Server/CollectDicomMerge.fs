module CollectDicomMerge

open System
open System.IO
open System.Globalization
open FellowOakDicom
open FellowOakDicom.Imaging
open FellowOakDicom.IO.Buffer
open FsToolkit.ErrorHandling

/// Represents the patient-coordinate grid on which physical dose is scored.
type DoseGrid = {
    PatientId: string
    StudyUid: string
    FrameUid: string
    Rows: int
    Columns: int
    Frames: int
    Position: float array
    Orientation: float array
    Spacing: float array
    FrameOffsets: float array
}

/// Represents a decoded RTDOSE with its original dataset and voxel values in Gy.
type DoseVolume = { Dataset: DicomDataset; Grid: DoseGrid; ValuesGy: float array }

/// Checks the supported unsigned, uncompressed physical dose format and reads spatial geometry.
let private readGrid (dataset: DicomDataset) : DoseGrid =
    let require condition message = if not condition then invalidOp message
    let text tag = dataset.GetSingleValue<string>(tag)
    let values tag count =
        let items = dataset.GetValues<float>(tag)
        require (items.Length = count && Array.forall Double.IsFinite items) $"Invalid grid tag: {tag}"
        items
    let pixels = DicomPixelData.Create(dataset)
    let syntax = dataset.InternalTransferSyntax
    require (syntax = DicomTransferSyntax.ExplicitVRLittleEndian || syntax = DicomTransferSyntax.ImplicitVRLittleEndian)
        "Only uncompressed little-endian RTDOSE is supported."
    require (text DicomTag.SOPClassUID = DicomUID.RTDoseStorage.UID && text DicomTag.Modality = "RTDOSE") "Not RTDOSE."
    require (text DicomTag.DoseUnits = "GY" && text DicomTag.DoseType = "PHYSICAL") "Expected physical dose in Gy."
    require ((pixels.BitsAllocated = 16us || pixels.BitsAllocated = 32us)
             && pixels.BitsStored = pixels.BitsAllocated && pixels.HighBit = pixels.BitsAllocated - 1us
             && pixels.PixelRepresentation = PixelRepresentation.Unsigned && pixels.SamplesPerPixel = 1us
             && text DicomTag.PhotometricInterpretation = "MONOCHROME2") "Unsupported RTDOSE pixel encoding."
    let scale = dataset.GetSingleValue<float>(DicomTag.DoseGridScaling)
    require (Double.IsFinite scale && scale > 0.0) "Invalid DoseGridScaling."
    let rows = int pixels.Height
    let columns = int pixels.Width
    let frames = pixels.NumberOfFrames
    require (rows > 0 && columns > 0 && frames > 0 && int64 rows * int64 columns * int64 frames <= int64 Int32.MaxValue / 4L)
        "Invalid or unsupported dose grid dimensions."
    let spacing = values DicomTag.PixelSpacing 2
    require (Array.forall (fun n -> n > 0.0) spacing) "Invalid pixel spacing."
    let frameUid = text DicomTag.FrameOfReferenceUID
    let studyUid = text DicomTag.StudyInstanceUID
    require (not (String.IsNullOrWhiteSpace frameUid) && not (String.IsNullOrWhiteSpace studyUid)) "Missing coordinate identity."
    let offsets = values DicomTag.GridFrameOffsetVector frames
    let position = values DicomTag.ImagePositionPatient 3
    let orientation = values DicomTag.ImageOrientationPatient 6
    let monotonic = offsets |> Array.pairwise
    require (Array.forall (fun (a,b) -> b > a) monotonic || Array.forall (fun (a,b) -> b < a) monotonic) "Invalid frame offsets."
    {
        PatientId = dataset.GetSingleValueOrDefault<string>(DicomTag.PatientID, "")
        StudyUid = studyUid
        FrameUid = frameUid
        Rows = rows
        Columns = columns
        Frames = frames
        Position = position
        Orientation = orientation
        Spacing = spacing
        FrameOffsets = offsets
    }

/// Checks RTDOSE header compatibility during preflight without decoding the full array.
let validateFile (path: string) : Result<unit, string> =
    try
        DicomFile.Open(path).Dataset |> readGrid |> ignore
        Ok()
    with ex -> Error ex.Message

/// Reads one RTDOSE volume applying its own DoseGridScaling to every pixel.
let readDose (path: string) : Result<DoseVolume, string> =
    try
        let dataset = DicomFile.Open(path, FileReadOption.ReadAll).Dataset
        let grid = readGrid dataset
        let pixelData = DicomPixelData.Create(dataset)
        let scale = dataset.GetSingleValue<float>(DicomTag.DoseGridScaling)
        let frameSize = grid.Rows * grid.Columns
        let dose = Array.zeroCreate<float> (frameSize * grid.Frames)
        let bytesPerPixel = int pixelData.BitsAllocated / 8
        if not BitConverter.IsLittleEndian then invalidOp "A little-endian host is required."
        for frame in 0 .. grid.Frames - 1 do
            let bytes = pixelData.GetFrame(frame).Data
            if bytes.Length <> frameSize * bytesPerPixel then invalidOp "Truncated RTDOSE pixel frame."
            for i in 0 .. frameSize - 1 do
                let stored =
                    if bytesPerPixel = 2 then float (BitConverter.ToUInt16(bytes, i * 2))
                    else float (BitConverter.ToUInt32(bytes, i * 4))
                let value = stored * scale
                if not (Double.IsFinite value) then invalidOp "Non-finite decoded dose."
                dose[frame * frameSize + i] <- value
        Ok { Dataset = dataset; Grid = grid; ValuesGy = dose }
    with ex -> Error $"Failed reading RTDOSE '{path}': {ex.Message}"

/// Checks that two grids represent exactly the same ordered patient voxels within numerical tolerance.
let compatible (a: DoseGrid) (b: DoseGrid) =
    let equalCoordinates (x: float array) (y: float array) =
        x.Length = y.Length && Array.forall2 (fun p q -> abs (p-q) <= 1e-6) x y
    a.PatientId = b.PatientId && a.StudyUid = b.StudyUid && a.FrameUid = b.FrameUid
    && a.Rows = b.Rows && a.Columns = b.Columns && a.Frames = b.Frames
    && equalCoordinates a.Position b.Position && equalCoordinates a.Orientation b.Orientation
    && equalCoordinates a.Spacing b.Spacing && equalCoordinates a.FrameOffsets b.FrameOffsets

/// Sums aligned Gy arrays without mutating either input.
let sumDose (first: DoseVolume) (second: DoseVolume) : Result<DoseVolume, string> =
    if not (compatible first.Grid second.Grid) || first.ValuesGy.Length <> second.ValuesGy.Length then
        Error "RTDOSE grids or patient coordinate identities differ; no resampling is performed."
    else
        let values = Array.map2 (+) first.ValuesGy second.ValuesGy
        if Array.exists (Double.IsFinite >> not) values then Error "Non-finite summed dose."
        else Ok { first with ValuesGy = values }

/// Writes a fresh unsigned 32-bit research RTDOSE and verifies its quantization bound.
let writeDose (path: string) (volume: DoseVolume) : Result<unit, string> =
    try
        if File.Exists path then invalidOp $"Output already exists: {path}"
        if volume.ValuesGy.Length <> volume.Grid.Rows * volume.Grid.Columns * volume.Grid.Frames
           || Array.exists (fun d -> not (Double.IsFinite d) || d < 0.0) volume.ValuesGy then
            invalidOp "Invalid dose array."
        let maximum = Array.max volume.ValuesGy
        let requestedScale = if maximum = 0.0 then 1.0 else maximum / (float UInt32.MaxValue - 1024.0)
        let scaleText = requestedScale.ToString("0.000000000E+00", CultureInfo.InvariantCulture)
        let scale = Double.Parse(scaleText, CultureInfo.InvariantCulture)
        if scaleText.Length > 16 || not (Double.IsFinite scale) || scale <= 0.0 then invalidOp "Cannot represent DoseGridScaling."
        let dataset = DicomDataset(volume.Dataset :> seq<DicomItem>)
        dataset.AddOrUpdate<string>(DicomTag.DoseGridScaling, scaleText) |> ignore
        dataset.AddOrUpdate<ushort>(DicomTag.BitsAllocated, 32us) |> ignore
        dataset.AddOrUpdate<ushort>(DicomTag.BitsStored, 32us) |> ignore
        dataset.AddOrUpdate<ushort>(DicomTag.HighBit, 31us) |> ignore
        dataset.AddOrUpdate<string>(DicomTag.SOPInstanceUID, DicomUIDGenerator.GenerateDerivedFromUUID().UID) |> ignore
        dataset.AddOrUpdate<string>(DicomTag.SeriesInstanceUID, DicomUIDGenerator.GenerateDerivedFromUUID().UID) |> ignore
        dataset.AddOrUpdate<string>(DicomTag.DoseSummationType, "UNREF_PLAN") |> ignore
        dataset.AddOrUpdate<string>(DicomTag.SeriesDescription, "TOPAS accumulated research dose") |> ignore
        dataset.AddOrUpdate<string>(DicomTag.DoseComment, "Uncalibrated Monte Carlo sum in Gy") |> ignore
        for tag in [ DicomTag.SmallestImagePixelValue; DicomTag.LargestImagePixelValue; DicomTag.DVHSequence; DicomTag.ReferencedRTPlanSequence ] do
            dataset.Remove(tag) |> ignore
        let pixelData = DicomPixelData.Create(dataset, true)
        let frameSize = volume.Grid.Rows * volume.Grid.Columns
        for frame in 0 .. volume.Grid.Frames - 1 do
            let stored = Array.zeroCreate<uint32> frameSize
            for i in 0 .. frameSize - 1 do
                let value = Math.Round(volume.ValuesGy[frame * frameSize + i] / scale)
                if value < 0.0 || value > float UInt32.MaxValue then invalidOp "Dose encoding overflow."
                stored[i] <- uint32 value
            let bytes = Array.zeroCreate<byte> (frameSize * 4)
            System.Buffer.BlockCopy(stored, 0, bytes, 0, bytes.Length)
            pixelData.AddFrame(MemoryByteBuffer(bytes))
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath path)) |> ignore
        let temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp"
        try
            DicomFile(dataset).Save(temporary)
            match readDose temporary with
            | Error message -> Error message
            | Ok decoded ->
                let tolerance = scale * 0.500001 + maximum * 1e-14
                if not (compatible volume.Grid decoded.Grid)
                   || decoded.ValuesGy.Length <> volume.ValuesGy.Length
                   || Array.exists2 (fun a b -> abs (a-b) > tolerance) volume.ValuesGy decoded.ValuesGy then
                    Error "Saved RTDOSE differs from the accumulated grid."
                else
                    File.Move(temporary, path)
                    Ok()
        finally
            if File.Exists temporary then File.Delete temporary
    with ex -> Error $"Failed writing RTDOSE '{path}': {ex.Message}"

/// Sums a non-empty list of raw RTDOSEs, reading one source at a time.
let sumFiles (paths: string list) : Result<DoseVolume, string> =
    match paths with
    | [] -> Error "No RTDOSE input files."
    | first :: rest ->
        let rec loop accumulated remaining =
            result {
                match remaining with
                | [] -> return accumulated
                | path :: tail ->
                    let! next = readDose path
                    let! sum = sumDose accumulated next |> Result.mapError (fun e -> $"{path}: {e}")
                    return! loop sum tail
            }
        result {
            let! initial = readDose first
            return! loop initial rest
        }
