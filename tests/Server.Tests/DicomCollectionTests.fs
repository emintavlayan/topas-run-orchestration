module Server.Tests.DicomCollectionTests

open System
open System.IO
open System.Globalization
open FellowOakDicom
open FellowOakDicom.Imaging
open FellowOakDicom.IO.Buffer
open Microsoft.Data.Sqlite
open Xunit
open Shared
open Server.Tests.TestHelpers

/// Represents synthetic identifiers shared by related fixture instances.
type private Identity = { Study: string; Frame: string; Series: string }

/// Generates a synthetic DICOM identity without patient data.
let private uid () = DicomUID.Generate().UID

/// Generates a synthetic study, frame and series.
let private identity () = { Study=uid (); Frame=uid (); Series=uid () }

/// Writes a DICOM string element.
let private put (dataset: DicomDataset) tag (value:string) =
    dataset.AddOrUpdate<string>(tag,value) |> ignore

/// Writes a DICOM sequence element.
let private sequence (dataset: DicomDataset) tag (children: DicomDataset array) =
    dataset.AddOrUpdate(DicomSequence(tag,children)) |> ignore

/// Creates one synthetic instance in the specified study and spatial frame.
let private instance (id: Identity) sopClass modality sop =
    let d = DicomDataset()
    put d DicomTag.PatientID "SYNTHETIC"
    put d DicomTag.PatientName "SYNTHETIC^TEST"
    put d DicomTag.StudyInstanceUID id.Study
    put d DicomTag.FrameOfReferenceUID id.Frame
    put d DicomTag.SeriesInstanceUID id.Series
    put d DicomTag.SOPClassUID sopClass
    put d DicomTag.SOPInstanceUID sop
    put d DicomTag.Modality modality
    d

/// Writes a two-frame native TOPAS-style dose with an independently specified integer scale.
let private writeDose (path:string) (id: Identity) sop (originX:float) (scale:float) (bits:int) (values: uint32 array) =
    let d = instance id "1.2.840.10008.5.1.4.1.1.481.2" "RTDOSE" sop
    put d DicomTag.DoseUnits "GY"
    put d DicomTag.DoseGridScaling (scale.ToString("G9",CultureInfo.InvariantCulture))
    put d DicomTag.PhotometricInterpretation "MONOCHROME2"
    d.AddOrUpdate<float>(DicomTag.ImagePositionPatient,[|originX;0.;-5.|]) |> ignore
    d.AddOrUpdate<float>(DicomTag.ImageOrientationPatient,[|1.;0.;0.;0.;1.;0.|]) |> ignore
    d.AddOrUpdate<float>(DicomTag.PixelSpacing,[|5.;5.|]) |> ignore
    d.AddOrUpdate<float>(DicomTag.GridFrameOffsetVector,[|0.;5.|]) |> ignore
    d.AddOrUpdate<uint16>(DicomTag.Rows,2us) |> ignore
    d.AddOrUpdate<uint16>(DicomTag.Columns,2us) |> ignore
    d.AddOrUpdate<uint16>(DicomTag.SamplesPerPixel,1us) |> ignore
    d.AddOrUpdate<uint16>(DicomTag.BitsAllocated,uint16 bits) |> ignore
    d.AddOrUpdate<uint16>(DicomTag.BitsStored,uint16 bits) |> ignore
    d.AddOrUpdate<uint16>(DicomTag.HighBit,uint16(bits-1)) |> ignore
    d.AddOrUpdate<uint16>(DicomTag.PixelRepresentation,0us) |> ignore
    let pixels = DicomPixelData.Create(d,true)
    for frame in 0..1 do
        let bytes =
            values[frame*4..frame*4+3]
            |> Array.collect (fun word ->
                if bits=16 then BitConverter.GetBytes(uint16 word)
                else BitConverter.GetBytes word)
        pixels.AddFrame(MemoryByteBuffer(bytes))
    DicomFile(d).Save(path)

