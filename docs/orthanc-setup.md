# Orthanc — optional research DICOM inbox

## Scope and status

Orthanc is an independent research service, not part of the TOPAS transport engine. TOPAS Radiotherapy Workspaces currently imports files from its case folders (see [DICOM workflow](dicom-workflow.md)). Direct Orthanc discovery and transfer are proposed below, not yet implemented. The manual workflow in this guide is usable once an Orthanc installation and its connectivity have been verified.

Use a persistent approved research host (Ubuntu 24.04 assumed), not a temporary Slurm worker. Start with synthetic or appropriately de-identified research data. Keep the existing file import and export routes available. No patient data, addresses, credentials or exported manifests belong in Git.

## 1. Install a standalone server

On a fresh Ubuntu research host, in Bash. If Docker is already installed, skip the package installation; do not mix Docker CE and Ubuntu's Docker packages. Obtain local IT approval for installation and any network exposure.

```bash
sudo apt update
sudo apt install -y docker.io docker-compose-v2 curl openssl python3 unzip
sudo systemctl enable --now docker
sudo docker compose version
```

Create a private directory and pin the image actually downloaded by its digest (record this version for repeatability). Do this once; do not rerun initialization over an existing setup.

```bash
umask 077
mkdir -p "$HOME/research-orthanc"
cd "$HOME/research-orthanc"
sudo docker pull orthancteam/orthanc:latest
printf 'ORTHANC_IMAGE=%s\n' "$(sudo docker image inspect orthancteam/orthanc:latest --format '{{index .RepoDigests 0}}')" > .env
```

The following generates a random password and private configuration file. The initial DICOM service rejects unknown senders; both ports are published only on loopback.

```bash
python3 - <<'PY'
import json, secrets
from pathlib import Path
p = Path("orthanc.secret.json")
if p.exists():
    raise SystemExit("Configuration exists; not overwriting")
config = {
    "Name": "Medical Physics Research",
    "StorageDirectory": "/var/lib/orthanc/db",
    "IndexDirectory": "/var/lib/orthanc/db",
    "RemoteAccessAllowed": True,
    "AuthenticationEnabled": True,
    "RegisteredUsers": {"research": secrets.token_hex(24)},
    "HttpPort": 8042,
    "DicomAet": "RTRESEARCH",
    "DicomPort": 4242,
    "DicomAlwaysAllowEcho": False,
    "DicomAlwaysAllowStore": False,
    "DicomAlwaysAllowFind": False,
    "DicomAlwaysAllowMove": False,
    "DicomCheckCalledAet": True,
    "DicomCheckModalityHost": True,
    "DicomModalities": {},
    "StableAge": 60,
    "OverwriteInstances": False
}
with p.open("x") as f:
    json.dump(config, f, indent=2)
p.chmod(0o600)
PY

cat > compose.yaml <<'YAML'
services:
  orthanc:
    image: ${ORTHANC_IMAGE:?Set ORTHANC_IMAGE in .env}
    restart: unless-stopped
    ports:
      - "127.0.0.1:8042:8042"
      - "127.0.0.1:4242:4242"
    volumes:
      - orthanc-data:/var/lib/orthanc/db
    secrets:
      - orthanc.secret.json
secrets:
  orthanc.secret.json:
    file: ./orthanc.secret.json
volumes:
  orthanc-data:
YAML

sudo docker compose up -d
sudo docker compose ps
sudo docker compose logs --tail=40 orthanc
```

Read the password locally from orthanc.secret.json (do not share it or paste it into Git). Test using curl's interactive password prompt:

```bash
curl --fail-with-body --user research http://127.0.0.1:8042/system
```

The response should identify Orthanc and AE title RTRESEARCH. On a workstation with approved SSH access, open a tunnel:

```bash
ssh -N -L 8042:127.0.0.1:8042 YOUR_USER@YOUR_RESEARCH_HOST
```

Browse to http://127.0.0.1:8042/ and sign in. If port 8042 is occupied locally, use 18042 as the first port in the tunnel and browser URL instead. The remote HTTP API need not be published on the network.

## 2. Configure Eclipse research export

First test through Orthanc Explorer's upload UI, or upload one synthetic DICOM instance using the REST API:

```bash
curl --fail-with-body --user research \
  -H 'Content-Type: application/dicom' \
  --data-binary @synthetic.dcm http://127.0.0.1:8042/instances
```

For direct DICOM transfer from the Eclipse research system, obtain the actual calling AE title, source IP address and receiving port (for future return transfers). Register that modality in orthanc.secret.json under DicomModalities. Example values below are placeholders; replace them with verified local values.

```json
{
  "eclipse-research": {
    "AET": "ECLIPSE_TEST",
    "Host": "192.0.2.10",
    "Port": 104,
    "AllowEcho": true,
    "AllowStore": true,
    "AllowFind": false,
    "AllowMove": false,
    "AllowGet": false
  }
}
```

If direct transfer is authorized, replace only the DICOM port mapping in compose.yaml with the actual approved research interface IP, e.g. "192.0.2.20:4242:4242" (documentation-only address). Keep HTTP on loopback. Ensure the network/Docker firewall restricts TCP 4242 to the authorized sender; Docker-published ports can bypass ordinary UFW rules. Use approved protected transport or DICOM TLS if required. AE title/IP checks are not encryption or strong authentication.

