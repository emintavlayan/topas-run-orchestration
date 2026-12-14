#r "nuget: fo-dicom, 5.2.6"

open System
open System.IO
open System.Diagnostics
open System.Globalization
open FellowOakDicom
open FellowOakDicom.Imaging

/// Asserts a synthetic acceptance criterion.
let check message condition =
    if not condition then failwith message

/// Invokes a repository F# script using the installed .NET SDK.
let invoke name (arguments: string list) =
    let info = ProcessStartInfo("dotnet")
    info.UseShellExecute <- false
    for argument in ["fsi"; Path.Combine(__SOURCE_DIRECTORY__,name); "--"] @ arguments do
        info.ArgumentList.Add argument
    use process = Process.Start(info)
    process.WaitForExit()
    check (sprintf "%s returned exit code %d." name process.ExitCode) (process.ExitCode = 0)

/// Reads an invariant numeric CSV sample.
let parse (line: string) =
    line.Split(',') |> Array.map (fun field -> Double.Parse(field,CultureInfo.InvariantCulture))

/// Checks every synthetic output CT pixel and the new CT/RTSTRUCT identities.
let verifyCt (fixture: string) (output: string) uniform =
    let folder = Path.Combine(output,"dicom")
    let derived =
        Directory.GetFiles(folder,"CT-*.dcm") |> Array.sort
        |> Array.map (fun path -> (DicomFile.Open path).Dataset)
    check "Unexpected number of derived CT images." (derived.Length = 5)
    let originals =
        Directory.GetFiles(Path.Combine(fixture,"CT"),"CT-*.dcm") |> Array.sort
        |> Array.map (fun path -> (DicomFile.Open path).Dataset)
    let originalSeries = originals[0].GetSingleValue<string>(DicomTag.SeriesInstanceUID)
    let derivedSeries = derived[0].GetSingleValue<string>(DicomTag.SeriesInstanceUID)
    check "Series UID was not replaced." (originalSeries <> derivedSeries)
    for index in 0..4 do
        let ct = derived[index]
        let original = originals[index]
        check "Frame of reference changed." (
            ct.GetSingleValue<string>(DicomTag.FrameOfReferenceUID) = original.GetSingleValue<string>(DicomTag.FrameOfReferenceUID))
        check "SOP UID was not replaced." (
            ct.GetSingleValue<string>(DicomTag.SOPInstanceUID) <> original.GetSingleValue<string>(DicomTag.SOPInstanceUID))
        let data = DicomPixelData.Create(ct).GetFrame(0).Data
        for i in 0..80 do
            let x,y = i%9-4,i/9-4
            let inside = index>=1 && index<=3 && abs x<=2 && abs y<=2
            let expected = if not inside then 24 elif uniform then 1024 else 1024+100*index+i
            let actual = int (BitConverter.ToUInt16(data,2*i))
            check (sprintf "Unexpected stored pixel at slice %d index %d." index i) (actual=expected)
    let rs = (DicomFile.Open(Path.Combine(folder,"RS-derived.dcm"))).Dataset
    let referencedFrame = rs.GetSequence(DicomTag.ReferencedFrameOfReferenceSequence).Items[0]
    let referencedStudy = referencedFrame.GetSequence(DicomTag.RTReferencedStudySequence).Items[0]
    let referenced = referencedStudy.GetSequence(DicomTag.RTReferencedSeriesSequence).Items[0]
    check "RTSTRUCT references wrong derived series." (referenced.GetSingleValue<string>(DicomTag.SeriesInstanceUID)=derivedSeries)

/// Checks every prepared skin sample and an independently known volume and mean dose.
let verifySamples (path: string) =
    let rows = File.ReadAllLines path |> Array.skip 1 |> Array.map parse
    check "Expected 48 shell samples." (rows.Length = 48)
    let totalVolume = rows |> Array.sumBy (fun row -> row[5])
    check "Expected shell volume of 96 mm³." (abs(totalVolume-96.) < 1e-8)
    for row in rows do
        let x,y,z = row[0],row[1],row[2]
        let expected = 2.+0.01*x+0.02*y+0.03*z
        check "Unexpected anatomical centre." (abs row[3]<1e-8 && abs row[4]<1e-8)
        check "Unexpected interpolated physical dose." (abs(row[6]-expected)<1e-8)
    let mean = rows |> Array.averageBy (fun row -> row[6])
    check "Unexpected whole-shell mean dose." (abs(mean-2.12)<1e-8)

/// Exercises both CT preparation modes and the DICOM-to-skin dose sample pipeline.
let run () =
    let root = Path.Combine(Path.GetTempPath(),"tsebt-synthetic-"+Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory root |> ignore
    let fixture = Path.Combine(root,"input")
    let ct = Path.Combine(fixture,"CT")
    let rs = Path.Combine(fixture,"RS.dcm")
    let rd = Path.Combine(fixture,"RD.dcm")
    let heterogeneous = Path.Combine(root,"heterogeneous")
    let homogeneous = Path.Combine(root,"zero-hu")
    let samples = Path.Combine(root,"shell.csv")
    try
        invoke "synthetic-fixture.fsx" [fixture]
        invoke "prepare-ct.fsx" [ct;rs;"BodyTrunc";"heterogeneous";heterogeneous]
        invoke "prepare-ct.fsx" [ct;rs;"BodyTrunc";"zero-hu";homogeneous]
        verifyCt fixture heterogeneous false
        verifyCt fixture homogeneous true
        invoke "prepare.fsx" [ct;rs;rd;"BodyTrunc";"SyntheticShell";samples;"--confirmed-accumulated-gy"]
        verifySamples samples
        printfn "PASS: CT pixel masking, DICOM reference rewriting and 48 analytical shell dose samples."
    finally
        Directory.Delete(root,true)

try run () with ex ->
    eprintfn "%s" ex.Message
    Environment.ExitCode <- 1
