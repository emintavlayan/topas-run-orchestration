module CtMasking

open System
open FsToolkit.ErrorHandling

/// Represents native CT stored-pixel interpretation with a linear HU rescale.
type CtEncoding = {
    BitsStored: int
    Signed: bool
    Slope: float
    Intercept: float
}

/// Represents the chosen density model, not the Geant4 material mapping.
type CtPreparation =
    | PreserveInsideBody
    | ReplaceInsideWithZeroHu

/// Represents a transformed frame and a count of retained and replaced samples.
type MaskedFrame = {
    Bytes: byte array
    InsideCount: int
    OutsideCount: int
}

/// Checks the supported 16-bit CT stored-pixel encoding and finite HU rescale.
let private validEncoding encoding =
    encoding.BitsStored >= 2 && encoding.BitsStored <= 16
    && Double.IsFinite encoding.Slope && encoding.Slope > 0.
    && Double.IsFinite encoding.Intercept

/// Converts an exact target HU to a representable stored value, rejecting silent rounding or clipping.
let storedValue encoding (hu: float) = result {
    do! Result.requireTrue "Unsupported CT stored-pixel encoding." (validEncoding encoding)
    let raw = (hu - encoding.Intercept) / encoding.Slope
    let rounded = Math.Round raw
    let minimum, maximum =
        if encoding.Signed then
            let limit = 1 <<< (encoding.BitsStored - 1)
            -limit, limit - 1
        else
            0, (1 <<< encoding.BitsStored) - 1
    do! Result.requireTrue "Target HU is not representable in the original CT encoding." (
        Double.IsFinite raw && rounded >= float minimum && rounded <= float maximum
        && abs (rounded * encoding.Slope + encoding.Intercept - hu) <= 0.000001)
    return int rounded
}

/// Interprets a 16-bit little-endian stored word using the declared number of significant bits.
let decodeWord encoding (word: uint16) =
    let mask = (1 <<< encoding.BitsStored) - 1
    let value = int word &&& mask
    if encoding.Signed && (value &&& (1 <<< (encoding.BitsStored - 1))) <> 0 then
        value - (1 <<< encoding.BitsStored)
    else value

/// Encodes a stored sample into its declared significant bits in a 16-bit word.
let private encodeWord encoding stored =
    // Sign-extend negative stored values into unused high bits for native signed readers.
    uint16 (stored &&& 0xFFFF)

/// Preserves retained original pixel bytes or assigns 0 HU; outside voxels receive exactly -1000 HU.
let maskFrame encoding preparation (inside: bool array) (original: byte array) : Result<MaskedFrame, string> = result {
    do! Result.requireTrue "CT frame length differs from mask dimensions." (
        inside.Length > 0 && int64 original.Length = 2L * int64 inside.Length)
    let! air = storedValue encoding -1000.
    let! water =
        match preparation with
        | PreserveInsideBody -> Ok None
        | ReplaceInsideWithZeroHu -> storedValue encoding 0. |> Result.map Some
    let bytes = Array.copy original
    let mutable retained = 0
    for i in 0 .. inside.Length - 1 do
        let replacement =
            if inside[i] then
                retained <- retained + 1
                water
            else Some air
        match replacement with
        | None -> ()
        | Some stored ->
            let word = encodeWord encoding stored
            bytes[2*i] <- byte (word &&& 0xFFus)
            bytes[2*i+1] <- byte (word >>> 8)
    return { Bytes = bytes; InsideCount = retained; OutsideCount = inside.Length - retained }
}

/// Rejects retained CT pixels that were declared as padding rather than measured tissue.
let checkPadding encoding (padding: (int * int) option) (inside: bool array) (original: byte array) = result {
    do! Result.requireTrue "Unsupported CT stored-pixel encoding." (validEncoding encoding)
    do! Result.requireTrue "CT frame length differs from mask dimensions." (
        inside.Length > 0 && int64 original.Length = 2L * int64 inside.Length)
    match padding with
    | None -> return ()
    | Some (a,b) ->
        let low, high = min a b, max a b
        let mutable invalid = false
        let mutable index = 0
        while index < inside.Length && not invalid do
            if inside[index] then
                let word = uint16 original[2*index] ||| (uint16 original[2*index+1] <<< 8)
                let stored = decodeWord encoding word
                invalid <- stored >= low && stored <= high
            index <- index + 1
        do! Result.requireTrue "Body mask contains original DICOM pixel padding." (not invalid)
        return ()
}
