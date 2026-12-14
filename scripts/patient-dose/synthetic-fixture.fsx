#r "nuget: fo-dicom, 5.2.6"

open System
open System.IO
open FellowOakDicom
open FellowOakDicom.Imaging
open FellowOakDicom.IO.Buffer

/// Generates a new synthetic DICOM identity.
let uid () = DicomUID.Generate().UID

let study = uid ()
let frame = uid ()
let ctSeries = uid ()
let ctClass = "1.2.840.10008.5.1.4.1.1.2"
let rsClass = "1.2.840.10008.5.1.4.1.1.481.3"
let rdClass = "1.2.840.10008.5.1.4.1.1.481.2"
let ctInstances = Array.init 5 (fun _ -> uid ())

/// Writes one string-valued DICOM element.
let put (dataset: DicomDataset) tag (value: string) =
    dataset.AddOrUpdate<string>(tag,value) |> ignore

/// Writes one sequence with explicitly supplied child datasets.
let sequence (dataset: DicomDataset) tag (children: DicomDataset array) =
    dataset.AddOrUpdate(DicomSequence(tag,children)) |> ignore

/// Constructs a de-identified synthetic instance with a common spatial frame.
let instance sopClass modality series sop =
    let dataset = DicomDataset()
    put dataset DicomTag.SOPClassUID sopClass
    put dataset DicomTag.SOPInstanceUID sop
    put dataset DicomTag.SeriesInstanceUID series
    put dataset DicomTag.StudyInstanceUID study
    put dataset DicomTag.FrameOfReferenceUID frame
    put dataset DicomTag.PatientName "SYNTHETIC^TEST"
    put dataset DicomTag.PatientID "SYNTHETIC-TSEBT"
    put dataset DicomTag.PatientBirthDate ""
    put dataset DicomTag.PatientSex ""
    put dataset DicomTag.Modality modality
    put dataset DicomTag.StudyDate "20000101"
    put dataset DicomTag.StudyTime "000000"
    put dataset DicomTag.StudyID "1"
    put dataset DicomTag.AccessionNumber ""
    put dataset DicomTag.ReferringPhysicianName ""
    put dataset DicomTag.SeriesNumber "1"
    put dataset DicomTag.Manufacturer "Synthetic research fixture"
    dataset

/// Describes a small axial grid with 1 mm in-plane sampling.
let plane (dataset: DicomDataset) z =
    dataset.AddOrUpdate<float>(DicomTag.ImageOrientationPatient,[|1.;0.;0.;0.;1.;0.|]) |> ignore
    dataset.AddOrUpdate<float>(DicomTag.ImagePositionPatient,[|-4.;-4.;z|]) |> ignore
    dataset.AddOrUpdate<float>(DicomTag.PixelSpacing,[|1.;1.|]) |> ignore
    dataset.AddOrUpdate<uint16>(DicomTag.Rows,9us) |> ignore
    dataset.AddOrUpdate<uint16>(DicomTag.Columns,9us) |> ignore
    dataset.AddOrUpdate<uint16>(DicomTag.SamplesPerPixel,1us) |> ignore
    dataset.AddOrUpdate<uint16>(DicomTag.BitsAllocated,16us) |> ignore
    dataset.AddOrUpdate<uint16>(DicomTag.BitsStored,16us) |> ignore
    dataset.AddOrUpdate<uint16>(DicomTag.HighBit,15us) |> ignore
    dataset.AddOrUpdate<uint16>(DicomTag.PixelRepresentation,0us) |> ignore
    put dataset DicomTag.PhotometricInterpretation "MONOCHROME2"

/// Encodes unsigned 16-bit pixel words in little-endian order.
let bytes (values: uint16 array) =
    values |> Array.collect (fun word -> [|byte (word &&& 255us); byte (word >>> 8)|])

/// Adds one native frame to a newly constructed DICOM pixel element.
let addFrame (pixels: DicomPixelData) values =
    pixels.AddFrame(MemoryByteBuffer(bytes values))

/// Writes a synthetic CT slice with a nonuniform, analytically known HU pattern.
let writeCt (directory: string) index =
    let dataset = instance ctClass "CT" ctSeries ctInstances[index]
    plane dataset (float index*2.)
    dataset.AddOrUpdate<string>(DicomTag.ImageType,[|"ORIGINAL";"PRIMARY";"AXIAL"|]) |> ignore
    put dataset DicomTag.InstanceNumber (string (index+1))
    put dataset DicomTag.PatientPosition "HFS"
    put dataset DicomTag.RescaleType "HU"
    put dataset DicomTag.RescaleSlope "1"
    put dataset DicomTag.RescaleIntercept "-1024"
    put dataset DicomTag.SliceThickness "2"
    put dataset DicomTag.SpacingBetweenSlices "2"
    put dataset DicomTag.KVP "120"
    let pixels = DicomPixelData.Create(dataset,true)
    addFrame pixels (Array.init 81 (fun i -> uint16 (1024 + 100*index + i)))
    dataset.Remove(DicomTag.NumberOfFrames) |> ignore
    DicomFile(dataset).Save(Path.Combine(directory,sprintf "CT-%03d.dcm" index))

/// Creates a DICOM image reference to a synthetic CT slice.
let imageReference index =
    let reference = DicomDataset()
    put reference DicomTag.ReferencedSOPClassUID ctClass
    put reference DicomTag.ReferencedSOPInstanceUID ctInstances[index]
    reference

