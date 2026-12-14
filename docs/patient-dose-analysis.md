# Patient dose analysis — research foundation

The Analyse page retains the existing curve workflow and adds Patient dose. The first implementation analyses a **prepared sample file**, not a raw DICOM series. It does not import RTDOSE or RTSTRUCT directly, calculate TOPAS dose, calibrate dose per MU, or validate clinical treatment dose.

## Try it with synthetic data

Copy `examples/patient-dose/synthetic-skin.csv` into `patient-dose/` under the configured Tsebt AppRoot (create the directory if needed). Open Analyse → Patient dose, choose the file, select 5° or 10° and Analyse. The synthetic pattern is not patient data or a simulation. The boxes represent weighted dose percentiles and the Whole box is calculated directly from all samples, not from strip medians. You can export the statistics as CSV.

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
- Rasterise contour sets (including holes, disconnected contours and XOR), validate masks, replace outside BodyTrunc with air, export derived CT with updated references.
- Generate patient geometry and six dual-field orientations, record phase-space histories, MU calibration, coordinate transforms and dose-grid metadata; independently validate absolute dose and photon tail.
- Read RTDOSE (DoseGridScaling, units, frame offsets and orientation), or native TOPAS dose with a verified patient-frame transform. Align skin/body masks to the dose grid, compute slice centres, weight structure occupancy and reject uncovered regions. Export samples in this contract. Validate against analytic fixtures and independent DICOM viewer.
- Add patient-specific organ and regional skeletal dose (not active marrow dose), depth-layer DVHs, unwrapped skin heatmap and periodicity analysis.
- Revisit application boundaries and shared F# libraries before expanding to posture-specific CT deformation. No application split is decided.

The foundation is investigational and does not constitute a clinical treatment planning system.
