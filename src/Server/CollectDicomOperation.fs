module CollectDicomOperation

open System
open System.IO
open System.Security.Cryptography
open System.Text.Json
open Microsoft.Data.Sqlite
open FsToolkit.ErrorHandling
open Shared
open TsebtConfig
open Bootstrap
open CollectPlanning

/// Represents a registered generated simulation and its immutable intended input identity.
type Run = {
    RunId: string
    PhaseSpaceIndex: string
    PhaseSpaceFile: string
    NodeDigit: string
    Seed: string
    InputPath: string
    OutputStem: string
}

/// Represents source checksums captured for the immutable collection snapshot.
type Source = {
    RunId: string
    PhaseSpaceIndex: string
    PhaseSpaceFile: string
    NodeDigit: string
    Seed: string
    InputPath: string
    InputSha256: string
    LogPath: string
    LogSha256: string
    DosePath: string
    DoseSha256: string
}

/// Represents one persisted node sum and the exact phase-space runs contributing to it.
type NodeMerge = {
    NodeDigit: string
    PhaseSpaceIndexes: string array
    SourceRunIds: string array
    SourceRunCount: int
    RelativeDosePath: string
    DoseSha256: string
    MaximumRawGy: float
}

/// Represents one persisted phase-space sum and the exact node runs contributing to it.
type PhaseSpaceMerge = {
    PhaseSpaceIndex: string
    PhaseSpaceFile: string
    NodeDigits: string array
    SourceRunIds: string array
    SourceRunCount: int
    RelativeDosePath: string
    DoseSha256: string
    MaximumRawGy: float
}

/// Represents a raw history-sum collection manifest, including explicit limitations.
type Manifest = {
    SeedBase: string
    CreatedUtc: string
    Representation: string
    Quantity: string
    Scorer: string
    ExpectedRunCount: int
    CollectedRunCount: int
    MaximumRawGy: float
    DoseSha256: string
    Sources: Source array
    NodeMerges: NodeMerge array
    PhaseSpaceMerges: PhaseSpaceMerge array
    Limitations: string array
}

/// Recognises a safe numeric seed-base identifier.
let private validSeedBase (seedBase: string) =
    not (String.IsNullOrWhiteSpace seedBase)
    && seedBase.Length <= 20 && (seedBase |> Seq.forall (fun c -> c >= '0' && c <= '9'))

/// Reads only registered runs from the existing batch catalogue.
let private readRuns (settings: TsebtSettings) seedBase : Result<Run list,string> =
    try
        result {
            do! Result.requireTrue "Invalid seed base." (validSeedBase seedBase)
            let builder = SqliteConnectionStringBuilder()
            builder.DataSource <- combineAppRoot settings.AppRoot settings.Paths.Database
            builder.Mode <- SqliteOpenMode.ReadOnly
            use connection = new SqliteConnection(builder.ConnectionString)
            connection.Open()
            use command = connection.CreateCommand()
            command.CommandText <- """SELECT r.run_id, r.phase_space_index, r.phase_space_file,
 r.node_digit, r.seed, r.input_file_path, r.output_file_path
FROM generated_runs r INNER JOIN generated_batches b ON b.id = r.batch_id
WHERE b.seed_base = $seedBase ORDER BY r.run_id;"""
            command.Parameters.AddWithValue("$seedBase",seedBase) |> ignore
            use reader = command.ExecuteReader()
            let runs = ResizeArray<Run>()
            while reader.Read() do
                runs.Add({
                    RunId=reader.GetString(0); PhaseSpaceIndex=reader.GetString(1)
                    PhaseSpaceFile=reader.GetString(2); NodeDigit=reader.GetString(3)
                    Seed=reader.GetString(4); InputPath=reader.GetString(5); OutputStem=reader.GetString(6)
                })
            let rows = List.ofSeq runs
            do! Result.requireTrue "No generated runs were found." (not rows.IsEmpty)
            do! Result.requireTrue "Duplicate generated run IDs." (
                rows.Length = (rows |> List.distinctBy _.RunId |> List.length))
            // A request cannot choose arbitrary filesystem paths. Check the persisted paths against
            // the same path builders used by Generate.
            do! Result.requireTrue "A generated run path or identity does not match the batch." (
                rows |> List.forall (fun row ->
                    row.RunId = GeneratePlanning.buildRunId row.PhaseSpaceIndex row.Seed
                    && row.Seed = GeneratePlanning.buildSeed seedBase row.NodeDigit
                    && Path.GetFileName(row.RunId) = row.RunId
                    && Path.GetFullPath(row.OutputStem) = Path.GetFullPath(GeneratePlanning.buildOutputFilePath settings seedBase row.RunId)
                    && Path.GetFullPath(row.InputPath) = Path.GetFullPath(GeneratePlanning.buildInputFilePath settings seedBase row.Seed row.PhaseSpaceIndex)))
            return rows
        }
    with ex -> Error ("Cannot load DICOM collection batch: " + ex.Message)

