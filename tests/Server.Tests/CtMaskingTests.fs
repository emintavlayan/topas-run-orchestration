module Server.Tests.CtMaskingTests

open Xunit
open CtMasking
open Server.Tests.TestHelpers

/// Constructs a conventional unsigned CT encoding with -1024 intercept.
let private unsignedCt = { BitsStored = 12; Signed = false; Slope = 1.; Intercept = -1024. }

/// Encodes a sequence of stored words for synthetic tests.
let private bytes (words: uint16 array) =
    words |> Array.collect (fun word -> [|byte (word &&& 255us); byte (word >>> 8)|])

/// Checks exact air encoding and byte-for-byte preservation of retained tissue.
[<Fact>]
let ``Heterogeneous masking preserves the original body pixel words`` () =
    let original = bytes [|0us;1024us;1924us;500us|]
    let frame = assertOk (maskFrame unsignedCt PreserveInsideBody [|false;true;true;false|] original)
    Assert.Equal<byte>(bytes [|24us;1024us;1924us;24us|], frame.Bytes)
    Assert.Equal<byte>(bytes [|0us;1024us;1924us;500us|], original)
    Assert.Equal(2,frame.InsideCount)
    Assert.Equal(2,frame.OutsideCount)

/// Checks the controlled zero-HU comparison mode and fully empty body planes.
[<Fact>]
let ``Zero HU comparison and empty planes preserve the CT encoding`` () =
    let original = bytes [|0us;1924us|]
    let uniform = assertOk (maskFrame unsignedCt ReplaceInsideWithZeroHu [|false;true|] original)
    Assert.Equal<byte>(bytes [|24us;1024us|],uniform.Bytes)
    let air = assertOk (maskFrame unsignedCt PreserveInsideBody [|false;false|] original)
    Assert.Equal<byte>(bytes [|24us;24us|],air.Bytes)

/// Checks negative signed 12-bit stored values and rejects nonrepresentable target HU.
[<Fact>]
let ``Signed pixels and rescale are handled without silent clipping`` () =
    let signed = { BitsStored = 12; Signed = true; Slope = 1.; Intercept = 0. }
    let frame = assertOk (maskFrame signed PreserveInsideBody [|false;true|] (bytes [|0us;4095us|]))
    Assert.Equal<byte>(bytes [|64536us;4095us|],frame.Bytes)
    Assert.Equal(-1000,decodeWord signed 64536us)
    Assert.Equal(-1000,decodeWord signed 3096us)
    Assert.True(Result.isError(storedValue {unsignedCt with Slope=7.} (-1000.)))
    Assert.True(Result.isError(storedValue {unsignedCt with Intercept=0.} (-1000.)))
    Assert.True(Result.isError(maskFrame unsignedCt PreserveInsideBody [|true|] [||]))

/// Checks original CT padding is never treated as measured body tissue.
[<Fact>]
let ``Padding within the retained mask is rejected`` () =
    let original = bytes [|0us;100us|]
    Assert.True(Result.isError(checkPadding unsignedCt (Some (0,10)) [|true;false|] original))
    Assert.True(Result.isOk(checkPadding unsignedCt (Some (0,10)) [|false;true|] original))
