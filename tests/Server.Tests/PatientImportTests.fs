module Server.Tests.PatientImportTests

open System
open System.IO
open Xunit
open Server.Tests.TestHelpers

/// Builds a synthetic axial CT slice without any patient information.
let private slice uid z : CtImage.CtSlice = {
    SopInstanceUid = uid
    SeriesInstanceUid = "series"
    StudyInstanceUid = "study"
    FrameOfReferenceUid = "frame"
    Rows = 512
    Columns = 512
    PositionMm = [| 10.; 20.; z |]
    Orientation = [| 1.; 0.; 0.; 0.; 1.; 0. |]
    PixelSpacingMm = [| 0.9; 0.8 |]
    RescaleSlope = 1.
    RescaleIntercept = -1024.
    IsLocalizer = false
}

/// Checks physical slice ordering and the DICOM row/column spacing convention.
[<Fact>]
let ``CT slices are ordered by position rather than incoming order`` () =
    let ct = CtImage.validateSeries [slice "c" 4.; slice "a" 0.; slice "b" 2.] |> assertOk
    Assert.Equal(3, ct.Summary.SliceCount)
    Assert.Equal(2., ct.Summary.SliceSpacingMm)
    Assert.Equal(0.9, ct.Summary.RowSpacingMm)
    Assert.Equal(0.8, ct.Summary.ColumnSpacingMm)
    Assert.Equal("a", ct.Slices.Head.SopInstanceUid)
    Assert.Equal(4., ct.Summary.LastImagePositionMm[2])

/// Checks that irregular, duplicate, tilted and incompatible CT geometry is rejected.
[<Fact>]
let ``Unsupported CT geometry is rejected`` () =
    let first = slice "a" 0.
    let second = slice "b" 2.
    Assert.True(Result.isError (CtImage.validateSeries [first; second; slice "c" 5.]))
    Assert.True(Result.isError (CtImage.validateSeries [first; slice "b" 0.]))
    Assert.True(Result.isError (CtImage.validateSeries [first; { second with SopInstanceUid = "a" }]))
    Assert.True(Result.isError (CtImage.validateSeries [first; { second with PositionMm = [| 10.5; 20.; 2. |] }]))
    Assert.True(Result.isError (CtImage.validateSeries [first; { second with FrameOfReferenceUid = "other" }]))
    Assert.True(Result.isError (CtImage.validateSeries [first; { second with RescaleSlope = 0. }]))

/// Checks RTSTRUCT references against the actual CT series, frame and instance identities.
[<Fact>]
let ``RTSTRUCT must match the imported CT`` () =
    let ct = CtImage.validateSeries [slice "a" 0.; slice "b" 2.] |> assertOk
    let rt: RtStructure.StructureSet = {
        SopInstanceUid = "rt"
        ReferencedSeriesUids = Set.singleton "series"
        ReferencedFrameUids = Set.singleton "frame"
        ReferencedImageUids = Set.singleton "a"
        Structures = []
    }
    Assert.True(Result.isOk (RtStructure.validateAgainst ct rt))
    Assert.True(Result.isError (RtStructure.validateAgainst ct { rt with ReferencedSeriesUids = Set.singleton "other" }))
    Assert.True(Result.isError (RtStructure.validateAgainst ct { rt with ReferencedFrameUids = Set.singleton "other" }))
    Assert.True(Result.isError (RtStructure.validateAgainst ct { rt with ReferencedImageUids = Set.singleton "missing" }))

/// Checks that the API only accepts discovered case folders and fails on an empty export.
[<Fact>]
let ``Patient import is constrained to original case folders`` () =
    let root = Path.Combine(Path.GetTempPath(), "topas-patient-" + Guid.NewGuid().ToString("N"))
    try
        Directory.CreateDirectory(Path.Combine(root, "patients", "case001", "original")) |> ignore
        let folders = PatientImport.listFolders root |> assertOk
        Assert.Equal<string list>(["case001"], folders)
        Assert.True(Result.isError (PatientImport.inspect root ".."))
        Assert.True(Result.isError (PatientImport.inspect root "case001"))
    finally
        Directory.Delete(root, true)
