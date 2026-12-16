module WorkspaceNavigation

open GenerateTypes

/// Represents the three responsibilities of the radiotherapy application.
type Workspace =
    | Preparation
    | Simulation
    | Evaluation

/// Determines which workspace owns a page.
let workspaceForPage (page:Page) =
    match page with
    | Import
    | Dicom
    | Geometry -> Preparation

    | Analyse -> Evaluation

    | Generate
    | Run
    | RunControl
    | Collect -> Simulation

/// Lists the workspaces in experimental workflow order.
let workspaces = [Preparation;Simulation;Evaluation]

/// Returns only the pages that belong to a workspace.
let pages workspace =
    match workspace with
    | Preparation -> [Import;Dicom;Geometry]
    | Simulation -> [Generate;Run;RunControl;Collect]
    | Evaluation -> [Analyse]

/// Returns the initial page when entering a workspace.
let defaultPage workspace =
    match workspace with
    | Preparation -> Import
    | Simulation -> Generate
    | Evaluation -> Analyse

/// Returns the display name for a workspace.
let label workspace =
    match workspace with
    | Preparation -> "Preparation"
    | Simulation -> "Simulation"
    | Evaluation -> "Evaluation"

/// Returns the stable CSS accent token for a workspace.
let cssToken workspace =
    match workspace with
    | Preparation -> "preparation"
    | Simulation -> "simulation"
    | Evaluation -> "evaluation"