Restart/recreate the service after editing configuration:

```bash
sudo docker compose up -d --force-recreate
sudo docker compose logs --tail=40 orthanc
```

Configure the research Eclipse DICOM destination:

| Parameter | Value |
| --- | --- |
| Destination AE title | RTRESEARCH |
| Destination hostname/IP | Actual approved Orthanc host |
| Destination TCP port | 4242 |
| Calling AE title | Actual Eclipse research export AE |

Test C-ECHO from the configured sender and export a synthetic study containing CT, RTSTRUCT and its associated dedicated research RTPLAN. Verify in Orthanc Explorer. RTDOSE may be included for reference. Confirm the observed source IP in the research environment; NAT may change it. No clinical destination or automatic forwarding is configured by this guide.

## 3. Import into TOPAS Workspaces today

1. In Orthanc Explorer, locate the study and download its archive. Or on the research server use:
```bash
curl --fail-with-body --user research http://127.0.0.1:8042/studies
```
Choose the appropriate Orthanc study ID; it is not the DICOM StudyInstanceUID.
```bash
read -r -p 'Orthanc study ID: ' STUDY_ID
curl --fail-with-body --user research \
  "http://127.0.0.1:8042/studies/$STUDY_ID/archive" \
  --output research-study.zip
unzip -l research-study.zip
```
2. Inspect the study and select the intended linked CT/RTSTRUCT/RTPLAN. A whole study may contain multiple plans or CT series; do not assume all belong to one simulation. Use the UI/archive or individual instance downloads to curate exactly one chain.
3. Extract the trusted archive into an empty private staging folder, then copy only the selected DICOM files into a new case at <AppRoot>/patients/Case001/original/. Never overwrite an existing original case; use a new case ID. Do not point TOPAS at the Orthanc internal database or storage volume.
4. Open Preparation → DICOM in TOPAS Workspaces, select the case, inspect and prepare using the existing workflow. Keep the original files unchanged.
5. After simulation and collection, use the existing research Eclipse export. Upload the resulting RD-TOPAS-RESEARCH.dcm through Orthanc Explorer or POST /instances as above. Check the stored identifiers, references, decoded dose and geometry. Manual download/import to the research Eclipse instance remains the initial return path.

## 4. Proposed integration — one optional inbox

Target UX: Preparation → DICOM → Import from folder or Orthanc. Select the study and the CT/structure/plan chain, preview and import. If the configured Orthanc is unavailable, folder import remains usable.

Orthanc REST operations:
- GET /system: connection/version check.
- GET /studies and GET /studies/{id}: discover study and series.
- GET /series/{id} and GET /instances/{id}/file: obtain explicitly selected original instances.
- GET /changes?since={cursor}&limit=100: discover incoming resources. Persist the last processed sequence, paginate until Done, and reconcile by listing studies on startup or after an invalid cursor/server reset.
- POST /instances: publish a selected generated research RTDOSE. Verify the returned stored instance and its identity.

Use a 5–10 second refresh while the inbox is open, or a bounded background poll if later justified. StableStudy/IsStable means no arrival during StableAge; it does NOT prove that an export is complete. Reinspect after later arrivals. Verify the CT instance references, CT series geometry, plan/structure references and frame of reference using the existing DICOM library. A user confirms the intended chain and export completion before creating an immutable case. Do not trigger simulations simply because data arrived.

The F# adapter should handle HTTP, credentials, timeouts and byte retrieval only. Existing validation and dose preparation remain independent. Download into temporary staging on the same filesystem, check file hashes and unique SOP instance identities, and publish a new case directory only after successful validation. Never silently substitute a different plan, overwrite originals or import a returned RTDOSE as a simulation input. Record provenance (server identity, selected DICOM UIDs, source hashes and snapshot ID) in research manifests, not Git. No change to dose collection, calibration or simulation execution is needed for this adapter.

## 5. Maintenance

```bash
cd "$HOME/research-orthanc"
sudo docker compose ps
sudo docker compose logs --tail=100 orthanc
sudo docker compose stop
sudo docker compose start
```

The named volume keeps the SQLite index and files across container restarts/recreation. Do not run docker compose down -v; that deletes the volume. Back up configuration and both database/storage together using an approved consistent backup procedure (stop the service for a cold backup), and test restore before relying on it. Record the image digest and version before upgrades. Protect local secrets and research data; do not expose Orthanc to the public internet.

## References and verification status

- [Orthanc Docker configuration](https://orthanc.uclouvain.be/book/users/docker-orthancteam.html)
- [Orthanc REST API](https://orthanc.uclouvain.be/book/users/rest.html)
- [DICOM modality integration](https://orthanc.uclouvain.be/book/integrations/modality.html)
- [Orthanc resource stability](https://orthanc.uclouvain.be/book/faq/features.html)
- [Orthanc network settings](https://orthanc.uclouvain.be/book/faq/security.html)
- [Ubuntu Compose package](https://packages.ubuntu.com/noble/docker-compose-v2)

The commands are based on these documented interfaces. They have not been executed on the department's host. The actual AE titles, addresses, installed image version, network policy, Eclipse export/import acceptance and direct Workspaces adapter remain to be verified or implemented.
