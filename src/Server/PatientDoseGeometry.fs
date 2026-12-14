module PatientDoseGeometry

open System

/// Represents a canonical axial LPS pixel-centre grid in millimetres.
type PlaneGrid = {
    X0mm: float
    Y0mm: float
    Dxmm: float
    Dymm: float
    Columns: int
    Rows: int
}

/// Represents supported DICOM contour composition rules.
type ContourComposition = DisjointClosedPlanar | ExclusiveOr

/// Represents a validated dose grid in ascending patient z coordinates.
type DoseGrid = private { Plane: PlaneGrid; Zmm: float array; FramesGy: float array array }

/// Checks dimensions, finite coordinates and positive physical spacing before allocation.
let validPlane (grid: PlaneGrid) =
    grid.Columns > 0 && grid.Columns <= 4096
    && grid.Rows > 0 && grid.Rows <= 4096
    && grid.Dxmm > 0. && grid.Dymm > 0.
    && ([|grid.X0mm; grid.Y0mm; grid.Dxmm; grid.Dymm;
          grid.X0mm + float grid.Columns * grid.Dxmm;
          grid.Y0mm + float grid.Rows * grid.Dymm|] |> Array.forall Double.IsFinite)

/// Maps a row-major sample index to its DICOM LPS pixel-centre coordinates.
let position (grid: PlaneGrid) index =
    grid.X0mm + float (index % grid.Columns) * grid.Dxmm,
    grid.Y0mm + float (index / grid.Columns) * grid.Dymm

/// Rasterises planar contours using half-open scanline crossings and CT voxel-centre inclusion.
let rasterize (grid: PlaneGrid) composition (polygons: (float * float) array array) =
    if not (validPlane grid) then Error "Invalid CT plane geometry."
    else
        let minX = grid.X0mm - grid.Dxmm / 2.
        let minY = grid.Y0mm - grid.Dymm / 2.
        let maxX = minX + float grid.Columns * grid.Dxmm
        let maxY = minY + float grid.Rows * grid.Dymm
        /// Checks contour vertices against the full CT pixel extent.
        let outside (x,y) =
            not (Double.IsFinite x && Double.IsFinite y)
            || x < minX - 0.001 || x > maxX + 0.001
            || y < minY - 0.001 || y > maxY + 0.001
        if polygons |> Array.exists (fun polygon -> polygon.Length < 3 || Array.exists outside polygon) then
            Error "Contour is invalid or extends outside the CT field of view."
        else
            let mask = Array.zeroCreate<bool> (grid.Columns * grid.Rows)
            let mutable failure = None
            for polygon in polygons do
                let lowY = polygon |> Array.minBy snd |> snd
                let highY = polygon |> Array.maxBy snd |> snd
                for row in 0 .. grid.Rows - 1 do
                    let y = grid.Y0mm + float row * grid.Dymm
                    if y >= lowY && y < highY && Option.isNone failure then
                        let crossings =
                            [| for vertex in 0 .. polygon.Length - 1 do
                                   let x1,y1 = polygon[vertex]
                                   let x2,y2 = polygon[(vertex + 1) % polygon.Length]
                                   if (y1 > y) <> (y2 > y) then
                                       yield x1 + (y-y1) * (x2-x1) / (y2-y1) |]
                            |> Array.sort
                        if crossings.Length % 2 <> 0 then
                            failure <- Some "Contour has an unpaired scanline crossing."
                        else
                            for pair in 0 .. crossings.Length / 2 - 1 do
                                let first = max 0 (int (ceil ((crossings[2*pair]-grid.X0mm)/grid.Dxmm)))
                                let last = min (grid.Columns-1) (int (ceil ((crossings[2*pair+1]-grid.X0mm)/grid.Dxmm))-1)
                                for column in first .. last do
                                    let index = row * grid.Columns + column
                                    match composition with
                                    | ExclusiveOr -> mask[index] <- not mask[index]
                                    | DisjointClosedPlanar ->
                                        if mask[index] then
                                            failure <- Some "Overlapping CLOSED_PLANAR contours are ambiguous; verify contour topology or export explicit XOR."
                                        mask[index] <- true
            match failure with
            | Some message -> Error message
            | None -> Ok mask

