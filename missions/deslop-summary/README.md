# deslop-summary

Run the Phase 1 review of a .NET Git checkout, tracked directory or file. Pass one absolute path. Forge prints the complete HTML document to stdout.

```powershell
$repo = (Resolve-Path ./my-repo).Path
forge run ./missions/deslop-summary/mission.mcl $repo --project ./forge.project.json > ./Executive-Summary.html
```

To run a published version, pass its OCI reference in place of `./missions/deslop-summary/mission.mcl`.

Use PowerShell 7, Forge with a signed-in Codex CLI, Git, Python 3 and the target .NET SDK. The mission checks for the csharp-expert, csharp-refactoring and dotnet-aot-compat skills. The build and test commands run in the target checkout and can update its build artifacts. Directory reviews exclude bin and obj directories, ONNX models and tar, zip and pyz archives. Use an existing Forge project. Large checkouts require a provider context window that fits the numbered source snapshot.

The supervisor uses the three reviewer tables, source snapshot and build and test results to fill the bundled template. Open the report offline and expand the evidence register to inspect the ordered work and deferred decisions. The supervisor assigns evidence-backed integer lens ratings using the [original DESLOP rubric](rubric.txt). The supervisor writes the scorecard, bars and four business outcomes directly into the HTML. JavaScript is optional for expanding the evidence register from a citation. An unavailable rating withholds only the averages that depend on it.

The copied findings and reports directories contain historical examples. The mission does not read them.

## Maintaining the mission

Edit the collector and its four review references under `experts/ReadCheckout/`. The skill loader reads the playbook, report instructions and HTML template from that folder. Run `forge init mission.mcl` from this mission directory after changing expert definitions.