/// Runs a test in a disposable synthetic-only directory.
let private withFolder test =
    let folder = Path.Combine(Path.GetTempPath(),"topas-dicom-test-"+Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory folder |> ignore
    try test folder
    finally cleanupTestDirectory folder

/// Checks two numerical values against an explicit error tolerance.
let private close expected actual tolerance =
    Assert.True(abs(expected-actual) <= tolerance,sprintf "Expected %.17g, obtained %.17g" expected actual)

/// Tests independent scaling, mixed bit depths and new UID round-trip.
[<Fact>]
let rawMergeRoundTrip () =
    withFolder (fun folder ->
        let id = identity ()
        let a,b = Path.Combine(folder,"a.dcm"),Path.Combine(folder,"b.dcm")
        let output = Path.Combine(folder,"sum.dcm")
        let sopA,sopB = uid (),uid ()
        writeDose a id sopA 0. 0.001 16 [|0u;1200u;10u;30u;5u;7u;2u;4u|]
        writeDose b id sopB 0. 0.0004 32 [|0u;2000u;50u;25u;10u;5u;10u;3u|]
        let sum = assertOk (RawDose.merge [b;a])
        let expected = [|0.;2.;0.03;0.04;0.009;0.009;0.006;0.0052|]
        Array.iter2 (fun x y -> close x y 1e-12) expected sum.ValuesGy
        assertOk (RawDose.writeRaw a output sum)
        let decoded = assertOk (RawDose.read output)
        Array.iter2 (fun x y -> close x y 1e-8) expected decoded.ValuesGy
        Assert.True(sopA <> decoded.InstanceUid)
        Assert.True(sopB <> decoded.InstanceUid)
        let file = DicomFile.Open output
        Assert.Equal(decoded.InstanceUid,file.FileMetaInfo.MediaStorageSOPInstanceUID.UID)
        Assert.Equal(32us,file.Dataset.GetSingleValue<uint16>(DicomTag.BitsAllocated))
        Assert.False(file.Dataset.Contains DicomTag.ReferencedRTPlanSequence)
        Assert.False(file.Dataset.Contains DicomTag.DoseSummationType)
        Assert.True(file.Dataset.GetSingleValue<string>(DicomTag.DoseGridScaling).Length <= 16)
        assertError (RawDose.writeRaw a output sum) |> ignore
        Assert.Equal(sopA,(assertOk(RawDose.read a)).InstanceUid))

/// Tests duplicate inputs and incompatible spatial identities.
[<Fact>]
let incompatibleDoseRejected () =
    withFolder (fun folder ->
        let id = identity ()
        let a,b,c,d = Path.Combine(folder,"a.dcm"),Path.Combine(folder,"b.dcm"),Path.Combine(folder,"c.dcm"),Path.Combine(folder,"d.dcm")
        let sop = uid ()
        let values = Array.create 8 10u
        writeDose a id sop 0. 1. 16 values
        writeDose b id sop 0. 2. 16 values
        writeDose c id (uid ()) 0.5 1. 16 values
        writeDose d {id with Frame=uid ()} (uid ()) 0. 1. 16 values
        assertError (RawDose.merge []) |> ignore
        assertError (RawDose.merge [a;a]) |> ignore
        assertError (RawDose.merge [a;b]) |> ignore
        assertError (RawDose.merge [a;c]) |> ignore
        assertError (RawDose.merge [a;d]) |> ignore
        Assert.Equal(8,(assertOk(RawDose.merge [a])).ValuesGy.Length))

/// Tests a zero-dose grid without dividing by the maximum.
[<Fact>]
let zeroDoseRoundTrip () =
    withFolder (fun folder ->
        let path = Path.Combine(folder,"zero.dcm")
        let output = Path.Combine(folder,"sum.dcm")
        writeDose path (identity ()) (uid ()) 0. 1. 32 (Array.zeroCreate<uint32> 8)
        let sum = assertOk (RawDose.merge [path])
        assertOk (RawDose.writeRaw path output sum)
        Assert.True((assertOk(RawDose.read output)).ValuesGy |> Array.forall ((=) 0.)))

/// Tests refusal of clinical plan dose and truncated native pixel data.
[<Fact>]
let nonRawOrTruncatedDoseRejected () =
    withFolder (fun folder ->
        let path = Path.Combine(folder,"native.dcm")
        let planDose = Path.Combine(folder,"plan.dcm")
        let truncated = Path.Combine(folder,"truncated.dcm")
        writeDose path (identity ()) (uid ()) 0. 1. 32 (Array.create 8 100u)
        let file = DicomFile.Open path
        put file.Dataset DicomTag.DoseSummationType "PLAN"
        file.Save planDose
        assertError (RawDose.read planDose) |> ignore
        let bytes = File.ReadAllBytes path
        File.WriteAllBytes(truncated,bytes[0..bytes.Length-9])
        assertError (RawDose.read truncated) |> ignore)

/// Creates an explicit synthetic SOP reference.
let private reference sopClass sop =
    let d = DicomDataset()
    put d DicomTag.ReferencedSOPClassUID sopClass
    put d DicomTag.ReferencedSOPInstanceUID sop
    d

/// Tests missing CT, wrong structure and approved plan references.
[<Fact>]
let eclipseReferenceValidation () =
    let id = identity ()
    let ctClass,rsClass,rpClass = "1.2.840.10008.5.1.4.1.1.2","1.2.840.10008.5.1.4.1.1.481.3","1.2.840.10008.5.1.4.1.1.481.5"
    let ctA,ctB,ctC = uid (),uid (),uid ()
    let ct = [instance id ctClass "CT" ctA;instance id ctClass "CT" ctB]
    let rsUid,rpUid = uid (),uid ()
    let rs = instance {id with Series=uid ()} rsClass "RTSTRUCT" rsUid
    let rp = instance {id with Series=uid ()} rpClass "RTPLAN" rpUid
    let frame,study,series = DicomDataset(),DicomDataset(),DicomDataset()
    put frame DicomTag.FrameOfReferenceUID id.Frame
    put series DicomTag.SeriesInstanceUID id.Series
    sequence series DicomTag.ContourImageSequence [|reference ctClass ctA;reference ctClass ctB|]
    sequence study DicomTag.RTReferencedSeriesSequence [|series|]
    sequence frame DicomTag.RTReferencedStudySequence [|study|]
    sequence rs DicomTag.ReferencedFrameOfReferenceSequence [|frame|]
    sequence rs DicomTag.ROIContourSequence [||]
    put rp DicomTag.ApprovalStatus "UNAPPROVED"
    put rp DicomTag.RTPlanGeometry "PATIENT"
    sequence rp DicomTag.ReferencedStructureSetSequence [|reference rsClass rsUid|]
    let chain = assertOk (EclipseReferences.validate ct rs rp)
    Assert.Equal(rpUid,chain.PlanUid)
    sequence series DicomTag.ContourImageSequence [|reference ctClass ctA;reference ctClass ctC|]
    assertError (EclipseReferences.validate ct rs rp) |> ignore
    sequence series DicomTag.ContourImageSequence [|reference ctClass ctA;reference ctClass ctB|]
    sequence rp DicomTag.ReferencedStructureSetSequence [|reference rsClass (uid ())|]
    assertError (EclipseReferences.validate ct rs rp) |> ignore
    sequence rp DicomTag.ReferencedStructureSetSequence [|reference rsClass rsUid|]
    put rp DicomTag.ApprovalStatus "APPROVED"
    assertError (EclipseReferences.validate ct rs rp) |> ignore

/// Constructs a generated input using the existing patient-dose template contract.
let private input (seed:string) (output:string) =
    String.concat "\n" [
        "i:Ts/Seed = "+seed
        "s:So/Beam/PhaseSpaceFileName = \"ps.IAEAphsp\""
        "s:Sc/PatientDose/Quantity = \"DoseToMedium\""
        "s:Sc/PatientDose/Component = \"Patient/RTDoseGrid\""
        "s:Sc/PatientDose/ReferencedDicomPatient = \"Patient\""
        "sv:Sc/PatientDose/Report = 1 \"Sum\""
        "s:Sc/PatientDose/OutputType = \"DICOM\""
        "s:Sc/PatientDose/OutputFile = \""+output+"_patientdose\""
    ]

/// Represents a synthetic successful TOPAS timing footer.
let private footer =
    "Elapsed times:\nParameter Reading: 1\nInitialization: 2\nExecution: 3\nFinalization: 4\nTotal: 10\n"

/// Tests end-to-end registered partial collection and immutable snapshots.
[<Fact>]
let registeredPartialCollection () =
    withFolder (fun root ->
        let settings = buildSettings root
        assertOk (Bootstrap.ensureRootFolders settings) |> ignore
        assertOk (SqliteInit.initialize settings) |> ignore
        let seedBase = "1001"
        /// Creates one registered synthetic run input.
        let makeRow node =
            let seed = seedBase+node
            let run = GeneratePlanning.buildRunId "01" seed
            let inputPath = GeneratePlanning.buildInputFilePath settings seedBase seed "01"
            let output = GeneratePlanning.buildOutputFilePath settings seedBase run
            Directory.CreateDirectory(Path.GetDirectoryName inputPath) |> ignore
            Directory.CreateDirectory(Path.GetDirectoryName output) |> ignore
            File.WriteAllText(inputPath,input seed output)
            run,"01",node,inputPath,output
        let a,b = makeRow "1",makeRow "2"
        let runA,_,_,_,outA = a
        let runB,_,_,inputB,outB = b
        let cs = SqliteConnectionStringBuilder()
        cs.DataSource <- Path.Combine(root,"database","app.db")
        do
            use conn = new SqliteConnection(cs.ConnectionString)
            conn.Open()
            seedGeneratedBatch conn seedBase [a;b]
        let id = identity ()
        writeDose (outA+"_patientdose.dcm") id (uid ()) 0. 0.01 16 (Array.create 8 100u)
        File.WriteAllText(outA+".log",footer)
        let preview = assertOk (CollectDicomOperation.preview settings seedBase)
        let ready = preview.Runs |> List.filter _.Ready |> List.map _.RunId
        Assert.Equal<string list>([runA],ready)
        let request = {
            SeedBase=seedBase; RunIds=ready; RequireComplete=false; ConfirmUnchangedInputs=true
        }
        assertError (CollectDicomOperation.collect settings {request with RequireComplete=true}) |> ignore
        assertError (CollectDicomOperation.collect settings {request with ConfirmUnchangedInputs=false}) |> ignore
        writeDose (outB+"_patientdose.dcm") id (uid ()) 0. 0.02 32 (Array.create 8 100u)
        File.WriteAllText(outB+".log",footer)
        let partial = assertOk (CollectDicomOperation.collect settings request)
        Assert.Equal(1,partial.CollectedRunCount)
        Assert.Equal(2,partial.ExpectedRunCount)
        close 1. partial.MaximumRawGy 1e-12
        Assert.True(File.Exists partial.ManifestPath)
        let fullRequest = {request with RunIds=[runA;runB]; RequireComplete=true}
        let full = assertOk (CollectDicomOperation.collect settings fullRequest)
        Assert.Equal(2,full.CollectedRunCount)
        close 3. full.MaximumRawGy 1e-12
        Assert.True(partial.OutputFolder <> full.OutputFolder)
        Assert.True(File.Exists partial.DosePath)
        assertError (CollectDicomOperation.collect settings {request with RunIds=[runA;runA]}) |> ignore
        File.AppendAllText(inputB,"\nd:Ge/Patient/RotZ = 10 deg")
        assertError (CollectDicomOperation.collect settings fullRequest) |> ignore)


/// Verifies both aggregation directions and the total from an explicit single-node or complete selection.
[<Fact>]
let bothGroupingDirections () =
    withFolder (fun root ->
        let settings = buildSettings root
        assertOk (Bootstrap.ensureRootFolders settings) |> ignore
        assertOk (SqliteInit.initialize settings) |> ignore
        let seedBase = "1001"
        /// Creates one registered input with the corresponding distinct PHSP source.
        let makeRow phase node =
            let seed = seedBase+node
            let run = GeneratePlanning.buildRunId phase seed
            let inputPath = GeneratePlanning.buildInputFilePath settings seedBase seed phase
            let output = GeneratePlanning.buildOutputFilePath settings seedBase run
            Directory.CreateDirectory(Path.GetDirectoryName inputPath) |> ignore
            Directory.CreateDirectory(Path.GetDirectoryName output) |> ignore
            let contents = input seed output
            let source = if phase = "02" then contents.Replace("ps.IAEAphsp","ps02.IAEAphsp") else contents
            File.WriteAllText(inputPath,source)
            run,phase,node,inputPath,output
        let rows = [makeRow "01" "1";makeRow "01" "2";makeRow "02" "1";makeRow "02" "2"]
        do
            use conn = new SqliteConnection("Data Source="+Path.Combine(root,"database","app.db"))
            conn.Open()
            seedGeneratedBatch conn seedBase rows
            use update = conn.CreateCommand()
            update.CommandText <- "UPDATE generated_runs SET phase_space_file = 'ps02.IAEAphsp' WHERE phase_space_index = '02';"
            update.ExecuteNonQuery() |> ignore
        let id = identity ()
        for ((_,_,_,_,output),scale) in List.zip rows [0.01;0.02;0.04;0.08] do
            writeDose (output+"_patientdose.dcm") id (uid ()) 0. scale 32 [|100u;50u;0u;25u;100u;50u;25u;0u|]
            File.WriteAllText(output+".log",footer)
        /// Selects only the runs requested by the operator.
        let request complete selected : DicomCollectRequest = {
            SeedBase=seedBase; RunIds=selected; RequireComplete=complete; ConfirmUnchangedInputs=true
        }
        let nodeOne = rows |> List.choose (fun (run,_,node,_,_) -> if node="1" then Some run else None)
        let partial = assertOk (CollectDicomOperation.collect settings (request false nodeOne))
        Assert.Equal(1,partial.NodeMerges.Length)
        Assert.Equal(2,partial.CollectedRunCount)
        Assert.Equal(2,partial.NodeMerges.Head.SourceRunCount)
        Assert.Equal("1",partial.NodeMerges.Head.NodeDigit)
        let partialNode = assertOk (RawDose.read partial.NodeMerges.Head.DosePath)
        close 5. partialNode.ValuesGy[0] 1e-8
        close 5. partial.MaximumRawGy 1e-12
        Assert.Equal(2,partial.PhaseSpaceMerges.Length)
        for (index,maximum) in ["01",1.;"02",4.] do
            let phase = partial.PhaseSpaceMerges |> List.find (fun item -> item.PhaseSpaceIndex=index)
            Assert.Equal(1,phase.SourceRunCount)
            close maximum phase.MaximumRawGy 1e-12
            close maximum (assertOk (RawDose.read phase.DosePath)).ValuesGy[0] 1e-8
        let full = assertOk (CollectDicomOperation.collect settings (request true (rows |> List.map (fun (run,_,_,_,_) -> run))))
        Assert.Equal(2,full.NodeMerges.Length)
        Assert.Equal(4,full.CollectedRunCount)
        let expected = ["1",5.;"2",10.]
        for (digit,maximum) in expected do
            let node = full.NodeMerges |> List.find (fun item -> item.NodeDigit=digit)
            Assert.Equal(2,node.SourceRunCount)
            Assert.Equal(Path.Combine(full.OutputFolder,"merged-over-phsp","node"+digit.PadLeft(2,'0')+"_merged.dcm"),node.DosePath)
            close maximum node.MaximumRawGy 1e-12
            let decoded = assertOk (RawDose.read node.DosePath)
            close maximum decoded.ValuesGy[0] 1e-8
            close (maximum/2.) decoded.ValuesGy[1] 1e-8
            close 0. decoded.ValuesGy[2] 1e-8
        Assert.Equal(2,full.PhaseSpaceMerges.Length)
        for (index,maximum) in ["01",3.;"02",12.] do
            let phase = full.PhaseSpaceMerges |> List.find (fun item -> item.PhaseSpaceIndex=index)
            Assert.Equal(2,phase.SourceRunCount)
            Assert.Equal(Path.Combine(full.OutputFolder,"merged-over-nodes","phsp"+index+"_merged.dcm"),phase.DosePath)
            close maximum phase.MaximumRawGy 1e-12
            let decoded = assertOk (RawDose.read phase.DosePath)
            close maximum decoded.ValuesGy[0] 1e-8
            close (maximum/2.) decoded.ValuesGy[1] 1e-8
            close 0. decoded.ValuesGy[2] 1e-8
        let total = assertOk (RawDose.read full.DosePath)
        close 15. total.ValuesGy[0] 1e-8
        close 7.5 total.ValuesGy[1] 1e-8
        let json = File.ReadAllText full.ManifestPath
        Assert.Contains("NodeMerges",json)
        Assert.Contains("merged-over-phsp/node01_merged.dcm",json)
        Assert.Contains("merged-over-phsp/node02_merged.dcm",json)
        Assert.Contains("PhaseSpaceMerges",json)
        Assert.Contains("merged-over-nodes/phsp01_merged.dcm",json)
        Assert.Contains("merged-over-nodes/phsp02_merged.dcm",json)
        use manifest = System.Text.Json.JsonDocument.Parse(json)
        let root = manifest.RootElement
        Assert.Equal(2,root.GetProperty("NodeMerges").GetArrayLength())
        Assert.Equal(2,root.GetProperty("PhaseSpaceMerges").GetArrayLength())
        for key in ["NodeMerges";"PhaseSpaceMerges"] do
            for group in root.GetProperty(key).EnumerateArray() do
                let relative = group.GetProperty("RelativeDosePath").GetString()
                let bytes = File.ReadAllBytes(Path.Combine(full.OutputFolder,relative))
                let hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData bytes)
                Assert.Equal(hash,group.GetProperty("DoseSha256").GetString())
                Assert.Equal(2,group.GetProperty("SourceRunIds").GetArrayLength())
        Assert.True(File.Exists partial.DosePath)
        Assert.True(partial.OutputFolder <> full.OutputFolder))

