module RawDose

open System
open System.Globalization
open System.IO
open FellowOakDicom
open FellowOakDicom.Imaging
open FellowOakDicom.IO.Buffer
open FsToolkit.ErrorHandling

/// Represents a native axial dose grid in DICOM LPS millimetres, in stored frame order.
type Grid = {
    Rows: int
    Columns: int
    Origin: float array
    Spacing: float array
    Orientation: float array
    FramePositions: float array
    FrameUid: string
}

/// Represents a TOPAS raw history sum, not a prescribed or calibrated treatment dose.
type Volume = {
    Grid: Grid
    PatientId: string
    StudyUid: string
    InstanceUid: string
    ValuesGy: float array
}

/// Reads a required DICOM string.
let private text (dataset: DicomDataset) tag = dataset.GetSingleValue<string>(tag)

/// Reads an optional DICOM string without supplying a clinical interpretation.
let private optionalText (dataset: DicomDataset) tag =
    if dataset.Contains tag then Some (text dataset tag) else None

/// Reads physical coordinate values from a DICOM decimal string element.
let private numbers (dataset: DicomDataset) tag = dataset.GetValues<float>(tag)

/// Compares finite coordinate vectors with an explicit absolute tolerance.
let private close tolerance (a: float array) (b: float array) =
    a.Length = b.Length && Array.forall2 (fun x y -> Double.IsFinite x && Double.IsFinite y && abs(x-y) <= tolerance) a b

/// Checks whether two dose volumes can be added voxel by voxel without resampling.
let compatible (a: Volume) (b: Volume) =
    a.PatientId = b.PatientId && a.StudyUid = b.StudyUid
    && a.Grid.FrameUid = b.Grid.FrameUid
    && a.Grid.Rows = b.Grid.Rows && a.Grid.Columns = b.Grid.Columns
    && close 0.0001 a.Grid.Origin b.Grid.Origin
    && close 0.000001 a.Grid.Spacing b.Grid.Spacing
    && close 0.000001 a.Grid.Orientation b.Grid.Orientation
    && close 0.0001 a.Grid.FramePositions b.Grid.FramePositions
    && a.ValuesGy.Length = b.ValuesGy.Length

