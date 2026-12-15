# Patient dose analysis — research foundation

The Analyse page retains the existing curve workflow and adds Patient dose. The server analyses a **prepared sample file**. A separate experimental F# DICOM adapter prepares this file from a restricted CT, RTSTRUCT and RTDOSE combination. Neither component calculates TOPAS dose, calibrates dose per MU, or validates clinical treatment dose.

## Try it with synthetic data

Copy `examples/patient-dose/synthetic-skin.csv` into `patient-dose/` under the configured Tsebt AppRoot (create the directory if needed). Open Analyse → Patient dose, choose the file, select 5° or 10° and Analyse. The synthetic pattern is not patient data or a simulation. The boxes represent weighted dose percentiles and the Whole box is calculated directly from all samples, not from strip medians. You can export the statistics as CSV.

## Test the DICOM pipeline without any patient

From the repository root, run:

```powershell
dotnet fsi scripts/patient-dose/smoke-test.fsx
```

This creates temporary synthetic CT, RTSTRUCT and RTDOSE objects, prepares both derived CT models, and checks every output pixel against the analytical expectation. It also checks the rewritten CT series reference, generates 48 skin-shell samples and verifies their volume (96 mm³), every individual dose and mean dose (2.12 Gy). No patient data is used. It is an executable test fixture, not a clinical TSEBT simulation. The script deletes its temporary files when finished. To retain a fixture for independent viewer checks, use `dotnet fsi scripts/patient-dose/synthetic-fixture.fsx -- <new-folder>`.

## Prepare the CT for TOPAS (experimental)

Export one anonymised conventional axial CT series to its own directory, and export the corresponding RTSTRUCT separately. The selected BodyTrunc must contain contours on each CT plane between its first and last contoured planes.

```powershell
dotnet fsi scripts/patient-dose/prepare-ct.fsx -- "C:/Anonymised/CT" "C:/Anonymised/RS.dcm" BodyTrunc heterogeneous "C:/Anonymised/topas-heterogeneous"
```

The output must not already exist. It contains a `dicom/` directory with the derived CT slices and derived RTSTRUCT together, plus `manifest.json` outside the DICOM directory. Original files are read-only. Inside BodyTrunc, stored pixel bytes and original HU rescale are preserved; outside, exactly -1000 HU is encoded using each slice's original rescale. The `zero-hu` mode sets retained voxels to 0 HU for a geometry-controlled comparison. Whether that represents water depends on TOPAS's HU-to-material converter; it is not a guarantee of pure water material.

The script preserves the original spatial frame, voxel dimensions and positions, creates new CT and RTSTRUCT series/instance UIDs, updates references to the CT, and reopens the derived files to verify pixel bytes, grid and selected contours. It fails on unsupported orientations, nonnative pixel encoding, missing internal body contour planes, contour ambiguity, retained pixel padding or unrepresentable target HU. The manifest includes per-plane retained/removed voxel counts and estimated retained volume. The mask is based on voxel centres; no fractional volume or contour interpolation is performed.

Open the derived CT in an independent DICOM viewer and check anatomy, air outside the mask, retained HU, contours and volume. The output DICOM directory is intended for TOPAS TsDicomPatient after independent validation of its placement and HU-to-material mapping. No patient rotation, source placement or beam/dose calculation is generated yet.

## Prepare a real patient dose file (experimental)

Run the F# adapter locally on an approved workstation with .NET 8 and NuGet access. The initial package restore uses fo-dicom 5.2.6 and FsToolkit.ErrorHandling 4.18.0. The destination directory must exist. For example:

```powershell
dotnet fsi scripts/patient-dose/prepare.fsx -- "C:/Anonymised/CT" "C:/Anonymised/RS.dcm" "C:/Anonymised/RD.dcm" BodyTrunc Skin_00_05mm "C:/Anonymised/case01--Skin_00_05mm.csv" --confirmed-accumulated-gy
```

