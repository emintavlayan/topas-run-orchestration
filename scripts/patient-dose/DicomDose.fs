module DicomDose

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

