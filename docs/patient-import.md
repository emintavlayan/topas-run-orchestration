# Patient dosimetry — first import milestone

Research-only, anonymised data. The existing application is not a clinical DICOM archive and does not provide patient-specific access controls. Do not place identifiable patient data in the import directory or repository.

## Export and inspect

Copy a classic single-frame CT series and its corresponding RT Structure Set into the server's configured AppRoot:

```text
patients/
  case001/
    original/
      CT/
        CT0001.dcm
        ...
      RTSTRUCT.dcm
```

Use the Patients tab, Refresh, select case001 and Inspect DICOM. No browser upload, SQLite pixel storage, file mutation or preparation occurs in this milestone. The application reports geometry, HU rescale metadata and the ROI/contour inventory.

The first implementation requires one RTSTRUCT referencing a single CT series, a consistent frame of reference, regular non-sheared slice positions, at least two CT slices and valid HU rescale metadata. Slice sorting uses the projection of Image Position Patient onto the normal of Image Orientation Patient. It rejects missing referenced image instances, duplicated CT identities, irregular spacing and unsupported multiframe CT. Additional CT series are not selected automatically unless referenced by the RTSTRUCT. Files with .dcm, .dicom or no extension are considered DICOM candidates. Symbolic links below the case directory are skipped; case and original directories cannot be links. The inspection is bounded to 10,000 candidates.

The tolerance is 0.05 mm for slice spacing deviations and in-plane drift, and 0.0001 for orientation and in-plane spacing agreement. These are initial engineering choices, not clinical acceptance criteria. The first stage does not decode CT pixels, check contour point geometry, rasterise structures, change HU, generate TOPAS input or calculate dose. A successful inspection is not a patient geometry commissioning result.

The server-side PatientDicom library uses fo-dicom 5.2.6 and FsToolkit.ErrorHandling 4.18.0 via SDK PackageReference, isolated from the existing SAFE/Paket package graph. Its shared contract is IPatientApi. Existing curve imports and simulation workflows are unchanged.

## Verification

```powershell
dotnet restore Application.sln
dotnet test tests/Server.Tests/Server.Tests.fsproj
dotnet build src/Client/Client.fsproj
```

Run the existing Fable build and browser checks before deployment. Inspect an anonymised export, including expected BodyTrunc and the 0–5, 5–10, 10–15 and 15–20 mm layers. Compare CT dimensions, image positions, spacing, ROI names and contour counts to Eclipse. The next milestone is slice and contour visualisation, then patient preparation. No clinical dose use is supported.