/// Resolves the patient-dose scorer output produced by the existing patient template.
let private dosePath (run: Run) = run.OutputStem + "_patientdose.dcm"

/// Resolves the corresponding TOPAS log.
let private logPath (run: Run) = run.OutputStem + ".log"

/// Checks completion without treating the presence of a dose file alone as success.
let private inspectRun (run: Run) : DicomCollectRun =
    let ready,status =
        try
            if not (File.Exists(logPath run)) then false,"Waiting for log"
            else
                let log = File.ReadAllText(logPath run)
                match CollectPreflight.extractTopasFailureMessage log, CollectPreflight.classifyLogHealth log with
                | Some _, _ -> false,"TOPAS failure reported"
                | None, Error _ -> false,"No successful timing footer"
                | None, Ok () when not (File.Exists(dosePath run)) -> false,"Completed log but missing patientdose.dcm"
                | None, Ok () when not (File.Exists run.InputPath) -> false,"Generated input missing"
                | None, Ok () -> true,"Ready for dose validation"
        with ex -> false,("Cannot inspect run: " + ex.Message)
    { RunId=run.RunId; PhaseSpaceIndex=run.PhaseSpaceIndex; NodeDigit=run.NodeDigit; Ready=ready; Status=status }

/// Previews completed raw DICOM outputs without opening or modifying any dose files.
let preview settings seedBase : Result<DicomCollectPreview,string> = result {
    let! runs = readRuns settings seedBase
    return { SeedBase=seedBase; Runs=List.map inspectRun runs }
}

/// Removes inline comments from the supported generated TOPAS syntax, respecting quoted strings.
let private stripComment (line: string) =
    let mutable quoted = false
    let mutable stop = line.Length
    for i in 0..line.Length-1 do
        if i < stop then
            if line[i] = '"' then quoted <- not quoted
            elif line[i] = '#' && not quoted then stop <- i
    line.Substring(0,stop).Trim()

/// Validates the exact supported patient-dose scorer and canonicalises only known run-specific parameters.
let canonicalInput (run: Run) (input: string) : Result<string,string> = result {
    let lines =
        input.Replace("\r\n","\n").Split('\n')
        |> Array.map stripComment |> Array.filter (String.IsNullOrWhiteSpace >> not)
    let assignments =
        lines
        |> Array.choose (fun line ->
            let index = line.IndexOf('=')
            if index < 0 then None
            else Some(line.Substring(0,index).Trim().ToLowerInvariant(),line.Substring(index+1).Trim()))
    /// Resolves a unique generated parameter and compares its value without guessing.
    let require key expected =
        match assignments |> Array.filter (fun (name,_) -> name = key) with
        | [|_,value|] when value = expected -> Ok ()
        | _ -> Error ("Unsupported, missing or duplicate TOPAS parameter: " + key)
    do! require "i:ts/seed" run.Seed
    do! require "s:so/beam/phasespacefilename" ("\"" + run.PhaseSpaceFile + "\"")
    do! require "s:sc/patientdose/quantity" "\"DoseToMedium\""
    do! require "s:sc/patientdose/outputtype" "\"DICOM\""
    do! require "sv:sc/patientdose/report" "1 \"Sum\""
    do! require "s:sc/patientdose/component" "\"Patient/RTDoseGrid\""
    do! require "s:sc/patientdose/referenceddicompatient" "\"Patient\""
    do! require "s:sc/patientdose/outputfile" ("\"" + run.OutputStem + "_patientdose\"")
    // Deliberately leave every other parameter and includeFile unchanged.
    // Includes and external assets are not historically hashed; the user must confirm they were unchanged.
    let normalized =
        lines |> Array.map (fun line ->
            let index = line.IndexOf('=')
            if index < 0 then line
            else
                let key = line.Substring(0,index).Trim()
                let value = line.Substring(index+1).Trim()
                match key.ToLowerInvariant() with
                | "i:ts/seed" -> key + "=<seed>"
                | "s:so/beam/phasespacefilename" -> key + "=<phsp>"
                | "s:sc/patientdose/outputfile" -> key + "=<output>"
                | _ -> key + "=" + value)
    return String.concat "\n" normalized
}

