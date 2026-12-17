module EclipseCaseViews

open Feliz
open Shared
open SAFE

/// Inspects an original server-staged CT, RTSTRUCT and RTPLAN export.
[<ReactComponent>]
let Preparation () =
    let api = React.useMemo((fun () -> Api.makeProxy<ITopasApi>()), [||])
    let cases,setCases = React.useState<string list>([])
    let selected,setSelected = React.useState("")
    let answer,setAnswer = React.useState<EclipseCaseInfo option>(None)
    let body,setBody = React.useState("")
    let mode,setMode = React.useState(Heterogeneous)
    let nested,setNested = React.useState(false)
    let prepared,setPrepared = React.useState<PreparePatientCtResult option>(None)
    let busy,setBusy = React.useState(false)
    let error,setError = React.useState("")

    /// Loads the staged case identifiers without sending patient images to the browser.
    let refresh () = async {
        setBusy true
        setError ""
        setAnswer None
        setPrepared None
        setBody ""
        setNested false
        try
            let! response = api.listEclipseCases()
            match response with
            | Ok values ->
                setCases values
                setSelected (values |> List.tryHead |> Option.defaultValue "")
            | Error message ->
                setCases []
                setSelected ""
                setError message
        with ex -> setError ex.Message
        setBusy false
    }

    /// Checks the selected original reference chain and CT geometry.
    let inspect () = async {
        setBusy true
        setError ""
        setAnswer None
        setPrepared None
        setBody ""
        setNested false
        try
            let! response = api.inspectEclipseCase selected
            match response with
            | Ok result -> setAnswer (Some result)
            | Error message -> setError message
        with ex -> setError ex.Message
        setBusy false
    }

    /// Produces a separate derived simulation CT and RTSTRUCT; the original RTPLAN is unchanged.
    let prepare () = async {
        setBusy true
        setError ""
        setPrepared None
        try
            let! response = api.preparePatientCt {
                CaseId=selected; BodyRoi=body; Mode=mode; AllowNestedClosedPlanar=nested
            }
            match response with
            | Ok value -> setPrepared (Some value)
            | Error message -> setError message
        with ex -> setError ex.Message
        setBusy false
    }

    React.useEffectOnce(fun () -> Async.StartImmediate (refresh ()))

    Html.section [
        prop.className "rounded-box border border-base-300 bg-base-100 p-4 space-y-4"
        prop.children [
            Html.h2 [prop.className "text-lg font-semibold"; prop.text "Original DICOM export"]
            Html.p [prop.className "text-sm text-base-content/70"; prop.text "Place one original CT series, one RTSTRUCT and its unapproved dedicated research RTPLAN in the server's patients/<case>/original directory. A reference RTDOSE is optional. Only .dcm files are discovered; the modality and reference chain are read from their metadata."]
            Html.div [
                prop.className "flex flex-wrap items-end gap-3"
                prop.children [
                    Html.label [
                        prop.className "form-control"
                        prop.children [
                            Html.span "Case"
                            Html.select [
                                prop.className "select select-bordered select-sm"
                                prop.value selected
                                prop.disabled busy
                                prop.onChange (fun (v:string) -> setSelected v; setAnswer None; setPrepared None; setBody ""; setNested false; setError "")
                                prop.children [
                                    if cases.IsEmpty then yield Html.option [prop.value ""; prop.text "No staged cases"]
                                    for id in cases do yield Html.option [prop.value id; prop.text id]
                                ]
                            ]
                        ]
                    ]
                    Html.button [prop.className "btn btn-sm btn-outline"; prop.disabled busy; prop.text "Refresh cases"; prop.onClick (fun _ -> Async.StartImmediate (refresh ()))]
                    Html.button [prop.className "btn btn-sm btn-primary"; prop.disabled (busy || selected=""); prop.text "Validate original export"; prop.onClick (fun _ -> Async.StartImmediate (inspect ()))]
                ]
            ]
            if busy then Html.p [prop.className "text-sm"; prop.text "Reading DICOM metadata…"]
            if error <> "" then Html.p [prop.className "text-error text-sm"; prop.text error]
            match answer with
            | None -> Html.none
            | Some info ->
                Html.div [
                    prop.className "rounded border border-base-300 p-3 space-y-2"
                    prop.children [
                        Html.h3 [prop.className "font-semibold"; prop.text "Original reference chain validated"]
                        Html.p (sprintf "CT: %d slices · %.4g mm slice spacing" info.CtSliceCount info.CtSpacingMm)
                        Html.p (sprintf "RTSTRUCT: %d named regions" info.RoiNames.Length)
                        Html.p ("RTPLAN: " + info.PlanLabel + " · UNAPPROVED")
                        Html.p (sprintf "Optional reference doses: %d" info.ReferenceDoseCount)
                        Html.details [
                            prop.children [
                                Html.summary [prop.className "cursor-pointer text-sm"; prop.text "Structure names"]
                                Html.ul [
                                    prop.className "max-h-64 overflow-auto text-sm space-y-1 mt-2"
                                    prop.children [for name in info.RoiNames do yield Html.li name]
                                ]
                            ]
                        ]
                        Html.p [prop.className "text-xs text-base-content/70"; prop.text "Reference and axial CT geometry checks only. Physical alignment, contour topology, material conversion and clinical calibration are not established by this check. Original files are unchanged."]
                        Html.div [
                            prop.className "border-t border-base-300 pt-3 space-y-3"
                            prop.children [
                                Html.h3 [prop.className "font-semibold"; prop.text "Prepare simulation CT"]
                                Html.label [
                                    prop.className "form-control max-w-md"
                                    prop.children [
                                        Html.span "Retained body ROI"
                                        Html.select [
                                            prop.className "select select-bordered select-sm"
                                            prop.value body; prop.disabled busy
                                            prop.onChange (fun (v:string) -> setBody v; setPrepared None)
                                            prop.children [
                                                Html.option [prop.value ""; prop.text "Select retained anatomy"]
                                                for name in info.RoiNames do yield Html.option [prop.value name; prop.text name]
                                            ]
                                        ]
                                    ]
                                ]
                                Html.label [
                                    prop.className "form-control max-w-md"
                                    prop.children [
                                        Html.span "Material model (HU preparation)"
                                        Html.select [
                                            prop.className "select select-bordered select-sm"
                                            prop.value (match mode with Heterogeneous -> "heterogeneous" | ZeroHu -> "zero-hu")
                                            prop.disabled busy
                                            prop.onChange (fun (v:string) ->
                                                setMode (if v="zero-hu" then ZeroHu else Heterogeneous)
                                                setPrepared None)
                                            prop.children [
                                                Html.option [prop.value "heterogeneous"; prop.text "Heterogeneous — preserve inside HU"]
                                                Html.option [prop.value "zero-hu"; prop.text "Homogeneous — set inside to 0 HU"]
                                            ]
                                        ]
                                    ]
                                ]
                                Html.label [
                                    prop.className "flex items-start gap-2 text-sm"
                                    prop.children [
                                        Html.input [prop.type' "checkbox"; prop.className "checkbox checkbox-sm"; prop.isChecked nested; prop.disabled busy; prop.onChange (fun (v:bool) -> setNested v; setPrepared None)]
                                        Html.span "Use Eclipse nested CLOSED_PLANAR even–odd compatibility (only after reviewing contour topology)."
                                    ]
                                ]
                                Html.p [prop.className "text-xs text-base-content/70"; prop.text "Outside the selected body becomes −1000 HU. Zero HU does not guarantee Geant4 water. Transport materials and scoring filters are configured separately."]
                                Html.button [
                                    prop.className "btn btn-sm btn-primary"; prop.disabled (busy || body="")
                                    prop.text (if busy then "Working…" else "Prepare derived CT and RTSTRUCT")
                                    prop.onClick (fun _ -> Async.StartImmediate (prepare ()))
                                ]
                                match prepared with
                                | None -> Html.none
                                | Some value ->
                                    Html.div [
                                        prop.className "text-sm space-y-1 break-all"
                                        prop.children [
                                            Html.p [prop.className "font-medium"; prop.text "Derived simulation dataset saved"]
                                            Html.p (sprintf "Retained %d voxels · excluded %d · %.3f cm³ retained" value.RetainedVoxels value.OutsideVoxels value.RetainedVolumeCm3)
                                            Html.p value.DicomFolder
                                            Html.p value.ManifestPath
                                            Html.p [prop.className "text-xs text-base-content/70"; prop.text "Verify the prepared images and material mapping before selecting this new path in TOPAS. Existing prepared datasets and running batches were not modified."]
                                        ]
                                    ]
                            ]
                        ]
                    ]
                ]
        ]
    ]

/// Exports a collected raw sum only after explicit research-scope and geometry confirmations.
[<ReactComponent>]
let Export (collection: DicomCollectResult) =
    let api = React.useMemo((fun () -> Api.makeProxy<ITopasApi>()), [||])
    let cases,setCases = React.useState<string list>([])
    let selected,setSelected = React.useState("")
    let geometry,setGeometry = React.useState(false)
    let dedicated,setDedicated = React.useState(false)
    let busy,setBusy = React.useState(false)
    let error,setError = React.useState("")
    let answer,setAnswer = React.useState<EclipseResearchExportResult option>(None)

    /// Loads the case identifiers for an explicit export destination.
    let refresh () = async {
        setBusy true
        setError ""
        setGeometry false
        setDedicated false
        setAnswer None
        try
            let! response = api.listEclipseCases()
            match response with
            | Ok values ->
                setCases values
                setSelected (match values with [caseId] -> caseId | _ -> "")
            | Error message ->
                setCases []
                setSelected ""
                setError message
        with ex -> setError ex.Message
        setBusy false
    }

    /// Requests a separate research compatibility file preserving the collected raw dose values.
    let export () = async {
        setBusy true
        setError ""
        setAnswer None
        try
            let! response = api.exportEclipseResearchDose {
                SeedBase=collection.SeedBase
                CollectionId=collection.CollectionId
                CaseId=selected
                GeometryIndependentlyVerified=geometry
                DedicatedResearchPlan=dedicated
            }
            match response with
            | Ok value -> setAnswer (Some value)
            | Error message -> setError message
        with ex -> setError ex.Message
        setBusy false
    }

    React.useEffectOnce(fun () -> Async.StartImmediate (refresh ()))

    let validCase = cases |> List.contains selected
    let missingConditions = [
        if not validCase then yield "Select an original research case."
        if not geometry then yield "Confirm independently verified dose-grid alignment."
        if not dedicated then yield "Confirm the dedicated research plan."
    ]

    Html.details [
        prop.className "rounded border border-base-300 p-3 space-y-2"
        prop.children [
            Html.summary [prop.className "cursor-pointer font-medium"; prop.text "Eclipse research export"]
            Html.p [prop.className "text-sm text-base-content/70"; prop.text "Creates a separate, uncalibrated compatibility candidate with a real RTPLAN reference. No dose scaling is applied. Never use as a treatment dose. Eclipse acceptance and numerical import behaviour require local validation."]
            Html.div [
                prop.className "flex flex-wrap items-end gap-2"
                prop.children [
                    Html.label [
                        prop.className "form-control"
                        prop.children [
                            Html.span "Original research case"
                            Html.select [
                                prop.className "select select-bordered select-sm"
                                prop.value selected
                                prop.disabled busy
                                prop.onChange (fun (v:string) -> setSelected v; setGeometry false; setDedicated false; setAnswer None)
                                prop.children [
                                    yield Html.option [prop.value ""; prop.text "Select case"]
                                    for id in cases do yield Html.option [prop.value id; prop.text id]
                                ]
                            ]
                        ]
                    ]
                    Html.button [prop.className "btn btn-sm btn-outline"; prop.disabled busy; prop.text "Refresh cases"; prop.onClick (fun _ -> Async.StartImmediate (refresh ()))]
                ]
            ]
            Html.label [
                prop.className "flex items-start gap-2 text-sm"
                prop.children [
                    Html.input [prop.type' "checkbox"; prop.className "checkbox checkbox-sm"; prop.isChecked geometry; prop.disabled busy; prop.onChange (fun (v:bool) -> setGeometry v)]
                    Html.span "I independently verified the physical dose grid alignment in the original patient frame."
                ]
            ]
            Html.label [
                prop.className "flex items-start gap-2 text-sm"
                prop.children [
                    Html.input [prop.type' "checkbox"; prop.className "checkbox checkbox-sm"; prop.isChecked dedicated; prop.disabled busy; prop.onChange (fun (v:bool) -> setDedicated v)]
                    Html.span (sprintf "The unapproved target plan is dedicated to this exact research snapshot (%d/%d runs), not clinical delivery. I understand the PLAN reference is for research compatibility." collection.CollectedRunCount collection.ExpectedRunCount)
                ]
            ]
            Html.button [
                prop.className "btn btn-sm btn-primary"
                prop.disabled (busy || not missingConditions.IsEmpty)
                prop.text (if busy then "Working…" else "Create research export")
                prop.onClick (fun _ -> Async.StartImmediate (export ()))
            ]
            if not busy && not missingConditions.IsEmpty then
                Html.p [prop.className "text-sm text-base-content/70"; prop.text (String.concat " " missingConditions)]
            if error <> "" then Html.p [prop.className "text-error text-sm"; prop.text error]
            match answer with
            | None -> Html.none
            | Some value ->
                Html.div [
                    prop.className "text-sm break-all space-y-1"
                    prop.children [
                        Html.p [prop.className "font-medium"; prop.text "Research compatibility candidate saved"]
                        Html.p value.DosePath
                        Html.p value.ManifestPath
                    ]
                ]
        ]
    ]
