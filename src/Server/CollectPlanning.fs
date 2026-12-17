module CollectPlanning

open System
open System.IO
open FsToolkit.ErrorHandling
open Shared
open TsebtConfig

/// Represents one generated run row needed for collect preflight and planning.
type CollectRunRow = {
    RunId: string
    PhaseSpaceIndex: string
    NodeDigit: string
    OutputFilePath: string
}

/// Resolves the absolute run folder path for one seed base.
let runFolderPath (settings: TsebtSettings) (seedBase: string) : string =
    Path.Combine(settings.AppRoot, settings.Paths.Runs, seedBase)

/// Resolves the absolute collect output folder path for one seed base.
let outputFolderPath (settings: TsebtSettings) (seedBase: string) : string =
    Path.Combine(settings.AppRoot, settings.Paths.Outputs, seedBase)

/// Resolves one collect attempt output folder path under the seed-base output root.
let collectionOutputFolderPath (baseOutputFolder: string) (collectionFolderName: string) : string =
    Path.Combine(baseOutputFolder, collectionFolderName)

/// Resolves the absolute node-merged output folder path inside one collect attempt folder.
let mergedOutputFolderPathInCollection (collectionOutputFolder: string) : string =
    Path.Combine(collectionOutputFolder, "merged-over-nodes")

/// Resolves the absolute phase-space-merged output folder path inside one collect attempt folder.
let mergedOverPhaseSpaceOutputFolderPathInCollection (collectionOutputFolder: string) : string =
    Path.Combine(collectionOutputFolder, "merged-over-phsp")

/// Resolves the latest-collection marker file path for one seed base.
let latestCollectionMarkerPath (settings: TsebtSettings) (seedBase: string) : string =
    Path.Combine(outputFolderPath settings seedBase, "latest_collection.txt")

/// Builds expected csv and log file paths from one generated run row.
let expectedCsvAndLogPaths (row: CollectRunRow) : string * string =
    row.OutputFilePath + ".csv", row.OutputFilePath + ".log"

/// Represents one discovered scorer suffix and its output folder name.
[<RequireQualifiedAccess>]
type CollectFormat = Csv | RtDose

/// Represents a scorer together with its native output format.
type CollectScorer = { Suffix: string; Name: string; Format: CollectFormat }

/// Resolves the file extension for a scorer format.
let scorerExtension format =
    match format with
    | CollectFormat.Csv -> ".csv"
    | CollectFormat.RtDose -> ".dcm"

/// Resolves one expected scorer file from a generated run.
let scorerFilePath (scorer: CollectScorer) (row: CollectRunRow) =
    row.OutputFilePath + scorer.Suffix + scorerExtension scorer.Format

/// Maps an arbitrary scorer suffix to a safe folder name without silently conflating suffixes.
let private scorerFromSuffix (suffix: string) : Result<CollectScorer, string> =
    let name =
        if suffix = "" then "default"
        elif suffix.StartsWith("_", StringComparison.Ordinal) then suffix.Substring(1)
        else suffix

    if String.IsNullOrWhiteSpace name || name = "." || name = ".."
       || name.EndsWith(".", StringComparison.Ordinal) || name.EndsWith(" ", StringComparison.Ordinal)
       || (name |> Seq.exists (fun c -> Char.IsControl c || "<>:\"/\\|?*".Contains c)) then
        Error $"Scorer suffix cannot be used as an output folder: '{suffix}'"
    else
        Ok { Suffix = suffix; Name = name; Format = CollectFormat.Csv }

/// Builds scorer families and rejects conflicting output folder names without accessing the filesystem.
let collectScorersFromSuffixes (suffixes: string list) : Result<CollectScorer list, string> =
    let distinctSuffixes = suffixes |> List.distinct |> List.sort
    result {
        // Retain missing-file diagnostics when no CSV has been produced yet.
        let! scorers = (if distinctSuffixes.IsEmpty then [ "" ] else distinctSuffixes) |> List.traverseResultM scorerFromSuffix
        let collisions = scorers |> List.groupBy (fun scorer -> scorer.Name.ToUpperInvariant()) |> List.filter (fun (_, items) -> items.Length > 1)
        if not collisions.IsEmpty then
            return! Error "Different scorer suffixes resolve to the same output folder. Rename the conflicting suffixes before collection."
        return scorers
    }