/// Calculates a file checksum without loading the complete file into memory.
let private sha256 (path: string) =
    use stream = File.OpenRead path
    Convert.ToHexString(SHA256.HashData stream)

/// Records one completed source and verifies its canonical simulation configuration.
let private capture (run: Run) : Result<Source * string,string> = result {
    let status = inspectRun run
    do! Result.requireTrue (run.RunId + ": " + status.Status) status.Ready
    let logHash = sha256 (logPath run)
    let log = File.ReadAllText(logPath run)
    do! Result.requireTrue "TOPAS log changed while reading." (sha256 (logPath run) = logHash)
    do! CollectPreflight.classifyLogHealth log
    do! Result.requireTrue "TOPAS failure reported." (CollectPreflight.extractTopasFailureMessage log |> Option.isNone)
    let inputHash = sha256 run.InputPath
    let input = File.ReadAllText run.InputPath
    do! Result.requireTrue "Generated input changed while reading." (sha256 run.InputPath = inputHash)
    let! canonical = canonicalInput run input
    return ({
        RunId=run.RunId; PhaseSpaceIndex=run.PhaseSpaceIndex; PhaseSpaceFile=run.PhaseSpaceFile
        NodeDigit=run.NodeDigit; Seed=run.Seed; InputPath=run.InputPath; InputSha256=inputHash
        LogPath=logPath run; LogSha256=logHash
        DosePath=dosePath run; DoseSha256=sha256 (dosePath run)
    },canonical)
}

/// Checks that the registered source files have not changed during collection.
let private unchanged (source: Source) =
    sha256 source.InputPath = source.InputSha256
    && sha256 source.LogPath = source.LogSha256
    && sha256 source.DosePath = source.DoseSha256

/// Selects exactly the previewed runs, never implicitly adding later completions.
let selectRuns (requireComplete: bool) (ids: string list) (runs: Run list) : Result<Run list,string> = result {
    let selected = Set.ofList ids
    do! Result.requireTrue "Select at least one completed run." (not selected.IsEmpty)
    do! Result.requireTrue "Duplicate selected run IDs." (ids.Length = selected.Count)
    let chosen = runs |> List.filter (fun run -> selected.Contains run.RunId)
    do! Result.requireTrue "Unknown selected run ID." (chosen.Length = selected.Count)
    do! Result.requireTrue "The complete batch is required but not all generated runs are selected." (
        not requireComplete || chosen.Length = runs.Length)
    do! Result.requireTrue "Duplicate phase-space/seed pair." (
        chosen.Length = (chosen |> List.distinctBy (fun r -> r.PhaseSpaceFile,r.Seed) |> List.length))
    return chosen
}

/// Checks registered PHSP identities and groups selected runs by phase-space index.
let phaseSpaceGroups (sources: Source list) : Result<(string * Source list) list,string> = result {
    let groups = sources |> List.groupBy _.PhaseSpaceIndex |> List.sortBy fst
    do! Result.requireTrue "Invalid phase-space index or inconsistent phase-space file identity." (
        groups |> List.forall (fun (index,group) ->
            not (String.IsNullOrWhiteSpace index) && index.Length <= 20
            && (index |> Seq.forall (fun ch -> ch >= '0' && ch <= '9'))
            && (group |> List.map _.PhaseSpaceFile |> List.distinct |> List.length) = 1))
    do! Result.requireTrue "One phase-space file is assigned to multiple registered indexes." (
        (groups |> List.map (fun (_,group) -> group.Head.PhaseSpaceFile) |> List.distinct |> List.length) = groups.Length)
    return groups
}