Only use the final flag when the dose grid is physically calibrated and accumulated for the intended treatment. The tool checks the DICOM physical Gy metadata and frame identity, but cannot prove the dose calibration or number of fields. It reads one conventional axial CT series, requires regular CT spacing and canonical LPS direction cosines, matches contour planes and referenced CT instances, and supports disjoint/keyhole CLOSED_PLANAR contours or explicit CLOSEDPLANAR_XOR contours. Overlapping separately encoded CLOSED_PLANAR polygons fail rather than filling holes silently. Native unsigned 16/32-bit little-endian RTDOSE is supported; nonuniform monotonic dose-frame positions are supported. DoseGridScaling is applied before sampling. The adapter rejects nonmatching spatial frames, unsupported orientation, out-of-grid samples, contours outside the CT field of view, and skin outside the body mask. The source DICOM files are never modified.

Volume weighting in this adapter uses full CT voxels whose centres are inside the contour; subvoxel fractions and contour interpolation between planes are not yet implemented. The first/last contoured planes represent one CT slice spacing each. Dose is trilinearly interpolated at CT voxel centres; no extrapolation outside the outer dose centres is allowed. Compare reconstructed volume, representative coordinates, dose and DVH against Eclipse or an independent viewer before using the output. The command-line adapter and app have not yet been compiled or run against actual DICOM in the implementation environment.

Copy the generated CSV into the server's patient-dose catalogue. Repeat for the selected 5 mm depth layers or anatomical regions. No individual angular strips need to be created in Eclipse.

## File contract

One file represents one evaluation structure and one accumulated dose distribution. Use anonymised file names, e.g. `case01--Skin_00_05mm.csv`. Use a separate file for each region or depth interval. A combined head/trunk file must contain the union of selected samples without duplicate coordinates.

Required exact header:

```csv
x_mm,y_mm,z_mm,centre_x_mm,centre_y_mm,volume_mm3,dose_gy
10,-80,0,10,20,8,2.5
```

All seven columns are finite invariant decimal numbers; no missing values. Coordinates are sample centres in the same **DICOM LPS** patient frame, in mm. Each slice must have one anatomical centre computed from its retained body cross-section (not the skin centroid or rotation axis). The exporter must supply consistently identical slice z values and consistent centre coordinates. The represented volume is the voxel volume or its structure-intersection volume in mm³. Dose is the already coordinate-matched, accumulated, physically calibrated dose-to-medium in Gy. Never label dose per history as Gy for a treatment course. The input must include genuine zero-dose voxels and reject out-of-grid samples instead of replacing them with zero.

The first version uses the server filesystem to avoid base64 uploading large or sensitive datasets. It accepts regular CSV files up to 512 MiB and two million rows. Keep this catalogue on the hospital-approved server; do not commit patient data. This app's existing deployment access controls must restrict patient data access. Coordinate matching and input completeness are the responsibility of the upstream exporter; the reader checks finite values, duplicate coordinates and consistent slice centres, not DICOM identity or clinical calibration.

## Statistics and angle convention

Angle = atan2(x - centre_x, centre_y - y), expressed in degrees and wrapped into [0,360). Anterior is 0°, left 90°, posterior 180°, right 270°. Strips are centred on multiples of the selected interval; the 0° strip wraps across anterior. Each sample is included in exactly one strip. Empty strips remain empty.

Percentiles use the inverse empirical cumulative volume distribution (first sorted dose whose cumulative volume reaches the requested fraction). Box: P25–P75; median: P50; whiskers: P05–P95. Mean and population standard deviation are volume weighted. The full range and sample volume are in the table and CSV. Percent-of-prescription mode requires an explicit positive prescription in Gy; there is no skin-mean renormalization. Angular bins can change without rerunning transport.

The angle is a radial coordinate, not the local surface normal or arc-length coordinate. Anatomical centres are not the fixed treatment rotation axis. Five-degree bins may be undersampled on coarse CT/dose grids; inspect counts and volumes. Within-strip spread includes longitudinal and radial variation and Monte Carlo noise. These are voxel-volume distributions, not statistical confidence intervals.

