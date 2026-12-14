namespace Shared

/// Describes a validated classic CT image series in DICOM patient coordinates.
type PatientCtSummary = {
    SeriesInstanceUid: string
    FrameOfReferenceUid: string
    Rows: int
    Columns: int
    SliceCount: int
    RowSpacingMm: float
    ColumnSpacingMm: float
    SliceSpacingMm: float
    FirstImagePositionMm: float array
    LastImagePositionMm: float array
    ColumnDirection: float array
    RowDirection: float array
    SliceDirection: float array
    RescaleSlopeRange: float array
    RescaleInterceptRange: float array
}

/// Describes a structure without transmitting its contour coordinates.
type PatientRoiSummary = {
    Number: int
    Name: string
    ContourCount: int
    ContourTypes: string list
}

/// Describes a read-only inspection of an anonymised CT/RTSTRUCT pair.
type PatientImportPreview = {
    CaseId: string
    Ct: PatientCtSummary
    StructureSetUid: string
    Structures: PatientRoiSummary list
}

/// Exposes the independent patient import workspace.
type IPatientApi = {
    listPatientImports: unit -> Async<Result<string list, string>>
    inspectPatientImport: string -> Async<Result<PatientImportPreview, string>>
}
