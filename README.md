# TOPAS Radiotherapy Workspaces

A browser-based research environment for preparing, executing and evaluating TOPAS Monte Carlo simulations in radiotherapy. Built with F# and SAFE, initially for total skin electron beam therapy (TSEBT) commissioning and patient-dose research.

**Development preview — research use only.** This application orchestrates an external TOPAS installation; it is not a treatment planning system and must not be used for treatment decisions. Patient-dose export and spatial alignment require independent local validation. See [release readiness](docs/release-readiness.md). Repository and deployment identifiers retain their historical names for compatibility.

## Our development philosophy

Inspired by Copenhagen's transport network: **railways for the functional core, bicycles for the flexible edges.** We use domain-driven, type-driven F# and explicit railway-oriented workflows, with pragmatic .NET interoperability.

- [The Copenhagen approach — our design philosophy](PHILOSOPHY.md)
- [Contributing — a welcome to physicists, researchers and developers](CONTRIBUTING.md)
- [Contributor code of conduct](CODE_OF_CONDUCT.md)
- [Instructions for human and AI-assisted development](AGENTS.md)

## The three workspaces

| Workspace | Pages | Responsibility |
|---|---|---|
| Preparation (muted yellow) | Measurements, DICOM, Geometry | Source data and geometry |
| Simulation (sage green) | Generate, Run, Monitor, Collect | Execution and immutable results |
| Evaluation (soft blue) | Results | Measurement comparison and patient dose evaluation |

[Patient CT preparation, DICOM collection and research export →](docs/dicom-workflow.md)

## The whole workflow

| Tab | You do | The app produces |
|---|---|---|
| **DICOM** | Validate a staged original CT/RTSTRUCT/RTPLAN and select a body ROI and HU mode | A new derived CT/RTSTRUCT package and manifest |
| **Generate** | Select templates, nodes and phase-space files; review the input | One batch ID and a generated TOPAS input per node/phase-space pair |
| **Run** | Select that batch, check preflight, submit | Per-node Slurm arrays and job IDs |
| **Monitor** | Follow nodes, tasks, utilization and progress | Live Slurm states, TOPAS logs and approximate remaining time |
| **Collect** | Check completed CSVs or registered patient-dose DICOM runs | Existing curve collections or a separate raw DICOM dose snapshot |
| **Measurements** | Choose measurement files or an existing collection, review metadata, save | Named datasets with original files and independent curves |
| **Results** | Select saved datasets/curves, check geometry, choose normalization and metrics | PDD/profile overlays, R50 and profile metrics; CSV exports |

**Example:** 7 nodes × 22 phase-space files = 154 runs. Each run can produce `_pdd`, `_xprofile`, `_yprofile`, or any future suffix. One Collect action processes each scorer separately. [Walk through a batch →](docs/daily-workflow.md)

## Pick your starting point

| I want to… | Read this |
|---|---|
| Use the installed application | [Daily workflow](docs/daily-workflow.md) |
| Install required versions and choose local/server hosting | [Installation manual](docs/installation.md) |
| Run a development copy on Windows or Linux | [Local setup](docs/onboarding.md) |
| Configure paths, nodes and TOPAS | [Configuration](docs/configuration.md) |
| Update the Linux application from Windows | [Deployment](docs/how-to-deploy.md) |
| Keep the app running on Ubuntu after logout/reboot | [systemd service setup](docs/systemd-deployment.md) |
| Host the published app on Windows | [Windows deployment](docs/windows-deployment.md) |
| Understand files, units and batch IDs | [Data and file reference](docs/data-reference.md) |
| Monitor running simulations and configure CPU/RAM probes | [Run Control guide](docs/run-control-guide.md) |
| Import measurements or manage saved datasets | [Import guide](docs/import-guide.md) |
| Compare curves and understand the formulas | [Analysis guide](docs/analysis-guide.md) |
| Diagnose a failed step | [Troubleshooting](docs/troubleshooting.md) |
| Change the code or verify it | [Developer guide](docs/development.md) |

## Already have the repository and server?

Do not deploy an unverified development branch to an existing service. First use a separate checkout, test data root and non-production instance; see [release readiness](docs/release-readiness.md). The deployment command below is for a verified revision and explicitly configured installation.

Build tools: **.NET 8 SDK + Node 20/npm 10**. `global.json` selects .NET 8. The build prepares the pinned Node 20.20.2/npm 10 environment automatically, using fnm when needed. Newer installations can coexist; shell profile setup is unnecessary. [One-time setup →](docs/installation.md)

In **Windows PowerShell**, from the repository root on the branch containing the changes:

```powershell
git pull --ff-only
.\scripts\deploy-app.ps1
```

The script tests, bundles, publishes for Linux, uploads, preserves production configuration, backs up the installed app, restarts systemd and checks HTTP health. It attempts rollback on startup failure. [Details and `-SkipBuild` usage →](docs/how-to-deploy.md)

## Where the data lives

The web app runs on the server and reads the configured **AppRoot**. Browsers do not need local simulation files.

| Location under AppRoot | Purpose |
|---|---|
| `templates/` | TOPAS source components |
| `inputs/{batch}/` | Generated inputs; also the source for analysis geometry detection |
| `runs/{batch}/` | Raw scorer CSVs, run logs and Slurm files |
| `outputs/{batch}/{timestamp}/{scorer}/` | Independent collected results per scorer |
| `patients/{case}/original/` | Server-staged original CT, RTSTRUCT and dedicated research RTPLAN |
| `patients/{case}/prepared/{id}/` | Immutable derived CT/RTSTRUCT and source manifest |
| `outputs/{batch}/dicom/{id}/` | Raw patient-dose DICOM sum and manifest |
| `outputs/{batch}/dicom-exports/{id}/` | Separately identified research export candidate and manifest |
| `database/` | SQLite orchestration metadata, saved datasets, samples and original-file bytes; back up this database |

Keep generated inputs and raw outputs for reproducibility. Collect can run again into a new timestamp folder. [Exact paths, columns and units →](docs/data-reference.md)

## Interpretation at a glance

- CSV collection requires healthy CSVs for every retained scorer/run and a successful TOPAS timing footer in every retained log.
- Dose is **summed Gy**, not automatically Gy/MU. Uncertainty describes the summed dose.
- Coordinates remain source bin values until Evaluation → Results derives or receives a physical mapping.
- Flatness and symmetry default to ratio definitions: **100% is ideal**. Each formula is independently selectable.
- Evaluation → Results compares saved measurement and simulation curves. Preparation → Measurements supports simple dose-column text/CSV and conservative MCC scan blocks; native SNC parsing awaits actual examples. [Formats and limitations →](docs/import-guide.md)
- 3D slicing and gamma remain future work.

[Browse all documentation and technical references →](docs/index.md)

### Geometry inspection

The **Geometry** tab previews generated run inputs in 3D, including geometry ownership, STL components, source frames and scorer volumes. See the [geometry viewer guide](docs/geometry-viewer.md).