/// Stages two synthetic original CT images and their explicit structure and research-plan references.
let private stageOriginal (folder:string) (id:Identity) =
    Directory.CreateDirectory folder |> ignore
    let ctClass,rsClass,rpClass = "1.2.840.10008.5.1.4.1.1.2","1.2.840.10008.5.1.4.1.1.481.3","1.2.840.10008.5.1.4.1.1.481.5"
    let ctIds = [|uid ();uid ()|]
    for i in 0..1 do
        let d = instance id ctClass "CT" ctIds[i]
        d.AddOrUpdate<float>(DicomTag.ImagePositionPatient,[|0.;0.;-5.+float i*5.|]) |> ignore
        d.AddOrUpdate<float>(DicomTag.ImageOrientationPatient,[|1.;0.;0.;0.;1.;0.|]) |> ignore
        d.AddOrUpdate<float>(DicomTag.PixelSpacing,[|5.;5.|]) |> ignore
        d.AddOrUpdate<uint16>(DicomTag.Rows,2us) |> ignore
        d.AddOrUpdate<uint16>(DicomTag.Columns,2us) |> ignore
        d.AddOrUpdate<uint16>(DicomTag.SamplesPerPixel,1us) |> ignore
        d.AddOrUpdate<uint16>(DicomTag.BitsAllocated,16us) |> ignore
        d.AddOrUpdate<uint16>(DicomTag.BitsStored,16us) |> ignore
        d.AddOrUpdate<uint16>(DicomTag.HighBit,15us) |> ignore
        d.AddOrUpdate<uint16>(DicomTag.PixelRepresentation,0us) |> ignore
        put d DicomTag.PhotometricInterpretation "MONOCHROME2"
        put d DicomTag.RescaleSlope "1"
        put d DicomTag.RescaleIntercept "-1024"
        let pixels = DicomPixelData.Create(d,true)
        pixels.AddFrame(MemoryByteBuffer([|0x4Cuy;0x04uy;0x4Cuy;0x04uy;0x4Cuy;0x04uy;0x4Cuy;0x04uy|]))
        d.Remove DicomTag.NumberOfFrames |> ignore
        DicomFile(d).Save(Path.Combine(folder,sprintf "image-%d.dcm" i))
    let rsUid,rpUid = uid (),uid ()
    let rs = instance {id with Series=uid ()} rsClass "RTSTRUCT" rsUid
    let rp = instance {id with Series=uid ()} rpClass "RTPLAN" rpUid
    let frame,study,series = DicomDataset(),DicomDataset(),DicomDataset()
    put frame DicomTag.FrameOfReferenceUID id.Frame
    put series DicomTag.SeriesInstanceUID id.Series
    sequence series DicomTag.ContourImageSequence (ctIds |> Array.map (reference ctClass))
    sequence study DicomTag.RTReferencedSeriesSequence [|series|]
    sequence frame DicomTag.RTReferencedStudySequence [|study|]
    sequence rs DicomTag.ReferencedFrameOfReferenceSequence [|frame|]
    let roi = DicomDataset()
    put roi DicomTag.ROINumber "1"
    put roi DicomTag.ROIName "BodyTrunc"
    put roi DicomTag.ReferencedFrameOfReferenceUID id.Frame
    sequence rs DicomTag.StructureSetROISequence [|roi|]
    let body = DicomDataset()
    put body DicomTag.ReferencedROINumber "1"
    let contours =
        ctIds |> Array.mapi (fun i ctId ->
            let contour = DicomDataset()
            let z = -5.+float i*5.
            put contour DicomTag.ContourGeometricType "CLOSED_PLANAR"
            put contour DicomTag.NumberOfContourPoints "4"
            contour.AddOrUpdate<float>(DicomTag.ContourData,[|-1.;-1.;z;1.;-1.;z;1.;1.;z;-1.;1.;z|]) |> ignore
            sequence contour DicomTag.ContourImageSequence [|reference ctClass ctId|]
            contour)
    sequence body DicomTag.ContourSequence contours
    sequence rs DicomTag.ROIContourSequence [|body|]
    put rp DicomTag.ApprovalStatus "UNAPPROVED"
    put rp DicomTag.RTPlanGeometry "PATIENT"
    put rp DicomTag.RTPlanLabel "TOPAS_RESEARCH"
    sequence rp DicomTag.ReferencedStructureSetSequence [|reference rsClass rsUid|]
    DicomFile(rs).Save(Path.Combine(folder,"structures.dcm"))
    DicomFile(rp).Save(Path.Combine(folder,"plan.dcm"))
    rpUid

