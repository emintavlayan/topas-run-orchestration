module VolumeDose

open System
open FsToolkit.ErrorHandling

/// Represents a physical dose sample and its represented tissue volume.
type Sample = { DoseGy: float; VolumeMm3: float }

/// Represents dose-volume statistics independent of angular segmentation.
type Summary = {
    VolumeCm3: float
    MeanGy: float
    MinimumGy: float
    MaximumGy: float
    D98Gy: float
    D95Gy: float
    D50Gy: float
    D2Gy: float
}

/// Checks a finite, nonnegative dose and finite positive volume.
let private valid (sample: Sample) =
    Double.IsFinite sample.DoseGy && sample.DoseGy >= 0.
    && Double.IsFinite sample.VolumeMm3 && sample.VolumeMm3 > 0.

/// Represents the dose received by at least the requested percentage of volume.
let private doseAtVolume (descending: Sample array) total percent =
    let target = total * percent / 100.
    let mutable i = 0
    let mutable sum = descending[0].VolumeMm3
    while i < descending.Length - 1 && sum < target do
        i <- i + 1
        sum <- sum + descending[i].VolumeMm3
    descending[i].DoseGy

/// Computes exact empirical volume-weighted dose-volume metrics.
let summarize (samples: Sample array) : Result<Summary,string> = result {
    do! Result.requireTrue "No structure dose samples." (samples.Length > 0)
    do! Result.requireTrue "Invalid dose or volume sample." (Array.forall valid samples)
    let total = samples |> Array.sumBy _.VolumeMm3
    do! Result.requireTrue "Invalid total volume." (Double.IsFinite total && total > 0.)
    let mean = samples |> Array.sumBy (fun s -> s.DoseGy * (s.VolumeMm3 / total))
    do! Result.requireTrue "Invalid mean dose." (Double.IsFinite mean)
    let sorted = samples |> Array.sortByDescending _.DoseGy
    let dose = doseAtVolume sorted total
    return {
        VolumeCm3 = total / 1000.
        MeanGy = mean
        MinimumGy = sorted[sorted.Length-1].DoseGy
        MaximumGy = sorted[0].DoseGy
        D98Gy = dose 98.
        D95Gy = dose 95.
        D50Gy = dose 50.
        D2Gy = dose 2.
    }
}

/// Calculates the volume percentage receiving at least the stated dose threshold.
let volumeAtDose (thresholdGy: float) (samples: Sample array) = result {
    do! Result.requireTrue "Invalid dose threshold." (Double.IsFinite thresholdGy && thresholdGy >= 0.)
    do! Result.requireTrue "Invalid or empty samples." (samples.Length > 0 && Array.forall valid samples)
    let total = samples |> Array.sumBy _.VolumeMm3
    do! Result.requireTrue "Invalid total volume." (Double.IsFinite total && total > 0.)
    let included = samples |> Array.sumBy (fun s -> if s.DoseGy >= thresholdGy then s.VolumeMm3 else 0.)
    return 100. * (included / total)
}
