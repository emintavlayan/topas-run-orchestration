module PatientDoseOperation

open System
open System.IO
open System.Globalization
open Shared
open TsebtConfig
open PatientDoseAnalysis
open FsToolkit.ErrorHandling

/// Defines the first explicit, coordinate-matched sample interchange format.
let header = "x_mm,y_mm,z_mm,centre_x_mm,centre_y_mm,volume_mm3,dose_gy"

/// Resolves the local shared-filesystem catalogue without altering existing curve datasets.
let private root (settings: TsebtSettings) = Path.Combine(settings.AppRoot, "patient-dose")

/// Checks whether a directory or file is a symbolic link or reparse point.
let private linked (path: string) = File.GetAttributes(path).HasFlag FileAttributes.ReparsePoint

/// Lists only ordinary CSV files directly inside the patient dose catalogue.
let list (settings: TsebtSettings) : Result<PatientDoseFile list, string> =
    try
        let folder = root settings
        if not (Directory.Exists folder) then Ok []
        elif linked folder then Error "Linked patient dose directories are not supported."
        else
            Directory.EnumerateFiles(folder, "*.csv", SearchOption.TopDirectoryOnly)
            |> Seq.filter (fun path -> not (linked path))
            |> Seq.map (fun path -> { Id = Path.GetFileName path; Name = Path.GetFileNameWithoutExtension path })
            |> Seq.sortBy _.Name
            |> Seq.toList
            |> Ok
    with ex -> Error $"Cannot list patient dose files: {ex.Message}"

/// Parses seven invariant numeric columns without guessing units or replacing missing values.
let parseSample (line: string) : Result<SkinDoseSample, string> = result {
    let fields = line.Split(',')
    do! Result.requireTrue "Expected seven numeric columns." (fields.Length = 7)
    let! values =
        fields
        |> Array.toList
        |> List.traverseResultM (fun field ->
            match Double.TryParse(field, NumberStyles.Float, CultureInfo.InvariantCulture) with
            | true, value when Double.IsFinite value -> Ok value
            | _ -> Error "Invalid or non-finite numeric sample.")
    let v = List.toArray values
    let sample = {
        Xmm = v[0]; Ymm = v[1]; Zmm = v[2]
        CentreXmm = v[3]; CentreYmm = v[4]
        VolumeMm3 = v[5]; DoseGy = v[6]
    }
    do! Result.requireTrue "Sample requires positive volume, nonnegative dose and a noncentral position." (validSample sample)
    return sample
}

/// Reads a bounded sample file and reports invalid rows rather than silently dropping them.
let readSamples path : Result<SkinDoseSample array, string> =
    try
        use stream = File.OpenRead path
        if stream.Length > 512L * 1024L * 1024L then Error "Sample file exceeds 512 MiB."
        else
            use reader = new StreamReader(stream)
            if reader.ReadLine() <> header then Error $"Expected CSV header: {header}"
            else
                let samples = ResizeArray<SkinDoseSample>()
                let mutable lineNumber = 1
                let mutable error = None
                while not reader.EndOfStream && Option.isNone error do
                    let line = reader.ReadLine()
                    lineNumber <- lineNumber + 1
                    if samples.Count >= 2000000 then
                        error <- Some "Sample file exceeds two million rows."
                    else
                        match parseSample line with
                        | Ok sample -> samples.Add sample
                        | Error message -> error <- Some $"Line {lineNumber}: {message}"
                match error with
                | Some message -> Error message
                | None -> Ok (samples.ToArray())
    with ex -> Error $"Cannot read patient dose samples: {ex.Message}"

/// Analyses only a discovered file and refuses arbitrary paths or linked files.
let analyseFile (settings: TsebtSettings) (request: PatientDoseRequest) : Result<PatientDoseResult, string> = result {
    do! Result.requireTrue "Angular step must be 5 or 10 degrees." (request.StepDegrees = 5 || request.StepDegrees = 10)
    let! files = list settings
    do! Result.requireTrue "Select a discovered patient dose file." (files |> List.exists (fun file -> file.Id = request.FileId))
    let! path = SceneOperation.confinedPath (root settings) request.FileId
    let! samples = readSamples path
    return! PatientDoseAnalysis.analyse request.FileId request.StepDegrees samples
}