## Eclipse preparation for the workshop

Delete the 3 mm skin evaluation structure. Construct non-overlapping external depth layers 0–5, 5–10, 10–15 and 15–20 mm. Evaluate head/upper neck and trunk below the axillae; exclude artificial cut surfaces and shoulder transitions from skin evaluation. Keep shoulders in transport geometry when appropriate. Keep BodyTrunc for masking and retain the original CT densities inside, with air outside.

## Next implementation stages

- CT and RTSTRUCT import via a supported .NET DICOM library; preserve the original series and spatial frame.
- Validate the new BodyTrunc CT masking script against real exports; integrate it into Import and generalize unsupported contour topology/geometry as needed.
- Generate patient geometry and six dual-field orientations, record phase-space histories, MU calibration, coordinate transforms and dose-grid metadata; independently validate absolute dose and photon tail.
- Validate the new restricted DICOM adapter with analytic fixtures and an independent DICOM viewer; generalize to oblique geometry and fractional structure occupancy, integrate it into the app and support native TOPAS grids with a verified patient-frame transform.
- Add patient-specific organ and regional skeletal dose (not active marrow dose), depth-layer DVHs, unwrapped skin heatmap and periodicity analysis.
- Revisit application boundaries and shared F# libraries before expanding to posture-specific CT deformation. No application split is decided.

The foundation is investigational and does not constitute a clinical treatment planning system.


## Workshop Eclipse export contract

Keep BODY and BodyTrunc. Torso means chest, abdomen and pelvis together; exclude the shoulder/axillary transition from evaluation, not necessarily transport. Use shells derived from the original external surface, then intersect with the retained regional anatomy. The eight evaluation names are Head_00_05mm, Head_05_10mm, Head_10_15mm, Head_15_20mm, Torso_00_05mm, Torso_05_10mm, Torso_10_15mm, Torso_15_20mm. Export one anonymised CT series and matching RTSTRUCT, without exporting a treatment plan or dose yet.

```powershell
dotnet fsi scripts/patient-dose/inspect.fsx -- "C:/Anonymised/CT" "C:/Anonymised/RS.dcm"
```

This checks named structure availability and rasterised volume, but does not establish depth, mutual exclusion or anatomical suitability. Verify these in Eclipse. Include already delineated organs and optional skeletal ROIs. Do not interpret whole-bone dose as active red marrow dose.

After a physically calibrated, accumulated RTDOSE is available:

```powershell
dotnet fsi scripts/patient-dose/organ-dose.fsx -- "C:/Anonymised/CT" "C:/Anonymised/RS.dcm" "C:/Anonymised/RD.dcm" BodyTrunc "C:/Anonymised/organ-summary.csv" --confirmed-accumulated-gy Heart Liver Sternum
```

ROI names must exactly match the export. The script calculates volume-weighted mean, minimum, maximum and D98/D95/D50/D2 in Gy. It rejects structures extending outside retained anatomy or the dose grid rather than silently reporting partial-organ metrics. No prescription normalization is applied. These are exploratory voxel-centre dose-to-medium summaries, not validated clinical DVHs. Compilation and execution remain pending.


## Eclipse nested CLOSED_PLANAR contours (research compatibility)

For an Eclipse export whose nested contour topology has been reviewed, explicitly enable the even–odd fill interpretation before preparing CT or analysing dose:

```powershell
$env:TSEBT_ECLIPSE_NESTED_CONTOURS = "1"
```

This applies to all CLOSED_PLANAR ROIs read in that process; it preserves nested holes and disconnected regions, but is not appropriate for partially overlapping polygons intended as a union. The default remains strict rejection of overlapping CLOSED_PLANAR contours. Review each selected ROI's topology and compare its reconstructed volume with Eclipse. The first test patient's BodyTrunc and four skin layers were checked for nested rather than partial positive-area overlap. Other ROIs require independent review. This switch changes rasterisation only; original DICOM contour encoding is retained. Remove the environment variable to restore strict behaviour.
