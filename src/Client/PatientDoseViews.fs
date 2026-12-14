module PatientDoseViews

open System
open Feliz
open Fable.Core
open Fable.Core.JsInterop
open Shared
open SAFE

/// Imports the React SVG box plot; all dose statistics are calculated in F# on the server.
[<Import("default", "./PatientDoseChart.jsx")>]
let private chartComponent: obj = jsNative

/// Creates a React element for the chart without invoking its component directly.
[<Import("createElement", "react")>]
let private createElement (component: obj, props: obj): Fable.React.ReactElement = jsNative

/// Converts statistics into an explicit presentation object with the selected dose scale.
let private box scale label (summary: PatientDoseStatistics option) =
    match summary with
    | None -> createObj ["label" ==> label; "stats" ==> null]
    | Some s ->
        createObj [
            "label" ==> label
            "stats" ==> createObj [
                "count" ==> s.Count; "volume" ==> s.VolumeMm3
                "mean" ==> (scale * s.MeanGy); "sd" ==> (scale * s.StdDevGy)
                "min" ==> (scale * s.MinimumGy); "p05" ==> (scale * s.P05Gy)
                "q1" ==> (scale * s.P25Gy); "median" ==> (scale * s.MedianGy)
                "q3" ==> (scale * s.P75Gy); "p95" ==> (scale * s.P95Gy)
                "max" ==> (scale * s.MaximumGy)
            ]
        ]

