# Patient DICOM workflow — research only

The application is a research tool. The current patient dose pipeline does not establish absolute treatment dose or clinical plan accuracy. A matching DICOM frame identifier is not proof of correct TOPAS patient placement or scoring.

## 1. Preparation → DICOM

Stage one complete conventional axial CT series, one RTSTRUCT, and its dedicated unapproved patient-geometry RTPLAN on the approved server:

    <AppRoot>/patients/Case001/original/
      CT-*.dcm
      RS-*.dcm
      RP-*.dcm

Subdirectories and optional RTDOSE reference files are supported. The case name is a server-side identifier, not a path or a patient identifier. Original files are read-only inputs. Use only institution-approved, access-controlled storage; never commit patient data or its manifests to Git.

Select the case and inspect it. The application validates the patient/study/series/frame identities and referenced CT/structure/plan chain. It rejects mixed exports, missing referenced images, approved plans, ambiguous structures and unsupported CT geometry. Reference RTDOSE files are identified, not used as calibration or summed into TOPAS dose.

Select the retained body ROI (for example BodyTrunc or NS_BodyTrunc), and one HU mode:

- Heterogeneous: original HU inside, −1000 HU outside.
- Zero HU: 0 HU inside, −1000 HU outside. This does not itself specify the Geant4 material or guarantee exact water equivalence.

The optional nested CLOSED_PLANAR compatibility checkbox uses even–odd composition for an Eclipse export known to contain nested contours. Leave it off unless that interpretation has been independently checked. It is not a general repair for malformed contours.

Preparation uses the original CT grid; inclusion is tested at voxel centres. Missing interior contour planes, incompatible encodings, unsupported contour types and incompatible padding are rejected. No interpolation or resampling is performed. The retained volume is a voxel-centre estimate, not the exact analytical contour volume.

Each preparation produces:

    patients/Case001/prepared/<id>/dicom/CT-*.dcm
    patients/Case001/prepared/<id>/dicom/RS-derived.dcm
    patients/Case001/prepared/<id>/manifest.json

Every derived CT image is read back and checked against its intended pixels and geometry. CT and RTSTRUCT receive new series and instance identities; references are rewritten to the derived CT. The frame remains unchanged. The manifest records source hashes, the original plan reference, counts and retained volume. The original plan is never rewritten or copied into the derived transport folder.

Review the package independently and use the displayed DICOM folder in a newly generated TOPAS input. The app does not automatically change active templates or previously generated jobs.

## 2. Simulation → Collect → Patient dose (DICOM)

Use the existing Generate, Run and Monitor workflow. The new DICOM collector is separate from the CSV collector.

The current supported contract is the existing PatientDose scorer: DoseToMedium, Report = Sum, OutputType = DICOM, Patient/RTDoseGrid, ReferencedDicomPatient = Patient, with a registered output stem ending in _patientdose.dcm. It does not accept a generic clinical RTDOSE as a raw simulation input.

Preview a registered batch. Only completed runs with a valid TOPAS timing footer, no detected fatal error and a present dose file can be selected. Choose all completed nodes or one specific node with **Collect from**; the entire generated batch can also be required. The server freezes the explicit set of previewed run IDs. Confirm that the external CT, material, CAD and phase-space assets have not changed during transport.

The collector checks the recorded run identifiers and input parameters, rejects duplicate sources and incompatible configurations, and hashes input, log and dose files. Each dose is decoded as stored unsigned integer multiplied by its own DoseGridScaling. Physical grid geometry must agree before voxel-wise summation. No resampling, arbitrary scaling, division by history count or treatment normalization is applied.

Each collection creates a new snapshot:

    outputs/<batch>/dicom/<id>/merged-over-nodes/phsp00_merged.dcm
    outputs/<batch>/dicom/<id>/merged-over-nodes/phsp01_merged.dcm
    ...
    outputs/<batch>/dicom/<id>/merged-over-phsp/node01_merged.dcm
    outputs/<batch>/dicom/<id>/merged-over-phsp/node02_merged.dcm
    ...
    outputs/<batch>/dicom/<id>/dose_sum_raw.dcm
    outputs/<batch>/dicom/<id>/manifest.json

Each selected node has a separate sum of its selected completed PHSP runs (merged-over-phsp). Each selected PHSP index also has a separate sum across its selected node runs (merged-over-nodes). A complete seven-node, 22-PHSP batch produces seven node sums, 22 PHSP sums and one total dose. These two groupings are alternative partitions of the same selected runs, never additional dose contributions. Do not add them together. The final dose is computed independently from all original selected source files in deterministic order, rather than from re-decoded intermediate DICOM files, preserving the original accumulation precision. Partial collections can have different numbers of contributing PHSPs per node or nodes per PHSP; the manifest records the exact contributing PHSP indexes or node digits, source run IDs, counts, file hashes and relative output paths for both partitions. The two partitions preserve data for later statistical studies but are not themselves an uncertainty estimate. The final raw file keeps its existing path so the research export remains compatible. Raw values are accumulated in float64, then encoded as unsigned 32-bit with a new scaling factor. The file is reopened to verify geometry, identity and quantization bounds. Zero-dose volumes are supported. Source files are not changed. Partial snapshots are not automatically expanded when further runs finish: create a new collection from the intended registered runs. Never add cumulative snapshots to each other.

The raw DICOM file is an intermediate research representation, deliberately not a clinical PLAN RTDOSE. It is a history sum, not Gy/MU, prescription dose or a delivered course dose. Uncertainty, source weighting, phase-space reuse corrections, and different patient rotations or fields require additional modelling and are not implemented by this collector.

## 3. Research Eclipse export

From a completed collection, select the original case. Independently verify the physical orientation, coordinates and dose-grid placement; the application checks identities but cannot establish that the simulation geometry was physically correct. Confirm that the target unapproved research plan is dedicated to this particular snapshot.

The export preserves the raw dose pixel bytes and scaling and creates a new series and SOP instance. It attaches the actual original RTPLAN reference and the required research compatibility metadata. It writes:

    outputs/<batch>/dicom-exports/<id>/RD-TOPAS-RESEARCH.dcm
    outputs/<batch>/dicom-exports/<id>/manifest.json

The PLAN/PHYSICAL labels are used for an explicitly dedicated research import candidate; they do not prove complete clinical dose semantics or DICOM IOD conformance. Local Eclipse acceptance, display values and spatial placement must be verified before interpretation. Do not approve the candidate or use it for treatment. There is no automatic Eclipse import or prescription normalization.

## 4. Verification

The branch CI runs synthetic server tests, the analytical patient-dose smoke test and the production browser bundle. No actual patient files are used by CI. To reproduce:

    dotnet tool restore
    dotnet paket restore
    dotnet test tests/Server.Tests/Server.Tests.fsproj
    dotnet fsi scripts/patient-dose/smoke-test.fsx
    dotnet run --project Build.fsproj -- Bundle

Independent validation remains necessary for TOPAS geometry, the parallel scoring grid and mass treatment, material mapping, phase-space source normalization, clinical DICOM requirements, and Eclipse display. The existing Evaluation curves and shell-sample analysis remain available; direct CT/RD interactive viewing and multi-orientation dose accumulation are future work.
