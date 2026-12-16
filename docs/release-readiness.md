# Release readiness — TOPAS Radiotherapy Workspaces

[README](../README.md) · [Developer guide](development.md) · [DICOM workflow](dicom-workflow.md)

This is a research development preview, not a clinically commissioned treatment planning system. A green CI run is necessary but insufficient for deployment or clinical interpretation.

## 1. Protect the existing installation

- [ ] Record the exact deployed commit, service configuration and data root.
- [ ] Retain the previous published bundle and back up SQLite using a consistent backup method (including any active WAL state), configuration and relevant data.
- [ ] Use a separate checkout, port, test data root and database for the candidate. Do not point two instances at the same writable data root.
- [ ] Use synthetic or institution-approved de-identified test data; do not submit, cancel or modify production cluster jobs from the candidate.
- [ ] Confirm no active deployment operation would interrupt monitoring or running simulations; verify rollback before replacing the service.

## 2. Automated checks on the exact candidate revision

Run from the repository root after installing the pinned tools:

    dotnet tool restore
    dotnet paket restore
    dotnet test tests/Server.Tests/Server.Tests.fsproj
    dotnet fsi scripts/patient-dose/smoke-test.fsx
    dotnet run --project Build.fsproj -- Bundle
    git diff --check

- [ ] All checks pass at the commit to be deployed, not just an earlier commit.
- [ ] Review dependency and security warnings; do not expose the application publicly before addressing vulnerabilities and access control.
- [ ] Run deployment-helper tests if deployment code changed.

## 3. Existing workflow regression checks

Use a fixed representative legacy batch and measurement dataset on both versions. Preserve expected numeric outputs and compare with documented precision; record any intentional difference.

- [ ] Preparation / Measurements: original file import, saved datasets, historical collection registration and geometry mapping.
- [ ] Preparation / Geometry: preview archived generated input, source frame and scoring volumes.
- [ ] Simulation / Generate: same templates, PHSPs, nodes and seed assumptions yield equivalent inputs (allow only intentional identity/path differences).
- [ ] Simulation / Run and Monitor: preflight, script preview, existing job/task state and logs; test real submission only in an explicitly authorized non-production environment.
- [ ] Simulation / Collect: same raw CSV fixture yields equivalent dose and uncertainty arrays, scorer folders, manifest and exclusions.
- [ ] Evaluation / Results: identical PDD/profile samples, normalization, R50, flatness, symmetry, mapping and exported metrics.
- [ ] Browser: all navigation, narrow layout, error states, reload and existing saved data.

## 4. New patient DICOM research checks

- [ ] Inspect a complete original CT/RTSTRUCT/RTPLAN chain, test both HU modes and confirm derived geometry, pixels and rewritten references.
- [ ] Collect a small completed registered dose batch, including an explicit subset. Independently compare decoded physical voxel sums and metadata.
- [ ] Verify research export using a dedicated unapproved research plan. Check actual local Eclipse acceptance, orientation, coordinates, voxel placement and numerical display.
- [ ] Keep raw history sums distinct from calibrated treatment dose. Six-position accumulation, absolute calibration and DICOM uncertainty are separate future validation tasks.

## 5. Before external distribution

- [ ] Consistent product name and current task guides; historical identifiers are documented rather than renamed blindly.
- [ ] Review source and full Git history for patient data, private network details, credentials, proprietary phase spaces, CAD assets and non-public engineering guidance; no real patient examples in public materials. Prepare a separately reviewed release history if necessary; deleting or shortening current files does not remove earlier revisions.
- [ ] Decide the project's license and third-party redistribution rights with the owners; do not assume that repository access grants redistribution permission.
- [ ] Provide a synthetic example, reproducible installation, versioned release notes, citation/acknowledgements and documented limitations.
- [ ] Review authentication, authorization, network exposure, dependency support and privacy requirements for the intended deployment.
- [ ] Obtain an independent review of numerical and scientific claims.

Record the exact candidate commit, environment, checks, results, reviewer and unresolved deviations before approving any deployment. These are acceptance criteria, not a claim that they have already passed.