/// Creates a rectangular contour with explicit image references.
let rectangle index radius kind =
    let contour = DicomDataset()
    put contour DicomTag.ContourGeometricType kind
    put contour DicomTag.NumberOfContourPoints "4"
    let z = float index*2.
    contour.AddOrUpdate<float>(DicomTag.ContourData,
        [|-radius;-radius;z;radius;-radius;z;radius;radius;z;-radius;radius;z|]) |> ignore
    sequence contour DicomTag.ContourImageSequence [|imageReference index|]
    contour

/// Creates one named ROI definition in the selected spatial frame.
let roi number name =
    let dataset = DicomDataset()
    put dataset DicomTag.ROINumber (string number)
    put dataset DicomTag.ROIName name
    put dataset DicomTag.ReferencedFrameOfReferenceUID frame
    put dataset DicomTag.ROIGenerationAlgorithm "MANUAL"
    dataset

/// Creates the contour sequence associated with one ROI number.
let roiContour number (contours: DicomDataset array) =
    let dataset = DicomDataset()
    put dataset DicomTag.ReferencedROINumber (string number)
    sequence dataset DicomTag.ContourSequence contours
    dataset

/// Creates a synthetic ROI observation.
let observation number interpretedType =
    let dataset = DicomDataset()
    put dataset DicomTag.ObservationNumber (string number)
    put dataset DicomTag.ReferencedROINumber (string number)
    put dataset DicomTag.RTROIInterpretedType interpretedType
    put dataset DicomTag.ROIInterpreter ""
    dataset

/// Writes a body and an XOR shell on three of the five CT planes.
let writeStructure (path: string) =
    let dataset = instance rsClass "RTSTRUCT" (uid ()) (uid ())
    put dataset DicomTag.StructureSetLabel "SYNTHETIC"
    put dataset DicomTag.StructureSetDate "20000101"
    put dataset DicomTag.StructureSetTime "000000"
    let referencedSeries = DicomDataset()
    put referencedSeries DicomTag.SeriesInstanceUID ctSeries
    sequence referencedSeries DicomTag.ContourImageSequence (Array.init 5 imageReference)
    let referencedStudy = DicomDataset()
    put referencedStudy DicomTag.ReferencedSOPClassUID "1.2.840.10008.3.1.2.3.1"
    put referencedStudy DicomTag.ReferencedSOPInstanceUID study
    sequence referencedStudy DicomTag.RTReferencedSeriesSequence [|referencedSeries|]
    let referencedFrame = DicomDataset()
    put referencedFrame DicomTag.FrameOfReferenceUID frame
    sequence referencedFrame DicomTag.RTReferencedStudySequence [|referencedStudy|]
    sequence dataset DicomTag.ReferencedFrameOfReferenceSequence [|referencedFrame|]
    sequence dataset DicomTag.StructureSetROISequence [|roi 1 "BodyTrunc";roi 2 "SyntheticShell"|]
    let body = [|for i in 1..3 -> rectangle i 2.5 "CLOSED_PLANAR"|]
    let shell = [|for i in 1..3 do
                      yield rectangle i 2.5 "CLOSEDPLANAR_XOR"
                      yield rectangle i 1.5 "CLOSEDPLANAR_XOR"|]
    sequence dataset DicomTag.ROIContourSequence [|roiContour 1 body;roiContour 2 shell|]
    sequence dataset DicomTag.RTROIObservationsSequence [|observation 1 "EXTERNAL";observation 2 "CONTROL"|]
    DicomFile(dataset).Save(path)

/// Writes a synthetic physical dose grid with known linear dose: 2 + 0.01x + 0.02y + 0.03z Gy.
let writeDose (path: string) =
    let dataset = instance rdClass "RTDOSE" (uid ()) (uid ())
    plane dataset 0.
    put dataset DicomTag.DoseUnits "GY"
    put dataset DicomTag.DoseType "PHYSICAL"
    put dataset DicomTag.DoseSummationType "PLAN"
    put dataset DicomTag.DoseGridScaling "0.001"
    dataset.AddOrUpdate<float>(DicomTag.GridFrameOffsetVector,[|0.;2.;4.;6.;8.|]) |> ignore
    dataset.AddOrUpdate<DicomTag>(DicomTag.FrameIncrementPointer,DicomTag.GridFrameOffsetVector) |> ignore
    // A synthetic plan reference is provided for the PLAN dose-summation declaration.
    let plan = DicomDataset()
    put plan DicomTag.ReferencedSOPClassUID "1.2.840.10008.5.1.4.1.1.481.5"
    put plan DicomTag.ReferencedSOPInstanceUID (uid ())
    sequence dataset DicomTag.ReferencedRTPlanSequence [|plan|]
    let pixels = DicomPixelData.Create(dataset,true)
    for index in 0..4 do
        let z = index*2
        let values = Array.init 81 (fun i ->
            let x = i%9-4
            let y = i/9-4
            uint16 (2000 + 10*x + 20*y + 30*z))
        addFrame pixels values
    DicomFile(dataset).Save(path)

/// Creates a new directory containing only nonpatient analytic test data.
let run () =
    match fsi.CommandLineArgs |> Array.skip 1 |> Array.filter ((<>) "--") |> Array.toList with
    | [output] ->
        let root = Path.GetFullPath output
        if Directory.Exists root || File.Exists root then failwith "Choose a new synthetic fixture directory."
        let ctFolder = Path.Combine(root,"CT")
        Directory.CreateDirectory ctFolder |> ignore
        for index in 0..4 do writeCt ctFolder index
        writeStructure (Path.Combine(root,"RS.dcm"))
        writeDose (Path.Combine(root,"RD.dcm"))
        printfn "Synthetic fixture: %s" root
    | _ -> failwith "Usage: synthetic-fixture.fsx -- <new output folder>"

try run () with ex ->
    eprintfn "%s" ex.Message
    Environment.ExitCode <- 1
