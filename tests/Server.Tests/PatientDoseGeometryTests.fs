module Server.Tests.PatientDoseGeometryTests

open Xunit
open PatientDoseGeometry
open Server.Tests.TestHelpers

/// Constructs a small canonical CT plane with known pixel-centre coordinates.
let private plane = { X0mm = 0.; Y0mm = 0.; Dxmm = 1.; Dymm = 1.; Columns = 5; Rows = 5 }

/// Defines an axis-aligned rectangular contour at physical coordinates.
let private rectangle x0 y0 x1 y1 = [|x0,y0;x1,y0;x1,y1;x0,y1|]

/// Checks XOR shell topology, body centroid and rejection of ambiguous overlapping planar contours.
[<Fact>]
let ``Axial masks preserve holes and physical centres`` () =
    let outer = rectangle -0.4 -0.4 4.4 4.4
    let inner = rectangle 0.5 0.5 3.5 3.5
    let body = assertOk (rasterize plane DisjointClosedPlanar [|outer|])
    let shell = assertOk (rasterize plane ExclusiveOr [|outer;inner|])
    Assert.Equal(25, body |> Array.filter id |> Array.length)
    Assert.Equal(16, shell |> Array.filter id |> Array.length)
    Assert.Equal((2.,2.), assertOk (centre plane body))
    Assert.False(shell[12])
    Assert.True(Result.isError (rasterize plane DisjointClosedPlanar [|outer;inner|]))
    Assert.True(Result.isError (rasterize plane ExclusiveOr [|rectangle -2. 0. 4. 4.|]))

/// Checks row-major direction, unequal axial frame spacing and linear dose interpolation without extrapolation.
[<Fact>]
let ``Physical dose sampling reproduces a linear function`` () =
    let dosePlane = { plane with Dxmm = 2.; Dymm = 3.; X0mm = -10.; Y0mm = 5. }
    let z = [|10.;12.;17.|]
    let frames =
        z |> Array.map (fun z ->
            Array.init 25 (fun index ->
                let x,y = position dosePlane index
                100. + x + 2.*y + 3.*z))
    let grid = assertOk (createDoseGrid dosePlane z frames)
    Assert.Equal(100.-7.+2.*9.+3.*14., (tryDoseAt grid (-7.,9.,14.)).Value, 8)
    Assert.Equal(frames[2][24], (tryDoseAt grid (-2.,17.,17.)).Value, 8)
    Assert.Equal(None, tryDoseAt grid (-10.01,5.,10.))
    Assert.Equal(None, tryDoseAt grid (-10.,5.,17.01))
    Assert.True(Result.isError (createDoseGrid dosePlane [|10.;10.;17.|] frames))