/// Groups selected runs by computational node and validates their output names.
let nodeGroups (sources: Source list) : Result<(string * Source list) list,string> = result {
    let groups = sources |> List.groupBy _.NodeDigit |> List.sortBy fst
    do! Result.requireTrue "Invalid node digit or duplicate phase-space index within one node." (
        groups |> List.forall (fun (digit,group) ->
            not (String.IsNullOrWhiteSpace digit) && digit.Length <= 20
            && (digit |> Seq.forall (fun ch -> ch >= '0' && ch <= '9'))
            && (group |> List.distinctBy _.PhaseSpaceIndex |> List.length) = group.Length))
    do! Result.requireTrue "Node digits resolve to duplicate output names." (
        (groups |> List.map (fun (digit,_) -> digit.PadLeft(2,'0')) |> List.distinct |> List.length) = groups.Length)
    return groups
}

/// Writes independently verified PHSP sums for each selected node into the staging snapshot.
let private writeNodeMerges (staging: string) (groups: (string * Source list) list)
    : Result<NodeMerge list,string> =
    Directory.CreateDirectory(Path.Combine(staging,"merged-over-phsp")) |> ignore
    groups
    |> List.traverseResultM (fun (digit,group) -> result {
        let paths = group |> List.map _.DosePath |> List.sort
        let relative = "merged-over-phsp/node"+digit.PadLeft(2,'0')+"_merged.dcm"
        let path = Path.Combine(staging,"merged-over-phsp",Path.GetFileName relative)
        let! sum = RawDose.merge paths
        do! RawDose.writeRaw paths.Head path sum
        return {
            NodeDigit=digit
            PhaseSpaceIndexes=group |> List.map _.PhaseSpaceIndex |> List.sort |> List.toArray
            SourceRunIds=group |> List.map _.RunId |> List.sort |> List.toArray
            SourceRunCount=group.Length; RelativeDosePath=relative
            DoseSha256=sha256 path; MaximumRawGy=Array.max sum.ValuesGy
        }
    })

/// Writes independently verified node sums for each selected phase space into the staging snapshot.
let private writePhaseSpaceMerges (staging: string) (groups: (string * Source list) list)
    : Result<PhaseSpaceMerge list,string> =
    Directory.CreateDirectory(Path.Combine(staging,"merged-over-nodes")) |> ignore
    groups
    |> List.traverseResultM (fun (index,group) -> result {
        let paths = group |> List.map _.DosePath |> List.sort
        let relative = "merged-over-nodes/phsp"+index+"_merged.dcm"
        let path = Path.Combine(staging,"merged-over-nodes",Path.GetFileName relative)
        let! sum = RawDose.merge paths
        do! RawDose.writeRaw paths.Head path sum
        return {
            PhaseSpaceIndex=index; PhaseSpaceFile=group.Head.PhaseSpaceFile
            NodeDigits=group |> List.map _.NodeDigit |> List.sort |> List.toArray
            SourceRunIds=group |> List.map _.RunId |> List.sort |> List.toArray
            SourceRunCount=group.Length; RelativeDosePath=relative
            DoseSha256=sha256 path; MaximumRawGy=Array.max sum.ValuesGy
        }
    })

