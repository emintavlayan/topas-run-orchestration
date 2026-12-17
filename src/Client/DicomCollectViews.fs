module DicomCollectViews

open Feliz
open Shared
open SAFE

/// Displays the native patient-dose collector without changing the existing CSV wizard.
[<ReactComponent>]
let View () =
    let api = React.useMemo((fun () -> Api.makeProxy<ITopasApi>()), [||])
    let batches,setBatches = React.useState<CollectBatchSummary list>([])
    let selected,setSelected = React.useState("")
    let preview,setPreview = React.useState<DicomCollectPreview option>(None)
    let answer,setAnswer = React.useState<DicomCollectResult option>(None)
    let nodeScope,setNodeScope = React.useState("")
    let requireComplete,setRequireComplete = React.useState(false)
    let confirmed,setConfirmed = React.useState(false)
    let busy,setBusy = React.useState(false)
    let error,setError = React.useState("")

    /// Loads the existing generated batch catalogue.
    let refresh () = async {
        setBusy true
        setError ""
        setPreview None
        setAnswer None
        setConfirmed false
        setNodeScope ""
        try
            let! response = api.getCollectBatches()
            match response with
            | Ok values ->
                setBatches values
                setSelected (values |> List.tryHead |> Option.map _.SeedBase |> Option.defaultValue "")
            | Error message ->
                setBatches []
                setSelected ""
                setError message
        with ex -> setError ex.Message
        setBusy false
    }

    /// Requests completion checks for the selected registered batch.
    let inspect () = async {
        setBusy true
        setError ""
        setPreview None
        setAnswer None
        setConfirmed false
        setNodeScope ""
        try
            let! response = api.previewDicomCollect selected
            match response with
            | Ok value -> setPreview (Some value)
            | Error message -> setError message
        with ex -> setError ex.Message
        setBusy false
    }

    /// Chooses completed runs from all nodes or one explicitly selected node.
    let selectedRuns (value: DicomCollectPreview) =
        value.Runs |> List.filter (fun run -> run.Ready && (nodeScope = "" || run.NodeDigit = nodeScope))

    /// Freezes the preview's eligible run IDs and requests a verified raw snapshot.
    let collect (value: DicomCollectPreview) = async {
        setBusy true
        setError ""
        setAnswer None
        try
            let! response = api.collectDicomDose {
                SeedBase=value.SeedBase
                RunIds=selectedRuns value |> List.map _.RunId
                RequireComplete=requireComplete
                ConfirmUnchangedInputs=confirmed
            }
            match response with
            | Ok result -> setAnswer (Some result)
            | Error message -> setError message
        with ex -> setError ex.Message
        setBusy false
    }

    React.useEffectOnce(fun () -> Async.StartImmediate (refresh ()))

    Html.section [
        prop.className "rounded-box border border-base-300 bg-base-100 p-4 space-y-3"
        prop.children [
            Html.h2 [prop.className "text-lg font-semibold"; prop.text "Patient dose · DICOM collection"]
            Html.p [prop.className "text-sm text-base-content/70"; prop.text "Collect completed TOPAS PatientDose runs into per-node sums, per-PHSP sums and one immutable total raw history sum. No clinical calibration or uncertainty estimate is applied."]
            Html.div [
                prop.className "flex flex-wrap items-end gap-3"
                prop.children [
                    Html.label [
                        prop.className "form-control"
                        prop.children [
                            Html.span "Batch"
                            Html.select [
                                prop.className "select select-bordered select-sm"
                                prop.value selected
                                prop.disabled busy
                                prop.onChange (fun (value:string) ->
                                    setSelected value; setPreview None; setAnswer None; setConfirmed false; setNodeScope ""; setError "")
                                prop.children [
                                    if batches.IsEmpty then yield Html.option [prop.value ""; prop.text "No batches"]
                                    for batch in batches do
                                        yield Html.option [prop.value batch.SeedBase; prop.text (batch.SeedBase + " · " + string batch.GeneratedRunCount + " runs")]
                                ]
                            ]
                        ]
                    ]
                    Html.button [prop.className "btn btn-sm btn-outline"; prop.disabled busy; prop.text "Refresh batches"; prop.onClick (fun _ -> Async.StartImmediate (refresh ()))]
                    Html.button [prop.className "btn btn-sm btn-outline"; prop.disabled (busy || selected=""); prop.text "Check completed runs"; prop.onClick (fun _ -> Async.StartImmediate (inspect ()))]
                ]
            ]
            if busy then Html.p [prop.className "text-sm"; prop.text "Working…"]
            if error <> "" then Html.p [prop.className "text-error text-sm"; prop.text error]
            match preview with
            | None -> Html.none
            | Some value ->
                let ready = value.Runs |> List.filter _.Ready |> List.length
                let selectedCount = selectedRuns value |> List.length
                let nodes = value.Runs |> List.map _.NodeDigit |> List.distinct |> List.sort
                Html.div [
                    prop.className "space-y-3"
                    prop.children [
                        Html.p [prop.className "font-medium"; prop.text (sprintf "%d / %d runs ready for validation" ready value.Runs.Length)]
                        Html.label [
                            prop.className "form-control"
                            prop.children [
                                Html.span "Collect from"
                                Html.select [
                                    prop.className "select select-bordered select-sm"
                                    prop.value nodeScope
                                    prop.disabled busy
                                    prop.onChange (fun (scope:string) ->
                                        setNodeScope scope
                                        setAnswer None
                                        setConfirmed false
                                        if scope <> "" then setRequireComplete false)
                                    prop.children [
                                        yield Html.option [prop.value ""; prop.text "All completed nodes"]
                                        for node in nodes do
                                            yield Html.option [
                                                prop.value node
                                                prop.text ("Node " + node.PadLeft(2,'0'))
                                            ]
                                    ]
                                ]
                            ]
                        ]
                        Html.p (sprintf "%d completed runs selected" selectedCount)
                        Html.div [
                            prop.className "max-h-56 overflow-auto"
                            prop.children [
                                Html.table [
                                    prop.className "table table-xs"
                                    prop.children [
                                        Html.thead [Html.tr [Html.th "Run"; Html.th "PHSP"; Html.th "Node"; Html.th "Status"]]
                                        Html.tbody [
                                            for run in value.Runs do
                                                Html.tr [
                                                    Html.td run.RunId
                                                    Html.td run.PhaseSpaceIndex
                                                    Html.td run.NodeDigit
                                                    Html.td run.Status
                                                ]
                                        ]
                                    ]
                                ]
                            ]
                        ]
                        Html.label [
                            prop.className "flex items-center gap-2 text-sm"
                            prop.children [
                                Html.input [prop.type' "checkbox"; prop.className "checkbox checkbox-sm"; prop.isChecked requireComplete; prop.disabled (busy || nodeScope <> ""); prop.onChange (fun (v:bool) -> setRequireComplete v)]
                                Html.span "Require the entire generated batch"
                            ]
                        ]
                        Html.label [
                            prop.className "flex items-start gap-2 text-sm"
                            prop.children [
                                Html.input [prop.type' "checkbox"; prop.className "checkbox checkbox-sm"; prop.isChecked confirmed; prop.disabled busy; prop.onChange (fun (v:bool) -> setConfirmed v)]
                                Html.span "I confirm the generated inputs, CT, PHSP, CAD and included assets were unchanged during these runs."
                            ]
                        ]
                        Html.button [
                            prop.className "btn btn-primary btn-sm"
                            prop.text "Collect selected DICOM doses"
                            prop.disabled (busy || not confirmed || selectedCount=0 || (requireComplete && selectedCount<>value.Runs.Length))
                            prop.onClick (fun _ -> Async.StartImmediate (collect value))
                        ]
                    ]
                ]
            match answer with
            | None -> Html.none
            | Some value ->
                Html.div [
                    prop.className "rounded border border-base-300 p-3 space-y-1 text-sm break-all"
                    prop.children [
                        Html.p [prop.className "font-semibold"; prop.text (sprintf "Saved %d / %d raw doses" value.CollectedRunCount value.ExpectedRunCount)]
                        Html.p (sprintf "Maximum raw dose: %.9g Gy" value.MaximumRawGy)
                        Html.p "Total raw dose"
                        Html.p value.DosePath
                        Html.details [
                            prop.children [
                                Html.summary (sprintf "Merged over PHSP · %d node dose files" value.NodeMerges.Length)
                                for node in value.NodeMerges do
                                    Html.p (sprintf "Node %s · %d PHSP runs · maximum %.9g Gy" (node.NodeDigit.PadLeft(2,'0')) node.SourceRunCount node.MaximumRawGy)
                                    Html.p node.DosePath
                            ]
                        ]
                        Html.details [
                            prop.children [
                                Html.summary (sprintf "Merged over nodes · %d PHSP dose files" value.PhaseSpaceMerges.Length)
                                for phase in value.PhaseSpaceMerges do
                                    Html.p (sprintf "PHSP %s · %d node runs · maximum %.9g Gy" phase.PhaseSpaceIndex phase.SourceRunCount phase.MaximumRawGy)
                                    Html.p phase.DosePath
                            ]
                        ]
                        Html.p [prop.className "text-base-content/70"; prop.text "The two groupings contain the same selected runs. Do not add them together."]
                        Html.p value.ManifestPath
                        Html.p [prop.className "text-base-content/70"; prop.text "Research intermediate only. Not a validated Eclipse treatment-plan dose."]
                        EclipseCaseViews.Export value
                    ]
                ]
        ]
    ]
