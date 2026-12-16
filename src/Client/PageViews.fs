module PageViews

open Feliz
open GenerateLogic
open GenerateTypes
open GenerateViews
open RunViews
open CollectViews
open Shared
open SAFE

/// Returns the daisyUI theme token for the selected shell theme.
let themeValue (theme: ThemeName) =
    match theme with
    | Light -> "light"
    | Dark -> "dark"
    | Corporate -> "corporate"
    | Night -> "night"
    | Cyberpunk -> "cyberpunk"

/// Returns the display label for the selected shell theme.
let themeLabel (theme: ThemeName) =
    match theme with
    | Light -> "Light"
    | Dark -> "Dark"
    | Corporate -> "Corporate"
    | Night -> "Night"
    | Cyberpunk -> "Cyberpunk"

/// Parses a daisyUI theme token into a shell theme.
let themeFromValue (value: string) =
    match value with
    | "dark" -> Dark
    | "corporate" -> Corporate
    | "night" -> Night
    | "cyberpunk" -> Cyberpunk
    | _ -> Light

/// Renders one page button in its own workspace.
let topNavButton (selectedPage: Page) (page: Page) (dispatch: Msg -> unit) =
    let selected = selectedPage = page
    Html.button [
        prop.className (if selected then "workspace-page active" else "workspace-page")
        prop.custom ("aria-current",if selected then "page" else "false")
        prop.text (pageLabel page)
        prop.onClick (fun _ -> dispatch (SelectPage page))
    ]

/// Renders the three independent workspace choices and only the active workspace's tabs.
let viewWorkflowNavigation (model: Model) (dispatch: Msg -> unit) =
    let active = WorkspaceNavigation.workspaceForPage model.SelectedPage
    Html.div [
        prop.className "space-y-2"
        prop.children [
            Html.nav [
                prop.custom ("aria-label","Workspaces")
                prop.className "workspace-switcher"
                prop.children [
                    for workspace in WorkspaceNavigation.workspaces do
                        let selected = workspace = active
                        yield Html.button [
                            prop.className (if selected then "workspace-choice active" else "workspace-choice")
                            prop.custom ("data-workspace-choice",WorkspaceNavigation.cssToken workspace)
                            prop.custom ("aria-pressed",selected)
                            prop.text (WorkspaceNavigation.label workspace)
                            prop.onClick (fun _ ->
                                if not selected then dispatch (SelectPage (WorkspaceNavigation.defaultPage workspace)))
                        ]
                ]
            ]
            Html.nav [
                prop.custom ("aria-label",WorkspaceNavigation.label active + " pages")
                prop.className "workspace-pages"
                prop.children [
                    for page in WorkspaceNavigation.pages active do
                        yield topNavButton model.SelectedPage page dispatch
                ]
            ]
        ]
    ]

/// Renders the top-right daisyUI theme selector.
let viewThemeSelector (selectedTheme: ThemeName) (dispatch: Msg -> unit) =
    Html.div [
        prop.className "form-control"
        prop.children [
            Html.select [
                prop.className "select select-bordered select-sm w-28"
                prop.custom ("aria-label", "Theme")
                prop.value (themeValue selectedTheme)
                prop.onChange (fun (value: string) -> value |> themeFromValue |> SelectTheme |> dispatch)
                prop.children [
                    for theme in [ Light; Dark; Corporate; Night; Cyberpunk ] do
                        Html.option [
                            prop.value (themeValue theme)
                            prop.text (themeLabel theme)
                        ]
                ]
            ]
        ]
    ]

/// Renders the top application navbar.
let viewTopNavbar (model: Model) (dispatch: Msg -> unit) =
    Html.div [
        prop.className "workspace-navbar flex flex-wrap items-start gap-3 rounded-box border border-base-300 bg-base-100 px-4 py-3"
        prop.children [
            Html.div [
                prop.className "shrink-0 pr-2"
                prop.children [
                    Html.div [
                        prop.children [
                            Html.h1 [
                                prop.className "text-sm font-semibold tracking-tight whitespace-nowrap"
                                prop.text "TOPAS Radiotherapy"
                            ]
                            Html.p [prop.className "text-xs tracking-widest uppercase text-base-content/60"; prop.text "Workspaces"
                            ]
                        ]
                    ]
                ]
            ]
            Html.div [
                prop.className "order-3 w-full overflow-x-auto lg:order-none lg:w-auto lg:flex-1"
                prop.children [ viewWorkflowNavigation model dispatch ]
            ]
            Html.div [
                prop.className "ml-auto"
                prop.children [
                    viewThemeSelector model.SelectedTheme dispatch
                ]
            ]
        ]
    ]

/// Renders page content based on selected top-level tab.
let viewPageContent (model: Model) (dispatch: Msg -> unit) =
    match model.SelectedPage with
    | Generate -> viewGeneratePage model.Generate dispatch
    | Run ->
        let appRoot =
            match model.Generate.Config with
            | Loaded config -> Some config.AppRoot
            | _ -> None

        viewRunPage appRoot model.Run dispatch
    | Collect ->
        Html.div [
            prop.className "space-y-4"
            prop.children [
                DicomCollectViews.View ()
                viewCollectPage model.Collect dispatch
            ]
        ]
    | Import -> ImportViews.View ()
    | Dicom -> EclipseCaseViews.Preparation ()
    | Analyse -> PatientDoseViews.AnalysePage ()
    | RunControl -> RunControlViews.View ()
    | Geometry -> SceneViews.View ()

/// Renders the client landing page and selected content.
let view (model: Model) (dispatch: Msg -> unit) =
    Html.main [
        prop.className "workspace-shell min-h-screen w-full bg-base-200 text-base-content"
        prop.custom ("data-workspace",WorkspaceNavigation.cssToken (WorkspaceNavigation.workspaceForPage model.SelectedPage))
        prop.custom ("data-theme", themeValue model.SelectedTheme)
        prop.children [
            Html.section [
                prop.className "mx-auto w-[96vw] max-w-[1600px] p-4"
                prop.children [
                    viewTopNavbar model dispatch
                    Html.div [
                        prop.className "mt-4"
                        prop.children [ viewPageContent model dispatch ]
                    ]
                ]
            ]
        ]
    ]

