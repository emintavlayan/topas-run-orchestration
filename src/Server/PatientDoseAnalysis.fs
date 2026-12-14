module PatientDoseAnalysis

open System
open System.Collections.Generic
open Shared
open FsToolkit.ErrorHandling

/// Represents one volume sample in DICOM LPS coordinates and its anatomical slice centre.
[<Struct>]
type SkinDoseSample = {
    Xmm: float
    Ymm: float
    Zmm: float
    CentreXmm: float
    CentreYmm: float
    VolumeMm3: float
    DoseGy: float
}

/// Checks that the sample has finite coordinates, positive represented volume and nonnegative dose.
let validSample (sample: SkinDoseSample) =
    ([|sample.Xmm; sample.Ymm; sample.Zmm; sample.CentreXmm; sample.CentreYmm; sample.VolumeMm3; sample.DoseGy|]
     |> Array.forall Double.IsFinite)
    && sample.VolumeMm3 > 0.
    && sample.DoseGy >= 0.
    && Double.IsFinite (sample.Xmm - sample.CentreXmm)
    && Double.IsFinite (sample.Ymm - sample.CentreYmm)
    && (sample.Xmm <> sample.CentreXmm || sample.Ymm <> sample.CentreYmm)

/// Returns the LPS anatomical angle: anterior 0, left 90, posterior 180, right 270 degrees.
let angleDegrees (sample: SkinDoseSample) =
    let degrees = atan2 (sample.Xmm - sample.CentreXmm) (sample.CentreYmm - sample.Ymm) * 180. / Math.PI
    (degrees + 360.) % 360.

/// Assigns the angle to a strip centred at a multiple of the requested step, wrapping across anterior.
let stripIndex step angle =
    int (floor ((angle + float step / 2.) / float step)) % (360 / step)

/// Computes empirical volume-weighted percentiles using the inverse cumulative volume distribution.
let private percentile (sorted: SkinDoseSample array) total fraction =
    let target = total * fraction
    let mutable index = 0
    let mutable cumulative = sorted[0].VolumeMm3
    while index < sorted.Length - 1 && cumulative < target do
        index <- index + 1
        cumulative <- cumulative + sorted[index].VolumeMm3
    sorted[index].DoseGy

/// Computes the whole or strip dose distribution without treating unequal voxel volumes equally.
let private statistics (samples: SkinDoseSample array) : Result<PatientDoseStatistics option, string> =
    if samples.Length = 0 then Ok None
    else result {
        let volume = samples |> Array.sumBy _.VolumeMm3
        do! Result.requireTrue "Invalid total sample volume." (Double.IsFinite volume && volume > 0.)
        let mean = samples |> Array.sumBy (fun sample -> sample.DoseGy * (sample.VolumeMm3 / volume))
        let variance = samples |> Array.sumBy (fun sample ->
            let difference = sample.DoseGy - mean
            difference * difference * (sample.VolumeMm3 / volume))
        do! Result.requireTrue "Dose statistics overflowed." (Double.IsFinite mean && Double.IsFinite variance)
        let sorted = Array.sortBy _.DoseGy samples
        let quantile = percentile sorted volume
        return Some {
            Count = samples.Length
            VolumeMm3 = volume
            MeanGy = mean
            StdDevGy = sqrt variance
            MinimumGy = sorted[0].DoseGy
            P05Gy = quantile 0.05
            P25Gy = quantile 0.25
            MedianGy = quantile 0.50
            P75Gy = quantile 0.75
            P95Gy = quantile 0.95
            MaximumGy = sorted[sorted.Length - 1].DoseGy
        }
    }

/// Rejects duplicate sample coordinates and inconsistent anatomical centres within a slice.
let private validateSamples (samples: SkinDoseSample array) =
    let coordinates = HashSet<struct (float * float * float)>()
    let centres = Dictionary<float, float * float>()
    let mutable error = None
    let mutable index = 0
    while index < samples.Length && Option.isNone error do
        let sample = samples[index]
        if not (validSample sample) then
            error <- Some $"Invalid skin dose sample {index + 1}."
        elif not (coordinates.Add(struct (sample.Xmm, sample.Ymm, sample.Zmm))) then
            error <- Some $"Duplicate sample coordinates at sample {index + 1}."
        else
            match centres.TryGetValue sample.Zmm with
            | true, (x, y) ->
                if abs (x - sample.CentreXmm) > 0.000001 || abs (y - sample.CentreYmm) > 0.000001 then
                    error <- Some $"Inconsistent anatomical centre at z = {sample.Zmm} mm."
            | false, _ -> centres.Add(sample.Zmm, (sample.CentreXmm, sample.CentreYmm))
        index <- index + 1
    match error with
    | Some message -> Error message
    | None -> Ok ()

/// Partitions one selected skin layer and computes an independent whole-structure reference.
let analyse fileId step (samples: SkinDoseSample array) : Result<PatientDoseResult, string> = result {
    do! Result.requireTrue "Angular step must be 5 or 10 degrees." (step = 5 || step = 10)
    do! Result.requireTrue "No skin dose samples were provided." (samples.Length > 0)
    do! validateSamples samples
    let! whole = statistics samples |> Result.bind (Result.requireSome "No skin dose samples.")
    let grouped =
        samples
        |> Array.groupBy (angleDegrees >> stripIndex step)
        |> Map.ofArray
    let! strips =
        [0 .. 360 / step - 1]
        |> List.traverseResultM (fun index -> result {
            let! summary = grouped |> Map.tryFind index |> Option.defaultValue [||] |> statistics
            return { AngleDegrees = index * step; Statistics = summary }
        })
    return { FileId = fileId; StepDegrees = step; Whole = whole; Strips = strips }
}
