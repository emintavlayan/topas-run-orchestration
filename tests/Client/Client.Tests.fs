module Client.Tests

open Fable.Mocha

open Index

let client =
    testList "Client" [
        testCase "Each page belongs to exactly one workspace" <| fun _ ->
            let pages = WorkspaceNavigation.workspaces |> List.collect WorkspaceNavigation.pages
            Expect.equal pages.Length 8 "All eight pages appear once"
            Expect.equal (List.distinct pages).Length pages.Length "No page is duplicated"
            for workspace in WorkspaceNavigation.workspaces do
                for page in WorkspaceNavigation.pages workspace do
                    Expect.equal (WorkspaceNavigation.workspaceForPage page) workspace "Page belongs to its workspace"
                Expect.equal (WorkspaceNavigation.workspaceForPage (WorkspaceNavigation.defaultPage workspace)) workspace "Default page belongs to workspace"
        testCase "Selecting Run tab updates selected page"
        <| fun _ ->
            let model, _ = init ()
            let model, _ = update (SelectPage Run) model

            Expect.equal model.SelectedPage Run "Selected page should be Run"
    ]

let all =
    testList "All" [
#if FABLE_COMPILER // This preprocessor directive makes editor happy
        Shared.Tests.shared
#endif
        client
        TopasSyntax.Tests.syntax
    ]

[<EntryPoint>]
let main _ = Mocha.runTests all