/// Tests original export discovery, complete reference chain, and byte-preserving guarded research export.
[<Fact>]
let originalImportAndResearchExport () =
    withFolder (fun folder ->
        let id = identity ()
        let originalFolder = Path.Combine(folder,"original")
        let planUid = stageOriginal originalFolder id
        let original = assertOk (EclipseDataset.load originalFolder)
        Assert.Equal(2,original.CtPaths.Length)
        close 5. original.CtSpacingMm 1e-12
        Assert.Equal(planUid,original.Chain.PlanUid)
        Assert.True(original.RoiNames = ["BodyTrunc"])
        let raw = Path.Combine(folder,"raw.dcm")
        let exported = Path.Combine(folder,"research.dcm")
        writeDose raw id (uid ()) 0. 0.0001 32 [|0u;1u;2u;3u;4u;5u;6u;7u|]
        let confirmation : EclipseExport.Confirmation = {
            GeometryIndependentlyVerified=true; DedicatedResearchPlan=true
        }
        assertError (EclipseExport.writeResearchCandidate original raw exported {confirmation with GeometryIndependentlyVerified=false}) |> ignore
        assertError (EclipseExport.writeResearchCandidate original raw exported {confirmation with DedicatedResearchPlan=false}) |> ignore
        Assert.False(File.Exists exported)
        assertOk (EclipseExport.writeResearchCandidate original raw exported confirmation)
        let before,after = (DicomFile.Open raw).Dataset,(DicomFile.Open exported).Dataset
        Assert.Equal("PLAN",after.GetSingleValue<string>(DicomTag.DoseSummationType))
        Assert.Equal("PHYSICAL",after.GetSingleValue<string>(DicomTag.DoseType))
        Assert.True(after.Contains DicomTag.OperatorsName)
        Assert.Equal(planUid,after.GetSequence(DicomTag.ReferencedRTPlanSequence).Items[0].GetSingleValue<string>(DicomTag.ReferencedSOPInstanceUID))
        Assert.True(before.GetSingleValue<string>(DicomTag.SOPInstanceUID) <> after.GetSingleValue<string>(DicomTag.SOPInstanceUID))
        Assert.Equal(before.GetSingleValue<float>(DicomTag.DoseGridScaling),after.GetSingleValue<float>(DicomTag.DoseGridScaling))
        for i in 0..1 do
            Assert.True(DicomPixelData.Create(before).GetFrame(i).Data = DicomPixelData.Create(after).GetFrame(i).Data)
        Assert.False(before.Contains DicomTag.ReferencedRTPlanSequence)
        assertError (EclipseExport.writeResearchCandidate original raw exported confirmation) |> ignore
        let wrong = {original with Chain={original.Chain with FrameUid=uid ()}}
        assertError (EclipseExport.writeResearchCandidate wrong raw (Path.Combine(folder,"wrong.dcm")) confirmation) |> ignore
        File.Delete(Path.Combine(originalFolder,"plan.dcm"))
        assertError (EclipseDataset.load originalFolder) |> ignore)


