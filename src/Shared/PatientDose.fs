namespace Shared

/// Represents a prepared, coordinate-matched skin dose sample file.
type PatientDoseFile = { Id: string; Name: string }

/// Represents an analysis request for a selected structure at a fixed angular resolution.
type PatientDoseRequest = { FileId: string; StepDegrees: int }

/// Represents volume-weighted dose statistics in Gy and cubic millimetres.
type PatientDoseStatistics = {
    Count: int
    VolumeMm3: float
    MeanGy: float
    StdDevGy: float
    MinimumGy: float
    P05Gy: float
    P25Gy: float
    MedianGy: float
    P75Gy: float
    P95Gy: float
    MaximumGy: float
}

/// Represents a longitudinal angular strip, including an explicit empty strip.
type PatientDoseStrip = { AngleDegrees: int; Statistics: PatientDoseStatistics option }

/// Represents the whole structure and its non-overlapping angular partition.
type PatientDoseResult = {
    FileId: string
    StepDegrees: int
    Whole: PatientDoseStatistics
    Strips: PatientDoseStrip list
}