/// Reads an axial raw TOPAS dose grid; only canonical LPS and native unsigned pixels are supported.
let read (path: string) : Result<Volume,string> =
    try
        result {
            let file = DicomFile.Open(path,FileReadOption.ReadAll)
            do! Result.requireTrue "Incomplete DICOM file." (not file.IsPartial)
            let dataset = file.Dataset
            do! Result.requireTrue "Expected RT Dose Storage in Gy." (
                text dataset DicomTag.Modality = "RTDOSE"
                && text dataset DicomTag.SOPClassUID = "1.2.840.10008.5.1.4.1.1.481.2"
                && text dataset DicomTag.DoseUnits = "GY")
            // Native TOPAS 4.2.p1 can omit DoseType and DoseSummationType.
            // Callers must establish Quantity= DoseToMedium and Report=Sum from the generated input.
            do! Result.requireTrue "Only native raw TOPAS sums without plan references are accepted." (
                (optionalText dataset DicomTag.DoseType |> Option.forall ((=) "PHYSICAL"))
                && not (dataset.Contains DicomTag.DoseSummationType)
                && not (dataset.Contains DicomTag.ReferencedRTPlanSequence))
            let syntax = dataset.InternalTransferSyntax
            do! Result.requireTrue "Only native little-endian dose pixels are supported." (
                BitConverter.IsLittleEndian &&
                (syntax = DicomTransferSyntax.ImplicitVRLittleEndian || syntax = DicomTransferSyntax.ExplicitVRLittleEndian))
            let origin = numbers dataset DicomTag.ImagePositionPatient
            let orientation = numbers dataset DicomTag.ImageOrientationPatient
            let spacing = numbers dataset DicomTag.PixelSpacing
            do! Result.requireTrue "Invalid origin, spacing or unsupported noncanonical orientation." (
                origin.Length = 3 && Array.forall Double.IsFinite origin
                && spacing.Length = 2 && Array.forall (fun x -> Double.IsFinite x && x > 0.) spacing
                && close 0.000001 orientation [|1.;0.;0.;0.;1.;0.|])
            let pixels = DicomPixelData.Create(dataset)
            let rows = int pixels.Height
            let columns = int pixels.Width
            let frames = pixels.NumberOfFrames
            let bits = int pixels.BitsAllocated
            let total = int64 rows * int64 columns * int64 frames
            do! Result.requireTrue "Unsupported dose pixel representation or grid size (maximum 100 million samples)." (
                rows > 0 && rows <= 4096 && columns > 0 && columns <= 4096
                && frames > 0 && total <= 100000000L
                && (bits = 16 || bits = 32) && int pixels.BitsStored = bits && int pixels.HighBit = bits-1
                && pixels.SamplesPerPixel = 1us
                && text dataset DicomTag.PhotometricInterpretation = "MONOCHROME2"
                && dataset.GetSingleValue<uint16>(DicomTag.PixelRepresentation) = 0us)
            let offsets =
                if frames = 1 && not (dataset.Contains DicomTag.GridFrameOffsetVector) then [|0.|]
                else numbers dataset DicomTag.GridFrameOffsetVector
            do! Result.requireTrue "Invalid dose frame offsets." (
                offsets.Length = frames && Array.forall Double.IsFinite offsets)
            let! z =
                if abs offsets[0] <= 0.000001 then Ok (offsets |> Array.map ((+) origin[2]))
                elif abs(offsets[0]-origin[2]) <= 0.000001 then Ok offsets
                else Error "Unsupported GridFrameOffsetVector convention."
            let pairs = Array.pairwise z
            do! Result.requireTrue "Dose frame positions must be finite and strictly monotonic." (
                Array.forall Double.IsFinite z
                && (Array.forall (fun (a,b) -> a < b) pairs || Array.forall (fun (a,b) -> a > b) pairs))
            let pixelElement = dataset.GetDicomItem<DicomElement>(DicomTag.PixelData)
            do! Result.requireTrue "Pixel Data length differs from the declared dose dimensions." (
                int64 pixelElement.Buffer.Size = total*int64(bits/8))
            let scale = dataset.GetSingleValue<float>(DicomTag.DoseGridScaling)
            do! Result.requireTrue "DoseGridScaling must be finite and positive." (Double.IsFinite scale && scale > 0.)
            let patient = text dataset DicomTag.PatientID
            let study = text dataset DicomTag.StudyInstanceUID
            let frame = text dataset DicomTag.FrameOfReferenceUID
            let instance = text dataset DicomTag.SOPInstanceUID
            do! Result.requireTrue "Dose patient, study, frame and instance identities must be present." (
                [patient;study;frame;instance] |> List.forall (String.IsNullOrWhiteSpace >> not))
            let values = Array.zeroCreate<float> (int total)
            let count = rows*columns
            for f in 0..frames-1 do
                let bytes = pixels.GetFrame(f).Data
                // Each supported pixel word is even-sized; no frame padding is needed.
                do! Result.requireTrue "Dose frame length does not match the grid." (bytes.Length = count*(bits/8))
                for i in 0..count-1 do
                    let word =
                        if bits = 16 then float(BitConverter.ToUInt16(bytes,i*2))
                        else float(BitConverter.ToUInt32(bytes,i*4))
                    values[f*count+i] <- word*scale
            do! Result.requireTrue "Decoded dose must be finite and nonnegative." (
                values |> Array.forall (fun x -> Double.IsFinite x && x >= 0.))
            return {
                Grid = { Rows=rows; Columns=columns; Origin=origin; Spacing=spacing; Orientation=orientation
                         FramePositions=z; FrameUid=frame }
                PatientId=patient; StudyUid=study; InstanceUid=instance; ValuesGy=values
            }
        }
    with ex -> Error (Path.GetFileName(path) + ": " + ex.Message)

/// Sums distinct raw dose files in deterministic order, retaining at most two decoded input arrays and an accumulator.
let merge (paths: string list) : Result<Volume,string> = result {
    do! Result.requireTrue "At least one completed dose is required." (not paths.IsEmpty)
    let ordered = paths |> List.map Path.GetFullPath |> List.sort
    do! Result.requireTrue "Duplicate dose file path." (List.distinct ordered = ordered)
    let! first = read ordered.Head
    let values = Array.copy first.ValuesGy
    let mutable seen = Set.singleton first.InstanceUid
    for path in ordered.Tail do
        let! next = read path
        do! Result.requireTrue "Dose files have incompatible patient identity or grid geometry." (compatible first next)
        do! Result.requireTrue "Duplicate dose SOP Instance UID." (not (seen.Contains next.InstanceUid))
        seen <- seen.Add next.InstanceUid
        for i in 0..values.Length-1 do
            values[i] <- values[i] + next.ValuesGy[i]
        do! Result.requireTrue "Dose sum overflow." (values |> Array.forall Double.IsFinite)
    return { first with ValuesGy=values }
}