/// Tests the application preparation operation, both HU modes, and immutable source references.
[<Fact>]
let serverPatientPreparation () =
    withFolder (fun root ->
        let settings = buildSettings root
        let folder = Path.Combine(root,"patients","Case001","original")
        let planUid = stageOriginal folder (identity ())
        let originalFiles = Directory.GetFiles folder |> Array.map (fun path -> path,File.ReadAllBytes path)
        let info = assertOk (EclipseCaseOperation.inspect settings "Case001")
        Assert.Equal(2,info.CtSliceCount)
        let request : PreparePatientCtRequest = {
            CaseId="Case001"; BodyRoi="BodyTrunc"; Mode=Heterogeneous; AllowNestedClosedPlanar=false
        }
        let hetero = assertOk (EclipseCaseOperation.prepare settings request)
        let zero = assertOk (EclipseCaseOperation.prepare settings {request with Mode=ZeroHu})
        Assert.True(hetero.DicomFolder <> zero.DicomFolder)
        for prepared,inside in [hetero,1100us;zero,1024us] do
            Assert.Equal(2L,prepared.RetainedVoxels)
            Assert.Equal(6L,prepared.OutsideVoxels)
            close 0.25 prepared.RetainedVolumeCm3 1e-12
            Assert.True(File.Exists prepared.ManifestPath)
            Assert.True(File.ReadAllText(prepared.ManifestPath).Contains(planUid))
            let paths = Directory.GetFiles(prepared.DicomFolder,"CT-*.dcm")
            Assert.Equal(2,paths.Length)
            for path in paths do
                let dataset = (DicomFile.Open path).Dataset
                let bytes = DicomPixelData.Create(dataset).GetFrame(0).Data
                Assert.Equal(inside,BitConverter.ToUInt16(bytes,0))
                for i in 1..3 do
                    Assert.Equal(24us,BitConverter.ToUInt16(bytes,2*i))
            Assert.True(File.Exists(Path.Combine(prepared.DicomFolder,"RS-derived.dcm")))
        for path,bytes in originalFiles do
            Assert.True((bytes = File.ReadAllBytes path))
        assertError (EclipseCaseOperation.prepare settings {request with BodyRoi="Absent"}) |> ignore
        assertError (EclipseCaseOperation.prepare settings {request with CaseId="../Case001"}) |> ignore)
