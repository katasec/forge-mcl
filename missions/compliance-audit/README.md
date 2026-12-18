# compliance-audit

The mission combines executable checks, ONNX scoring, and numeric routing.

| Capability | Expert |
|---|---|
| `kind:exec` — process execution | `ControlChecker` runs `audit.py` against a config file |
| `kind:onnx` — ML scoring | `RiskScorer` produces a `risk_score` from the four features |
| `when()` numeric routing | `>= 0.6` → `HighRiskAnalyst`, `< 0.6` → `LowRiskSummary` |
| Structured expert contracts | All experts annotated with `inputKeys`/`outputKeys` |
| `forge validate` MCL011/MCL012 | Validates the full data contract chain before run |

## Run

The model, audit script, and example configs are package assets. From an existing
Forge project with the mission files in its workspace:

```bash
forge validate mission.mcl
forge run mission.mcl "sample-weak.yaml"
forge run mission.mcl "sample-strong.yaml"
```

## What the audit checks

`audit.py` scans a YAML/JSON config file for four control domains:

- **Encryption** — TLS, at-rest encryption, KMS key references
- **Access** — MFA, RBAC, least-privilege, service accounts
- **Logging** — audit logs, retention policy, SIEM integration
- **Patching** — dependency update tooling, CVE absence, version policy

Each domain scores 0.0–1.0. The ONNX model combines them into a single
`risk_score`; at or above 0.6 routes to detailed gap analysis, below 0.6 to a
passing summary.