/// Calculates a bounded DICOM DS scaling string, reserving headroom for decimal rounding.
let encodingScale maximum : Result<string * float,string> =
    if not (Double.IsFinite maximum) || maximum < 0. then Error "Invalid maximum dose."
    elif maximum = 0. then Ok ("1",1.)
    else
        let scale = maximum / (float UInt32.MaxValue - 32.)
        let encoded = scale.ToString("0.000000000E+00",CultureInfo.InvariantCulture)
        let parsed = Double.Parse(encoded,CultureInfo.InvariantCulture)
        if encoded.Length > 16 || parsed <= 0. || not (Double.IsFinite parsed)
           || maximum / parsed > float UInt32.MaxValue then Error "Dose scaling cannot be represented safely."
        else Ok (encoded,parsed)

/// Writes a new native research intermediate, deliberately without a fabricated RTPLAN relationship.
let writeRaw (templatePath: string) (outputPath: string) (volume: Volume) : Result<unit,string> =
    try
        result {
            do! Result.requireTrue "Output already exists." (not (File.Exists outputPath))
            let! template = read templatePath
            do! Result.requireTrue "Template and dose geometry differ." (compatible template volume)
            do! Result.requireTrue "Invalid summed dose." (
                volume.ValuesGy.Length > 0 && (volume.ValuesGy |> Array.forall (fun v -> Double.IsFinite v && v >= 0.)))
            let! scaling,scale = encodingScale (Array.max volume.ValuesGy)
            let dataset = (DicomFile.Open templatePath).Dataset
            let instance = DicomUID.Generate().UID
            let series = DicomUID.Generate().UID
            dataset.AddOrUpdate<string>(DicomTag.SOPInstanceUID,instance) |> ignore
            dataset.AddOrUpdate<string>(DicomTag.SeriesInstanceUID,series) |> ignore
            dataset.AddOrUpdate<string>(DicomTag.DoseType,"PHYSICAL") |> ignore
            dataset.AddOrUpdate<string>(DicomTag.DoseGridScaling,scaling) |> ignore
            dataset.AddOrUpdate<string>(DicomTag.SeriesDescription,"TOPAS raw history sum - research only") |> ignore
            dataset.AddOrUpdate<string>(DicomTag.DoseComment,"Raw TOPAS sum; research only; not calibrated or plan dose.") |> ignore
            for tag in [DicomTag.PixelData; DicomTag.NumberOfFrames; DicomTag.WindowCenter; DicomTag.WindowWidth; DicomTag.RescaleType; DicomTag.RescaleSlope; DicomTag.RescaleIntercept] do
                dataset.Remove tag |> ignore
            dataset.AddOrUpdate<uint16>(DicomTag.BitsAllocated,32us) |> ignore
            dataset.AddOrUpdate<uint16>(DicomTag.BitsStored,32us) |> ignore
            dataset.AddOrUpdate<uint16>(DicomTag.HighBit,31us) |> ignore
            let pixels = DicomPixelData.Create(dataset,true)
            let count = volume.Grid.Rows * volume.Grid.Columns
            for f in 0..volume.Grid.FramePositions.Length-1 do
                let bytes = Array.zeroCreate<byte> (count*4)
                for i in 0..count-1 do
                    let word = uint32 (Math.Round(volume.ValuesGy[f*count+i]/scale,MidpointRounding.ToEven))
                    let offset = i*4
                    bytes[offset] <- byte (word &&& 255u)
                    bytes[offset+1] <- byte ((word >>> 8) &&& 255u)
                    bytes[offset+2] <- byte ((word >>> 16) &&& 255u)
                    bytes[offset+3] <- byte (word >>> 24)
                pixels.AddFrame(MemoryByteBuffer(bytes))
            DicomFile(dataset).Save outputPath
            let! reopened = read outputPath
            do! Result.requireTrue "Written dose identity or geometry failed round-trip validation." (
                reopened.InstanceUid = instance && compatible volume reopened)
            do! Result.requireTrue "Written dose differs beyond the expected quantisation error." (
                Array.forall2 (fun a b -> abs(a-b) <= scale*0.50001 + abs(a)*1e-14) volume.ValuesGy reopened.ValuesGy)
            return ()
        }
    with ex -> Error ("Failed writing raw dose: " + ex.Message)
