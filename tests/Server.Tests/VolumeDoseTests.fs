module Server.Tests.VolumeDoseTests

open Xunit
open VolumeDose
open Server.Tests.TestHelpers

/// Checks volume weighting and dose received by the stated volume fraction.
[<Fact>]
let ``Dose volume metrics preserve unequal represented volumes`` () =
    let samples = [|{DoseGy=1.;VolumeMm3=100.};{DoseGy=3.;VolumeMm3=300.}|]
    let summary = assertOk (summarize samples)
    Assert.Equal(0.4,summary.VolumeCm3,8)
    Assert.Equal(2.5,summary.MeanGy,8)
    Assert.Equal(1.,summary.D95Gy,8)
    Assert.Equal(3.,summary.D50Gy,8)
    Assert.Equal(3.,summary.D2Gy,8)
    Assert.Equal(75.,assertOk (volumeAtDose 3. samples),8)
    Assert.True(Result.isError(summarize [||]))
    Assert.True(Result.isError(summarize [|{DoseGy=0.;VolumeMm3=0.}|]))