/// Writes a verified, non-overwriting raw dose snapshot independently of the CSV collection catalogue.
let collect (settings: TsebtSettings) (request: DicomCollectRequest) : Result<DicomCollectResult,string> =
    try
        result {
            do! Result.requireTrue "Confirm the generated inputs, patient CT, PHSP, CAD and included files were unchanged during transport." request.ConfirmUnchangedInputs
            let! all = readRuns settings request.SeedBase
            let! chosen = selectRuns request.RequireComplete request.RunIds all
            let! captured = chosen |> List.traverseResultM capture
            let sources = captured |> List.map fst
            let configurations = captured |> List.map snd |> List.distinct
            do! Result.requireTrue "Selected runs differ in simulation configuration beyond seed, PHSP and output." (configurations.Length = 1)
            do! Result.requireTrue "Duplicate dose file contents." (
                sources.Length = (sources |> List.distinctBy _.DoseSha256 |> List.length))
            let! nodes = nodeGroups sources
            let! phases = phaseSpaceGroups sources
            // Preserve the deterministic full-precision sum of all original files.
            // Never decode already quantized intermediate outputs to calculate the final dose.
            let paths = sources |> List.map _.DosePath |> List.sort
            let! merged = RawDose.merge paths
            do! Result.requireTrue "A source file changed during collection." (List.forall unchanged sources)
            let outputRoot = Path.Combine(outputFolderPath settings request.SeedBase,"dicom")
            Directory.CreateDirectory outputRoot |> ignore
            let name = DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff") + "-" + Guid.NewGuid().ToString("N")
            let staging = Path.Combine(outputRoot,".staging-" + name)
            let destination = Path.Combine(outputRoot,name)
            Directory.CreateDirectory staging |> ignore
            try
                let dose = Path.Combine(staging,"dose_sum_raw.dcm")
                let manifest = Path.Combine(staging,"manifest.json")
                let! nodeMerges = writeNodeMerges staging nodes
                let! phaseMerges = writePhaseSpaceMerges staging phases
                let! () = RawDose.writeRaw paths.Head dose merged
                do! Result.requireTrue "A source file changed while writing the collection." (List.forall unchanged sources)
                let maximum = Array.max merged.ValuesGy
                let details = {
                    SeedBase=request.SeedBase; CreatedUtc=DateTime.UtcNow.ToString("O")
                    Representation="RawMonteCarloSum"; Quantity="DoseToMedium"; Scorer="PatientDose"
                    ExpectedRunCount=all.Length; CollectedRunCount=sources.Length; MaximumRawGy=maximum
                    DoseSha256=sha256 dose; Sources=Array.ofList sources
                    NodeMerges=Array.ofList nodeMerges
                    PhaseSpaceMerges=Array.ofList phaseMerges
                    Limitations=[|
                        "Raw TOPAS history sum, not a calibrated or accumulated treatment dose."
                        "Native research DICOM intermediate; no fabricated plan relationship."
                        "No uncertainty estimate: upstream PHSP correlation and executed histories are not established."
                        "External input assets were confirmed by the operator, not historically hashed."
                        "Matching DICOM geometry does not establish physical patient orientation."
                    |]
                }
                File.WriteAllText(manifest,JsonSerializer.Serialize(details,JsonSerializerOptions(WriteIndented=true)))
                Directory.Move(staging,destination)
                return {
                    SeedBase=request.SeedBase; CollectionId=name
                    OutputFolder=destination; DosePath=Path.Combine(destination,"dose_sum_raw.dcm")
                    ManifestPath=Path.Combine(destination,"manifest.json")
                    CollectedRunCount=sources.Length; ExpectedRunCount=all.Length; MaximumRawGy=maximum
                    NodeMerges=
                        nodeMerges |> List.map (fun item -> {
                            NodeDigit=item.NodeDigit; SourceRunCount=item.SourceRunCount
                            DosePath=Path.Combine(destination,"merged-over-phsp",Path.GetFileName item.RelativeDosePath)
                            MaximumRawGy=item.MaximumRawGy
                        })
                    PhaseSpaceMerges=
                        phaseMerges |> List.map (fun item -> {
                            PhaseSpaceIndex=item.PhaseSpaceIndex; SourceRunCount=item.SourceRunCount
                            DosePath=Path.Combine(destination,"merged-over-nodes",Path.GetFileName item.RelativeDosePath)
                            MaximumRawGy=item.MaximumRawGy
                        })
                }
            finally
                if Directory.Exists staging then Directory.Delete(staging,true)
        }
    with ex -> Error ("DICOM collection failed: " + ex.Message)
