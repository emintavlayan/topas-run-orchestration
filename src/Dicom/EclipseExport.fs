module EclipseExport

open System
open System.IO
open FellowOakDicom
open FellowOakDicom.Imaging
open FsToolkit.ErrorHandling

/// Represents explicit operator confirmations for an uncalibrated research compatibility export.
type Confirmation = {
    GeometryIndependentlyVerified: bool
    DedicatedResearchPlan: bool
}

/// Reads a required DICOM string.
let private text (dataset: DicomDataset) tag = dataset.GetSingleValue<string>(tag)

/// Writes a DICOM string element.
let private put (dataset: DicomDataset) tag (value:string) =
    dataset.AddOrUpdate<string>(tag,value) |> ignore

/// Compares the spatial geometry, scaling and every pixel byte across two dose objects.
let private sameDose (a: DicomDataset) (b: DicomDataset) =
    let spatial =
        [DicomTag.ImagePositionPatient; DicomTag.ImageOrientationPatient; DicomTag.PixelSpacing;
         DicomTag.GridFrameOffsetVector; DicomTag.DoseGridScaling]
        |> List.forall (fun tag ->
            a.Contains tag = b.Contains tag &&
            (not (a.Contains tag) || a.GetValues<float>(tag) = b.GetValues<float>(tag)))
    let pa,pb = DicomPixelData.Create(a),DicomPixelData.Create(b)
    spatial && pa.Width = pb.Width && pa.Height = pb.Height
    && pa.NumberOfFrames = pb.NumberOfFrames
    && pa.BitsAllocated = pb.BitsAllocated && pa.BitsStored = pb.BitsStored
    && pa.HighBit = pb.HighBit && pa.SamplesPerPixel = pb.SamplesPerPixel
    && a.GetSingleValue<uint16>(DicomTag.PixelRepresentation) = b.GetSingleValue<uint16>(DicomTag.PixelRepresentation)
    && text a DicomTag.PhotometricInterpretation = text b DicomTag.PhotometricInterpretation
    && ([0..pa.NumberOfFrames-1] |> List.forall (fun i -> pa.GetFrame(i).Data = pb.GetFrame(i).Data))

/// Writes a separate Eclipse research compatibility candidate without changing the dose grid or raw numerical values.
let writeResearchCandidate
    (original:EclipseDataset.Original)
    (rawPath:string)
    (outputPath:string)
    (confirmation:Confirmation) : Result<unit,string> =
    try
        result {
            do! Result.requireTrue "Independent patient-frame alignment verification is required." confirmation.GeometryIndependentlyVerified
            do! Result.requireTrue "The unapproved RTPLAN must be dedicated to this exact research snapshot; never a clinical plan." confirmation.DedicatedResearchPlan
            do! Result.requireTrue "Choose a new research export file." (not (File.Exists outputPath))
            let! volume = RawDose.read rawPath
            do! Result.requireTrue "Raw dose does not belong to the selected original patient study and frame." (
                EclipseReferences.matchesDose original.Chain volume)
            let source = (DicomFile.Open rawPath).Dataset
            let dataset = (DicomFile.Open rawPath).Dataset
            let plan = (DicomFile.Open original.PlanPath).Dataset
            let ct = (DicomFile.Open original.CtPaths.Head).Dataset
            do! Result.requireTrue "Original research plan changed after validation." (
                text plan DicomTag.SOPInstanceUID = original.Chain.PlanUid
                && text plan DicomTag.ApprovalStatus = "UNAPPROVED"
                && text plan DicomTag.PatientID = original.Chain.PatientId
                && text plan DicomTag.StudyInstanceUID = original.Chain.StudyUid
                && text plan DicomTag.FrameOfReferenceUID = original.Chain.FrameUid)
            do! Result.requireTrue "Original CT changed after validation." (
                text ct DicomTag.PatientID = original.Chain.PatientId
                && text ct DicomTag.StudyInstanceUID = original.Chain.StudyUid
                && text ct DicomTag.FrameOfReferenceUID = original.Chain.FrameUid
                && text ct DicomTag.SeriesInstanceUID = original.Chain.CtSeriesUid)
            // Preserve the verified patient/study/frame identity and all physical dose coordinates.
            // Copy only the original Type 2 demographic/study metadata, never CT pixel geometry.
            for tag in [DicomTag.PatientName; DicomTag.PatientBirthDate; DicomTag.PatientSex;
                        DicomTag.StudyDate; DicomTag.StudyTime; DicomTag.StudyID;
                        DicomTag.AccessionNumber; DicomTag.ReferringPhysicianName] do
                let value = if ct.Contains tag then ct.GetSingleValueOrDefault<string>(tag,"") else ""
                put dataset tag value
            put dataset DicomTag.OperatorsName ""
            put dataset DicomTag.Manufacturer "TOPAS Radiotherapy Workspaces"
            put dataset DicomTag.SeriesDescription "TOPAS research dose - NOT FOR TREATMENT"
            put dataset DicomTag.DoseComment "Uncalibrated TOPAS research snapshot. Not for treatment."
            put dataset DicomTag.DoseType "PHYSICAL"
            // This compatibility label is valid only for a plan explicitly dedicated to the
            // represented snapshot. It does not assert clinical prescription or delivery.
            put dataset DicomTag.DoseSummationType "PLAN"
            let reference = DicomDataset()
            put reference DicomTag.ReferencedSOPClassUID "1.2.840.10008.5.1.4.1.1.481.5"
            put reference DicomTag.ReferencedSOPInstanceUID original.Chain.PlanUid
            dataset.AddOrUpdate(DicomSequence(DicomTag.ReferencedRTPlanSequence,reference)) |> ignore
            let newInstance = DicomUID.Generate().UID
            let newSeries = DicomUID.Generate().UID
            put dataset DicomTag.SOPInstanceUID newInstance
            put dataset DicomTag.SeriesInstanceUID newSeries
            DicomFile(dataset).Save outputPath
            let output = DicomFile.Open(outputPath,FileReadOption.ReadAll)
            let written = output.Dataset
            let refs = written.GetSequence(DicomTag.ReferencedRTPlanSequence).Items
            do! Result.requireTrue "Research export failed reference or identity round-trip validation." (
                not output.IsPartial && refs.Count = 1
                && text refs[0] DicomTag.ReferencedSOPInstanceUID = original.Chain.PlanUid
                && text refs[0] DicomTag.ReferencedSOPClassUID = "1.2.840.10008.5.1.4.1.1.481.5"
                && text written DicomTag.SOPInstanceUID = newInstance
                && output.FileMetaInfo.MediaStorageSOPInstanceUID.UID = newInstance
                && text written DicomTag.SeriesInstanceUID = newSeries
                && text written DicomTag.PatientID = original.Chain.PatientId
                && text written DicomTag.StudyInstanceUID = original.Chain.StudyUid
                && text written DicomTag.FrameOfReferenceUID = original.Chain.FrameUid
                && text written DicomTag.DoseUnits = "GY"
                && text written DicomTag.DoseType = "PHYSICAL"
                && text written DicomTag.DoseSummationType = "PLAN")
            do! Result.requireTrue "Research export changed physical dose values or geometry." (sameDose source written)
            return ()
        }
    with ex -> Error ("Research export failed: " + ex.Message)