/// Displays patient dose analysis without altering the existing commissioning analysis.
[<ReactComponent>]
let View () =
    let api = React.useMemo((fun () -> Api.makeProxy<ITopasApi>()), [||])
    let files, setFiles = React.useState<PatientDoseFile list>([])
    let selected, setSelected = React.useState("")
    let step, setStep = React.useState(10)
    let rx, setRx = React.useState("")
    let percent, setPercent = React.useState(false)
    let busy, setBusy = React.useState(false)
    let error, setError = React.useState("")
    let answer, setAnswer = React.useState<PatientDoseResult option>(None)

    /// Refreshes the server catalogue and clears obsolete results.
    let refresh () = async {
        setBusy true
        setError ""
        setAnswer None
        try
            let! response = api.listPatientDoseFiles()
            match response with
            | Ok found ->
                setFiles found
                setSelected (found |> List.tryHead |> Option.map _.Id |> Option.defaultValue "")
            | Error message ->
                setFiles []
                setSelected ""
                setError message
        with ex -> setError ex.Message
        setBusy false
    }

    /// Requests the selected angular partition without transferring patient voxels to the browser.
    let analyse () = async {
        setBusy true
        setError ""
        setAnswer None
        try
            let! response = api.analysePatientDose { FileId = selected; StepDegrees = step }
            match response with
            | Ok result -> setAnswer (Some result)
            | Error message -> setError message
        with ex -> setError ex.Message
        setBusy false
    }

    React.useEffectOnce(fun () -> Async.StartImmediate (refresh ()))

    let doseScale =
        if not percent then Some 1.
        else
            match Double.TryParse rx with
            | true, value when value > 0. && not (Double.IsNaN value || Double.IsInfinity value) ->
                let scale = 100. / value
                if Double.IsInfinity scale then None else Some scale
            | _ -> None

    Html.section [prop.className "space-y-4 rounded-box border border-base-300 bg-base-100 p-4"; prop.children [
        Html.h2 [prop.className "text-lg font-semibold"; prop.text "Circumferential skin dose"]
        Html.p [prop.className "text-sm text-base-content/70"; prop.text "Research analysis of registered skin dose samples. Anterior 0°, left 90°, posterior 180°, right 270°."]
        Html.div [prop.className "flex flex-wrap items-end gap-3"; prop.children [
            Html.label [prop.className "analysis-field min-w-56"; prop.children [
                Html.span "Skin dose file"
                Html.select [prop.className "select select-bordered select-sm"; prop.disabled busy; prop.value selected
                             prop.onChange (fun (value: string) -> setSelected value; setAnswer None)
                             prop.children [
                                 if files.IsEmpty then yield Html.option [prop.value ""; prop.text "No files"]
                                 for file in files do yield Html.option [prop.value file.Id; prop.text file.Name]
                             ]]
            ]]
            Html.label [prop.className "analysis-field"; prop.children [
                Html.span "Angular interval"
                Html.select [prop.className "select select-bordered select-sm"; prop.disabled busy; prop.value (string step)
                             prop.onChange (fun (value: string) -> setStep (if value = "5" then 5 else 10); setAnswer None)
                             prop.children [for value in [5;10] -> Html.option [prop.value (string value); prop.text (string value + "°")]]]
            ]]
            Html.button [prop.className "btn btn-sm btn-outline"; prop.disabled busy; prop.text "Refresh files"
                         prop.onClick (fun _ -> Async.StartImmediate (refresh ()))]
            Html.button [prop.className "btn btn-sm btn-primary"; prop.disabled (busy || selected = ""); prop.text (if busy then "Working…" else "Analyse")
                         prop.onClick (fun _ -> Async.StartImmediate (analyse ()))]
        ]]
        if files.IsEmpty && not busy then
            Html.p [prop.className "text-sm"; prop.text "Place a prepared sample CSV in the patient-dose directory under the configured application root. See docs/patient-dose-analysis.md."]
        if error <> "" then Html.p [prop.className "text-error text-sm"; prop.text error]
        match answer with
        | None -> Html.none
        | Some result ->
            Html.div [prop.className "space-y-3"; prop.children [
                Html.div [prop.className "flex flex-wrap items-end gap-3"; prop.children [
                    Html.label [prop.className "analysis-field"; prop.children [
                        Html.span "Dose units"
                        Html.select [prop.className "select select-bordered select-sm"; prop.value (if percent then "%" else "Gy")
                                     prop.onChange (fun (value: string) -> setPercent (value = "%"))
                                     prop.children [Html.option [prop.value "Gy"; prop.text "Gy"]; Html.option [prop.value "%"; prop.text "% of prescription"]]]
                    ]]
                    if percent then
                        Html.label [prop.className "analysis-field"; prop.children [
                            Html.span "Prescription [Gy]"
                            Html.input [prop.className "input input-bordered input-sm"; prop.type' "number"; prop.custom ("step", "any"); prop.value rx; prop.onChange setRx]
                        ]]
                ]]
                Html.p [prop.className "text-sm"; prop.text (sprintf "%d samples · %.2f cm³ · %d strips" result.Whole.Count (result.Whole.VolumeMm3 / 1000.) result.Strips.Length)]
                match doseScale with
                | None -> Html.p [prop.className "text-error text-sm"; prop.text "Enter a finite positive prescription in Gy."]
                | Some scale ->
                    let unitName = if percent then "%" else "Gy"
                    let rows = result.Strips |> List.map (fun strip -> box scale (string strip.AngleDegrees) strip.Statistics)
                    let whole = box scale "Whole" (Some result.Whole)
                    createElement (chartComponent, createObj [
                        "rows" ==> (Array.ofList (rows @ [whole]))
                        "step" ==> result.StepDegrees
                        "unit" ==> unitName
                    ])
                Html.p [prop.className "text-xs text-base-content/70"; prop.text "Whiskers: volume-weighted 5th–95th percentiles. Boxes: 25th–75th percentiles. Line: median. Empty strips remain empty. Dose is not normalized to the skin mean."]
            ]]
    ]]

/// Keeps the existing curve analysis as the default Analyse view.
[<ReactComponent>]
let AnalysePage () =
    let patient, setPatient = React.useState(false)
    Html.div [prop.className "space-y-3"; prop.children [
        Html.div [prop.className "join"; prop.children [
            Html.button [prop.className (if patient then "join-item btn btn-sm btn-outline" else "join-item btn btn-sm btn-primary")
                         prop.text "Curves"; prop.onClick (fun _ -> setPatient false)]
            Html.button [prop.className (if patient then "join-item btn btn-sm btn-primary" else "join-item btn btn-sm btn-outline")
                         prop.text "Patient dose"; prop.onClick (fun _ -> setPatient true)]
        ]]
        if patient then View () else AnalysisViews.View ()
    ]]
