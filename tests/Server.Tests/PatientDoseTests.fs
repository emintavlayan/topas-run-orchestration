module Server.Tests.PatientDoseTests

open System
open Xunit
open PatientDoseAnalysis
open Shared
open Server.Tests.TestHelpers

/// Constructs a sample at a known anatomical angle and slice centre.
let private sample angle z volume dose =
    let rad = angle * Math.PI / 180.
    { Xmm = 10. + 100. * sin rad; Ymm = 20. - 100. * cos rad; Zmm = z
      CentreXmm = 10.; CentreYmm = 20.; VolumeMm3 = volume; DoseGy = dose }

/// Checks the four LPS anatomical directions and anterior wraparound.
[<Fact>]
let ``Anatomical directions and centred bins are consistent`` () =
    for angle in [0.;90.;180.;270.] do
        Assert.Equal(angle, angleDegrees (sample angle 0. 1. 1.), 8)
    Assert.Equal(0, stripIndex 10 359.)
    Assert.Equal(0, stripIndex 10 4.)
    Assert.Equal(1, stripIndex 10 6.)
    Assert.Equal(71, stripIndex 5 355.)

/// Checks complete partitioning and preservation of the volume-weighted whole reference.
[<Fact>]
let ``Whole volume equals strip volumes and empty strips remain empty`` () =
    let samples = [|sample 359. 0. 1. 2.; sample 1. 1. 3. 4.; sample 90. 0. 2. 8.|]
    let result = assertOk (analyse "test" 10 samples)
    Assert.Equal(36, result.Strips.Length)
    Assert.Equal(6., result.Whole.VolumeMm3, 8)
    Assert.Equal(5., result.Whole.MeanGy, 8)
    Assert.Equal(4., result.Whole.MedianGy, 8)
    let first = result.Strips.Head.Statistics.Value
    Assert.Equal(4., first.VolumeMm3, 8)
    Assert.Equal(3.5, first.MeanGy, 8)
    Assert.Equal(2., first.P25Gy, 8)
    Assert.Equal(4., first.MedianGy, 8)
    Assert.Equal(34, result.Strips |> List.filter (fun strip -> strip.Statistics.IsNone) |> List.length)
    let total = result.Strips |> List.choose _.Statistics |> List.sumBy _.VolumeMm3
    Assert.Equal(result.Whole.VolumeMm3, total, 8)
    Assert.Equal(72, (assertOk (analyse "test" 5 samples)).Strips.Length)

/// Rejects duplicate points, inconsistent centres, invalid values and unsupported intervals.
[<Fact>]
let ``Invalid samples cannot silently bias dose statistics`` () =
    let s = sample 0. 0. 1. 2.
    let other = { (sample 90. 0. 1. 2.) with CentreXmm = 11. }
    for samples in [[|s;s|]; [|s;other|]; [|{s with DoseGy = -1.}|]; [|{s with VolumeMm3 = 0.}|]; [|{s with Xmm = Double.NaN}|]; [||]] do
        Assert.True(Result.isError (analyse "test" 10 samples))
    Assert.True(Result.isError (analyse "test" 7 [|s|]))

/// Checks the explicit CSV contract and failure on missing or invalid values.
[<Fact>]
let ``Sample import retains dose and volume with invariant decimal parsing`` () =
    let s = assertOk (PatientDoseOperation.parseSample "10,-80,0,10,20,2.5,1.25")
    Assert.Equal(2.5, s.VolumeMm3, 8)
    Assert.Equal(1.25, s.DoseGy, 8)
    Assert.Equal(0., angleDegrees s, 8)
    for row in ["10,-80,0,10,20,2.5"; "10,-80,0,10,20,2.5,NaN"; "10,20,0,10,20,2.5,1.25"; "10,-80,0,10,20,-2,1.25"] do
        Assert.True(Result.isError (PatientDoseOperation.parseSample row))
