module PatientImportViews

open Feliz
open SAFE
open Shared

/// Renders one label and metadata value.
let private detail (label: string) (value: string) =
    Html.div [
        prop.className "grid grid-cols-2 gap-3 border-b border-base-300 py-2"
        prop.children [ Html.span label; Html.span value ]
    ]

/// Formats a DICOM coordinate vector in its original patient coordinate system.
let private vector (values: float array) =
    values |> Array.map (fun value -> value.ToString("0.###")) |> String.concat ", "

/// Shows the CT geometry and RTSTRUCT inventory returned by the read-only inspection.
let private preview (patient: PatientImportPreview) =
    let ct = patient.Ct
    Html.div [
        prop.className "grid gap-4 lg:grid-cols-2"
        prop.children [
            Html.div [
                prop.className "rounded-box border border-base-300 bg-base-100 p-4"
                prop.children [
                    Html.h2 [ prop.className "font-semibold"; prop.text "CT image geometry" ]
                    detail "Case" patient.CaseId
                    detail "Dimensions (columns × rows × slices)" $"{ct.Columns} × {ct.Rows} × {ct.SliceCount}"
                    detail "Spacing (column, row, slice) mm" (vector [| ct.ColumnSpacingMm; ct.RowSpacingMm; ct.SliceSpacingMm |])
                    detail "First image position (mm)" (vector ct.FirstImagePositionMm)
                    detail "Last image position (mm)" (vector ct.LastImagePositionMm)
                    detail "Column direction" (vector ct.ColumnDirection)
                    detail "Row direction" (vector ct.RowDirection)
                    detail "Slice normal" (vector ct.SliceDirection)
                    detail "Rescale slope range" (vector ct.RescaleSlopeRange)
                    detail "Rescale intercept range (HU)" (vector ct.RescaleInterceptRange)
                    detail "Frame of reference" "Matches RTSTRUCT"
                    detail "Series references" "Matched to imported CT"
                ]
            ]
            Html.div [
                prop.className "rounded-box border border-base-300 bg-base-100 p-4"
                prop.children [
                    Html.h2 [ prop.className "font-semibold"; prop.text $"RT Structure Set · {patient.Structures.Length} ROIs" ]
                    Html.table [
                        prop.className "table table-sm"
                        prop.children [
                            Html.thead [ Html.tr [ Html.th "ROI"; Html.th "Name"; Html.th "Contours"; Html.th "Types" ] ]
                            Html.tbody [
                                for roi in patient.Structures do
                                    Html.tr [
                                        Html.td (string roi.Number)
                                        Html.td roi.Name
                                        Html.td (string roi.ContourCount)
                                        Html.td (String.concat ", " roi.ContourTypes)
                                    ]
                            ]
                        ]
                    ]
                    Html.p [
                        prop.className "mt-3 text-sm opacity-70"
                        prop.text "Contour inventory only; spatial contour rasterisation and pixel review are not yet implemented."
                    ]
                ]
            ]
        ]
    ]

/// Renders server-side patient discovery and read-only DICOM metadata inspection.
[<ReactComponent>]
let View () =
    let api = React.useMemo((fun () -> Api.makeProxy<IPatientApi>()), [||])
    let folders, setFolders = React.useState<string list>([])
    let selected, setSelected = React.useState("")
    let inspected, setInspected = React.useState<PatientImportPreview option>(None)
    let busy, setBusy = React.useState(false)
    let error, setError = React.useState("")

    /// Executes one patient import request and clears the busy state on failure.
    let run operation =
        setBusy true
        setError ""
        async {
            try do! operation
            with _ -> setError "Patient import request failed."
            setBusy false
        } |> Async.StartImmediate

    /// Refreshes the list of server-side case directories.
    let refresh () = run (async {
        setInspected None
        let! found = api.listPatientImports()
        match found with
        | Error message ->
            setFolders []
            setSelected ""
            setError message
        | Ok values ->
            setFolders values
            setSelected (values |> List.tryHead |> Option.defaultValue "")
    })

    /// Reads the selected CT and RTSTRUCT metadata on the server.
    let inspect () = run (async {
        setInspected None
        let! result = api.inspectPatientImport selected
        match result with
        | Ok value -> setInspected (Some value)
        | Error message -> setError message
    })

    React.useEffectOnce (fun () -> refresh())

    Html.div [
        prop.className "space-y-4"
        prop.children [
            Html.div [
                prop.className "rounded-box border border-base-300 bg-base-100 p-4 space-y-3"
                prop.children [
                    Html.h2 [ prop.className "text-lg font-semibold"; prop.text "Patient dosimetry · Import" ]
                    Html.p "Anonymised research data only. Copy one CT and its RT Structure Set into patients/<case>/original under AppRoot."
                    Html.p [ prop.className "text-sm opacity-70"; prop.text "Inspection is read-only. No HU values, contours or source files are changed." ]
                    Html.div [
                        prop.className "flex flex-wrap items-center gap-2"
                        prop.children [
                            Html.select [
                                prop.className "select select-bordered select-sm"
                                prop.disabled (busy || folders.IsEmpty)
                                prop.value selected
                                prop.onChange (fun (value: string) -> setSelected value; setInspected None; setError "")
                                prop.children [
                                    if folders.IsEmpty then
                                        Html.option [ prop.value ""; prop.text "No case folders found" ]
                                    for folder in folders do
                                        Html.option [ prop.value folder; prop.text folder ]
                                ]
                            ]
                            Html.button [ prop.className "btn btn-outline btn-sm"; prop.disabled busy; prop.text "Refresh"; prop.onClick (fun _ -> refresh()) ]
                            Html.button [ prop.className "btn btn-primary btn-sm"; prop.disabled (busy || selected = ""); prop.text "Inspect DICOM"; prop.onClick (fun _ -> inspect()) ]
                        ]
                    ]
                    if busy then Html.p "Reading DICOM metadata…"
                    if error <> "" then Html.p [ prop.className "text-error"; prop.text error ]
                ]
            ]
            match inspected with
            | Some patient -> preview patient
            | None -> Html.none
        ]
    ]