/// Discovers scorer families using the longest matching generated stem to avoid neighbouring run IDs.
let discoverCollectScorers (allRows: CollectRunRow list) (effectiveRows: CollectRunRow list) : Result<CollectScorer list, string> =
    try
        let effectivePaths = effectiveRows |> List.map _.OutputFilePath |> Set.ofList
        let families =
            allRows
            |> List.groupBy (fun row -> Path.GetDirectoryName(Path.GetFullPath row.OutputFilePath))
            |> List.collect (fun (folder, folderRows) ->
                let owners = folderRows |> List.sortByDescending (fun row -> Path.GetFileName(row.OutputFilePath).Length)
                if not (Directory.Exists folder) then []
                else
                    Directory.EnumerateFiles(folder)
                    |> Seq.filter (fun path -> [ ".csv"; ".dcm" ] |> List.contains (Path.GetExtension path))
                    |> Seq.choose (fun path ->
                        let stem = Path.GetFileNameWithoutExtension path
                        owners
                        |> List.tryFind (fun row -> stem.StartsWith(Path.GetFileName row.OutputFilePath, StringComparison.Ordinal))
                        |> Option.filter (fun row -> effectivePaths.Contains row.OutputFilePath)
                        |> Option.map (fun row ->
                            let format = if Path.GetExtension path = ".dcm" then CollectFormat.RtDose else CollectFormat.Csv
                            stem.Substring(Path.GetFileName(row.OutputFilePath).Length), format))
                    |> Seq.toList)

        result {
            let distinctFamilies = families |> List.distinct |> List.sort
            let! scorers = collectScorersFromSuffixes (distinctFamilies |> List.map fst)
            let! formats =
                distinctFamilies
                |> List.groupBy fst
                |> List.traverseResultM (fun (suffix, entries) ->
                    match entries with
                    | [ (_, format) ] -> Ok (suffix, format)
                    | _ -> Error $"Scorer '{suffix}' has both CSV and RTDOSE files. Use distinct scorer suffixes.")
            let formatMap = Map.ofList formats
            return scorers |> List.map (fun scorer ->
                { scorer with Format = Map.tryFind scorer.Suffix formatMap |> Option.defaultValue CollectFormat.Csv })
        }
    with ex ->
        Error $"Failed discovering scorer files: {ex.Message}"

/// Appends one scorer suffix while retaining the original generated run identity.
let scorerRunRows (scorer: CollectScorer) (rows: CollectRunRow list) : CollectRunRow list =
    rows |> List.map (fun row -> { row with OutputFilePath = row.OutputFilePath + scorer.Suffix })

/// Resolves one scorer output folder within a collection attempt.
let scorerOutputFolderPath (collectionFolder: string) (scorer: CollectScorer) : string =
    Path.Combine(collectionFolder, scorer.Name)

/// Returns distinct phase-space indexes in stable ascending order.
let collectPhaseSpaceIndexes (rows: CollectRunRow list) : string list =
    rows
    |> List.map _.PhaseSpaceIndex
    |> List.distinct
    |> List.sort

/// Builds planned merged csv output paths within one collect attempt output folder.
let plannedMergedFilesInOutputFolder (collectionOutputFolder: string) (rows: CollectRunRow list) : string list =
    let outputFolder = mergedOutputFolderPathInCollection collectionOutputFolder

    rows
    |> collectPhaseSpaceIndexes
    |> List.map (fun phaseSpaceIndex -> Path.Combine(outputFolder, $"phsp{phaseSpaceIndex}_merged.csv"))

/// Builds planned merged csv output paths for one preview placeholder folder.
let plannedMergedFiles (settings: TsebtSettings) (seedBase: string) (rows: CollectRunRow list) : string list =
    plannedMergedFilesInOutputFolder (collectionOutputFolderPath (outputFolderPath settings seedBase) "<timestamp>") rows

/// Builds planned final merged dose output path within one collect attempt output folder.
let plannedSummaryPathInOutputFolder (collectionOutputFolder: string) : string =
    Path.Combine(mergedOverPhaseSpaceOutputFolderPathInCollection collectionOutputFolder, "dose_merged.csv")

/// Builds planned final merged dose output path for one preview placeholder folder.
let plannedSummaryPath (settings: TsebtSettings) (seedBase: string) : string =
    plannedSummaryPathInOutputFolder (collectionOutputFolderPath (outputFolderPath settings seedBase) "<timestamp>")

/// Builds planned dose uncertainty output path within one collect attempt output folder.
let plannedUncertaintyPathInOutputFolder (collectionOutputFolder: string) : string =
    Path.Combine(collectionOutputFolder, "dose_with_uncertainty.csv")

/// Builds planned dose uncertainty output path for one preview placeholder folder.
let plannedUncertaintyPath (settings: TsebtSettings) (seedBase: string) : string =
    plannedUncertaintyPathInOutputFolder (collectionOutputFolderPath (outputFolderPath settings seedBase) "<timestamp>")

/// Builds planned collect manifest output path within one collect attempt output folder.
let plannedManifestPathInOutputFolder (collectionOutputFolder: string) : string =
    Path.Combine(collectionOutputFolder, "collect_manifest.tsv")

/// Builds planned collect manifest output path for one preview placeholder folder.
let plannedManifestPath (settings: TsebtSettings) (seedBase: string) : string =
    plannedManifestPathInOutputFolder (collectionOutputFolderPath (outputFolderPath settings seedBase) "<timestamp>")

/// Builds a failed check with a message.
let failedCheck (name: string) (message: string) : CollectPreflightCheck =
    {
        Name = name
        Ok = false
        Message = Some message
    }

/// Builds a successful check with no message.
let passedCheck (name: string) : CollectPreflightCheck = { Name = name; Ok = true; Message = None }


/// Builds planned native-format merged outputs for a scorer.
let plannedScorerMergedFiles (folder: string) (scorer: CollectScorer) (rows: CollectRunRow list) =
    let extension = scorerExtension scorer.Format
    collectPhaseSpaceIndexes rows
    |> List.map (fun index -> Path.Combine(mergedOutputFolderPathInCollection folder, $"phsp{index}_merged{extension}"))

/// Builds the native-format final merged dose path.
let plannedScorerSummaryPath folder (scorer: CollectScorer) =
    Path.Combine(mergedOverPhaseSpaceOutputFolderPathInCollection folder, "dose_merged" + scorerExtension scorer.Format)