/// Computes the area-weighted centre of the retained cross-section on a uniform CT plane.
let centre (grid: PlaneGrid) (mask: bool array) =
    if not (validPlane grid) || mask.Length <> grid.Columns * grid.Rows then Error "Body mask does not match CT plane."
    else
        let mutable xSum = 0.
        let mutable ySum = 0.
        let mutable count = 0
        for index in 0 .. mask.Length - 1 do
            if mask[index] then
                let x,y = position grid index
                xSum <- xSum + x
                ySum <- ySum + y
                count <- count + 1
        if count = 0 then Error "Empty body cross-section."
        else Ok (xSum / float count, ySum / float count)

/// Validates an ascending dose grid and rejects negative, nonfinite or incomplete frames.
let createDoseGrid plane (z: float array) (frames: float array array) =
    if not (validPlane plane) then Error "Invalid dose plane geometry."
    elif z.Length = 0 || frames.Length <> z.Length then Error "Dose frame count does not match z coordinates."
    elif not (Array.forall Double.IsFinite z) || (z |> Array.pairwise |> Array.exists (fun (a,b) -> b <= a)) then
        Error "Dose frame coordinates must be finite and strictly increasing."
    elif frames |> Array.exists (fun frame ->
        frame.Length <> plane.Columns * plane.Rows
        || (frame |> Array.exists (fun dose -> not (Double.IsFinite dose) || dose < 0.))) then
        Error "Dose contains invalid or incomplete frames."
    else Ok { Plane = plane; Zmm = z; FramesGy = frames }

/// Brackets a coordinate in a uniform axis without extrapolating beyond its outer sample centres.
let private uniformBracket origin spacing count value =
    let coordinate = (value-origin)/spacing
    if not (Double.IsFinite coordinate) || coordinate < -0.0000001 || coordinate > float (count-1)+0.0000001 then None
    else
        let bounded = max 0. (min (float (count-1)) coordinate)
        let lower = int (floor bounded)
        Some (lower, min (count-1) (lower+1), bounded-float lower)

/// Brackets a coordinate in a possibly nonuniform ascending axial dose frame vector.
let private axialBracket (planes: float array) value =
    let last = planes.Length - 1
    if not (Double.IsFinite value) || value < planes[0]-0.000001 || value > planes[last]+0.000001 then None
    else
        let bounded = max planes[0] (min planes[last] value)
        let index = System.Array.BinarySearch<float>(planes, bounded)
        if index >= 0 then Some (index,index,0.)
        else
            let upper = -index-1
            let lower = upper-1
            Some (lower,upper,(bounded-planes[lower])/(planes[upper]-planes[lower]))

/// Returns the trilinearly interpolated physical dose at one LPS coordinate, or None outside the grid.
let tryDoseAt (grid: DoseGrid) (x,y,z) =
    let plane = grid.Plane
    match uniformBracket plane.X0mm plane.Dxmm plane.Columns x,
          uniformBracket plane.Y0mm plane.Dymm plane.Rows y,
          axialBracket grid.Zmm z with
    | Some (x0,x1,tx), Some (y0,y1,ty), Some (z0,z1,tz) ->
        /// Interpolates between two sample centres along one axis.
        let lerp a b t = a*(1.-t)+b*t
        /// Interpolates within a row-major dose plane.
        let inPlane frame =
            let values = grid.FramesGy[frame]
            let a = lerp values[y0*plane.Columns+x0] values[y0*plane.Columns+x1] tx
            let b = lerp values[y1*plane.Columns+x0] values[y1*plane.Columns+x1] tx
            lerp a b ty
        Some (lerp (inPlane z0) (inPlane z1) tz)
    | _ -> None
